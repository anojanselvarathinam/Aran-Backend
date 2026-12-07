using System.ComponentModel.DataAnnotations;
using System.Data.Common;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

/// <summary>Screening persistence tests use isolated SQLite only; SOS identity is intentionally unavailable.</summary>
public sealed class ScreeningRepositoryTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly ScreeningRepository _repository;
    private readonly Guid _requestId = Guid.NewGuid();
    private readonly Guid _analyzerId = Guid.NewGuid();
    private readonly Guid _reviewerId = Guid.NewGuid();

    public ScreeningRepositoryTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(User(_analyzerId), User(_reviewerId));
        _db.ReliefRequests.Add(new ReliefRequest
        {
            Id = _requestId, OwnerId = "synthetic-owner", AffectedPersonCount = 1,
            LocationDescription = "Synthetic test location", Status = ReliefRequestStatus.Submitted,
            CreatedAt = At, UpdatedAt = At
        });
        _db.SaveChanges();
        _repository = new ScreeningRepository(_db);
    }

    [Fact]
    public async Task CreateAndRetrieve_LoadsAggregateAndFiltersByExactRequestKey()
    {
        var first = NewResult(analyzedAt: At);
        first.Flags.Add(Flag(first.Id));
        var later = NewResult(analyzedAt: At.AddMinutes(1));
        var laterFlag = Flag(later.Id);
        laterFlag.DetectedAtUtc = At.AddMinutes(1);
        later.Flags.Add(laterFlag);
        await _repository.CreateWithFlagsAsync(first);
        await _repository.CreateWithFlagsAsync(later);

        var loaded = await _repository.GetByIdAsync(first.Id);
        var requestResults = await _repository.GetByRequestAsync(_requestId, ScreeningRequestType.ReliefRequest);
        var latest = await _repository.GetLatestByRequestAsync(_requestId, ScreeningRequestType.ReliefRequest);
        var wrongType = await _repository.GetByRequestAsync(_requestId, ScreeningRequestType.SOS);

        Assert.NotNull(loaded);
        Assert.Single(loaded.Flags);
        Assert.Empty(loaded.Reviews);
        Assert.Equal(2, requestResults.Count);
        Assert.NotNull(latest);
        Assert.Equal(later.Id, latest!.Id);
        Assert.Empty(wrongType);
    }

    [Fact]
    public async Task PendingReviewQuery_IncludesFlaggedAndInsufficientInformationOnly()
    {
        var flagged = NewResult(outcome: ScreeningOutcome.FlaggedForHumanReview);
        flagged.Flags.Add(Flag(flagged.Id));
        var insufficient = NewResult(outcome: ScreeningOutcome.InsufficientInformation);
        var noFlags = NewResult(outcome: ScreeningOutcome.NoFlagsDetected, status: ScreeningReviewStatus.NotRequired);
        await _repository.CreateWithFlagsAsync(flagged);
        await _repository.CreateWithFlagsAsync(insufficient);
        await _repository.CreateWithFlagsAsync(noFlags);

        var pending = await _repository.GetPendingHumanReviewAsync();

        Assert.Equal(2, pending.Count);
        Assert.Contains(pending, x => x.Outcome == ScreeningOutcome.FlaggedForHumanReview);
        Assert.Contains(pending, x => x.Outcome == ScreeningOutcome.InsufficientInformation);
        Assert.DoesNotContain(pending, x => x.Outcome == ScreeningOutcome.NoFlagsDetected);
    }

    [Fact]
    public async Task AppendReviewAtomically_PreservesHistoryAndKeepsFurtherVerificationPending()
    {
        var result = NewResult(outcome: ScreeningOutcome.FlaggedForHumanReview);
        result.Flags.Add(Flag(result.Id));
        await _repository.CreateWithFlagsAsync(result);
        var followUp = Review(result.Id, ScreeningReviewDecision.RequiresFurtherVerification, At.AddMinutes(1));
        await _repository.AppendReviewAtomicallyAsync(result.Id, followUp, ScreeningReviewStatus.PendingReview, null,
            ScreeningReviewStatus.PendingReview, 0, null);

        var firstRead = await _repository.GetByIdAsync(result.Id);
        Assert.NotNull(firstRead);
        Assert.Equal(ScreeningReviewStatus.PendingReview, firstRead!.ReviewStatus);
        Assert.Null(firstRead.ReviewedAtUtc);
        Assert.Single(firstRead.Reviews);

        var final = Review(result.Id, ScreeningReviewDecision.DismissFlags, At.AddMinutes(2));
        await _repository.AppendReviewAtomicallyAsync(result.Id, final, ScreeningReviewStatus.Reviewed,
            final.ReviewedAtUtc, ScreeningReviewStatus.PendingReview, 1, followUp.ReviewedAtUtc);
        var saved = await _repository.GetByIdAsync(result.Id);

        Assert.NotNull(saved);
        Assert.Equal(ScreeningReviewStatus.Reviewed, saved!.ReviewStatus);
        Assert.Equal(At.AddMinutes(2), saved.ReviewedAtUtc);
        Assert.Equal(2, saved.Reviews.Count);
        Assert.Equal(new[] { ScreeningReviewDecision.RequiresFurtherVerification, ScreeningReviewDecision.DismissFlags },
            saved.Reviews.OrderBy(x => x.ReviewedAtUtc).Select(x => x.Decision));
    }

    [Fact]
    public async Task AppendReviewAtomically_RejectsStaleExpectedHistoryWithoutMutation()
    {
        var result = NewResult(outcome: ScreeningOutcome.InsufficientInformation);
        await _repository.CreateWithFlagsAsync(result);
        var stale = Review(result.Id, ScreeningReviewDecision.RequiresFurtherVerification, At.AddMinutes(1));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => _repository.AppendReviewAtomicallyAsync(
            result.Id, stale, ScreeningReviewStatus.PendingReview, null,
            ScreeningReviewStatus.PendingReview, 1, At));

        var saved = await _repository.GetByIdAsync(result.Id);
        Assert.NotNull(saved);
        Assert.Equal(ScreeningReviewStatus.PendingReview, saved!.ReviewStatus);
        Assert.Null(saved.ReviewedAtUtc);
        Assert.Empty(saved.Reviews);
    }

    [Fact]
    public async Task AppendReviewAtomically_RollsBackStatusWhenReviewInsertFails()
    {
        var duplicateReviewId = Guid.NewGuid();
        var completedOther = NewResult(outcome: ScreeningOutcome.FlaggedForHumanReview,
            status: ScreeningReviewStatus.Reviewed, reviewedAt: At.AddMinutes(1));
        completedOther.Flags.Add(Flag(completedOther.Id));
        completedOther.Reviews.Add(new RequestScreeningReview
        {
            Id = duplicateReviewId, ScreeningResultId = completedOther.Id, ReviewerUserId = _reviewerId,
            Decision = ScreeningReviewDecision.DismissFlags, ReviewReason = "Synthetic prior review",
            ReviewedAtUtc = At.AddMinutes(1)
        });
        _db.RequestScreeningResults.Add(completedOther);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var pending = NewResult(outcome: ScreeningOutcome.FlaggedForHumanReview);
        pending.Flags.Add(Flag(pending.Id));
        await _repository.CreateWithFlagsAsync(pending);
        var collision = Review(pending.Id, ScreeningReviewDecision.DismissFlags, At.AddMinutes(2));
        collision.Id = duplicateReviewId;

        await Assert.ThrowsAsync<DbUpdateException>(() => _repository.AppendReviewAtomicallyAsync(
            pending.Id, collision, ScreeningReviewStatus.Reviewed, collision.ReviewedAtUtc,
            ScreeningReviewStatus.PendingReview, 0, null));

        var saved = await _repository.GetByIdAsync(pending.Id);
        Assert.NotNull(saved);
        Assert.Equal(ScreeningReviewStatus.PendingReview, saved!.ReviewStatus);
        Assert.Null(saved.ReviewedAtUtc);
        Assert.Empty(saved.Reviews);
    }

    [Fact]
    public async Task CreateWithFlags_RejectsInvalidParentRelationshipAndMissingRequest()
    {
        var invalid = NewResult(outcome: ScreeningOutcome.FlaggedForHumanReview);
        invalid.Flags.Add(new RequestScreeningFlag
        {
            Id = Guid.NewGuid(), ScreeningResultId = Guid.NewGuid(), Type = ScreeningFlagType.InformationInconsistency,
            Severity = ScreeningFlagSeverity.Low, Explanation = "Fixed safe explanation", DetectedAtUtc = At
        });
        await Assert.ThrowsAsync<ValidationException>(() => _repository.CreateWithFlagsAsync(invalid));
        Assert.Null(await _repository.GetByIdAsync(invalid.Id));

        var missing = NewResult(requestId: Guid.NewGuid(), outcome: ScreeningOutcome.InsufficientInformation);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => _repository.CreateWithFlagsAsync(missing));
        Assert.Null(await _repository.GetByIdAsync(missing.Id));
    }

    [Fact]
    public async Task CreateWithFlags_FailsSafelyForSosWithoutSharedSosEntity()
    {
        var sos = NewResult(requestType: ScreeningRequestType.SOS, outcome: ScreeningOutcome.InsufficientInformation);
        await Assert.ThrowsAsync<NotSupportedException>(() => _repository.CreateWithFlagsAsync(sos));
        Assert.Null(await _repository.GetByIdAsync(sos.Id));
    }

    [Fact]
    public async Task FlagsAndReviews_AreAppendOnlyAndHistoryQueriesAreChronological()
    {
        var result = NewResult(outcome: ScreeningOutcome.FlaggedForHumanReview);
        var flag = Flag(result.Id);
        result.Flags.Add(flag);
        await _repository.CreateWithFlagsAsync(result);
        var reviewLater = Review(result.Id, ScreeningReviewDecision.RequiresFurtherVerification, At.AddMinutes(2));
        var reviewEarlier = Review(result.Id, ScreeningReviewDecision.RequiresFurtherVerification, At.AddMinutes(1));
        _db.RequestScreeningReviews.AddRange(reviewLater, reviewEarlier);
        await _db.SaveChangesAsync();

        var flags = await _repository.GetFlagsAsync(result.Id);
        var history = await _repository.GetReviewHistoryAsync(result.Id);
        Assert.Single(flags);
        Assert.Equal(new[] { At.AddMinutes(1), At.AddMinutes(2) }, history.Select(x => x.ReviewedAtUtc));

        var storedFlag = await _db.RequestScreeningFlags.SingleAsync(x => x.Id == flag.Id);
        storedFlag.Explanation = "Attempted rewrite";
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.SaveChangesAsync());
    }

    private static User User(Guid id) => new()
    {
        UserId = id, LoginIdentifier = $"{id:N}@screening.test",
        NormalizedLoginIdentifier = $"{id:N}@screening.test", AccountStatus = "active"
    };

    private RequestScreeningResult NewResult(Guid? requestId = null,
        ScreeningRequestType requestType = ScreeningRequestType.ReliefRequest,
        ScreeningOutcome outcome = ScreeningOutcome.FlaggedForHumanReview,
        ScreeningReviewStatus status = ScreeningReviewStatus.PendingReview,
        DateTime? analyzedAt = null, DateTime? reviewedAt = null) => new()
    {
        Id = Guid.NewGuid(), RequestId = requestId ?? _requestId, RequestType = requestType,
        Outcome = outcome, ReviewStatus = status, RuleSetVersion = "provisional-test-1",
        AnalyzedByActorUserId = _analyzerId, AnalyzedAtUtc = analyzedAt ?? At,
        ReviewedAtUtc = reviewedAt
    };

    private static RequestScreeningFlag Flag(Guid screeningId) => new()
    {
        Id = Guid.NewGuid(), ScreeningResultId = screeningId,
        Type = ScreeningFlagType.InformationInconsistency, Severity = ScreeningFlagSeverity.Low,
        Explanation = "Trusted records indicate a possible information inconsistency; this is not a determination.",
        DetectedAtUtc = At
    };

    private RequestScreeningReview Review(Guid screeningId, ScreeningReviewDecision decision, DateTime at) => new()
    {
        Id = Guid.NewGuid(), ScreeningResultId = screeningId, ReviewerUserId = _reviewerId,
        Decision = decision, ReviewReason = " Synthetic human review ", ReviewedAtUtc = at
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }
}
