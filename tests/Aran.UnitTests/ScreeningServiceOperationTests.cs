using System.Security.Claims;
using Aran.Api.Infrastructure.Auditing;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Persistence.Entities;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Aran.UnitTests;

/// <summary>Service operations use real SQLite persistence and isolated authorization/audit collaborators.</summary>
public sealed class ScreeningServiceOperationTests : IDisposable
{
    private static readonly DateTime At = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AranDbContext _db;
    private readonly ScreeningRepository _repository;
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _reviewerId = Guid.NewGuid();
    private readonly Guid _requestId = Guid.NewGuid();
    private readonly TestAuthorizationService _authorization = new();
    private readonly TestModuleAudit _audit = new();
    private readonly DefaultHttpContext _http = new();
    private readonly FixedTimeProvider _clock = new(At.AddHours(1));

    public ScreeningServiceOperationTests()
    {
        _connection.Open();
        SqliteTestCompatibility.Register(_connection);
        var options = new DbContextOptionsBuilder<AranDbContext>().UseSqlite(_connection)
            .AddInterceptors(SqliteTestCompatibility.SchemaCommands).Options;
        _db = new AranDbContext(options);
        _db.Database.EnsureCreated();
        _db.Users.AddRange(User(_adminId), User(_reviewerId));
        _db.ReliefRequests.Add(NewRequest(_requestId));
        _db.SaveChanges();
        _repository = new ScreeningRepository(_db);
        SetActor(_adminId);
    }

    [Fact]
    public async Task Analyze_RequiresSharedAdminAndMatchingAuthenticatedSubject()
    {
        var request = AnalyzeRequest();
        _authorization.Allowed = false;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().AdminAnalyzeRequestAsync(
            _requestId, request, _adminId));
        Assert.Empty(await _repository.GetByRequestAsync(_requestId, ScreeningRequestType.ReliefRequest));

        _authorization.Allowed = true;
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Service().AdminAnalyzeRequestAsync(
            _requestId, request, Guid.NewGuid()));
        Assert.Equal("SharedAdmin", _authorization.LastPolicy);
        Assert.Empty(await _repository.GetByRequestAsync(_requestId, ScreeningRequestType.ReliefRequest));
    }

    [Fact]
    public async Task Analyze_UsesPersistedReliefRequestAndReturnsInsufficientWithoutInventedEvidence()
    {
        var response = await Service().AdminAnalyzeRequestAsync(_requestId, AnalyzeRequest(), _adminId);
        var persisted = await _repository.GetLatestByRequestAsync(_requestId, ScreeningRequestType.ReliefRequest);

        Assert.NotNull(persisted);
        Assert.Equal(persisted.Id, response.Id);
        Assert.Equal("provisional-1.1", response.RuleSetVersion);
        Assert.Equal(ScreeningOutcome.InsufficientInformation, response.Outcome);
        Assert.Equal(ScreeningReviewStatus.PendingReview, response.ReviewStatus);
        Assert.Empty(response.Flags);
        Assert.Empty(response.Reviews);
        Assert.Equal(ReliefRequestStatus.Submitted,
            (await _db.ReliefRequests.SingleAsync(x => x.Id == _requestId)).Status);
        Assert.Contains(_audit.Actions, action => action == "request_analyzed");
    }

    [Fact]
    public async Task Analyze_ReturnsNotFoundForMissingReliefAndFailsSafelyForSos()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(() => Service().AdminAnalyzeRequestAsync(
            Guid.NewGuid(), AnalyzeRequest(), _adminId));
        await Assert.ThrowsAsync<NotSupportedException>(() => Service().AdminAnalyzeRequestAsync(
            _requestId, new AnalyzeScreeningRequest { RequestType = ScreeningRequestType.SOS }, _adminId));
        Assert.Empty(await _repository.GetByRequestAsync(_requestId, ScreeningRequestType.ReliefRequest));
        Assert.Equal(ReliefRequestStatus.Submitted,
            (await _db.ReliefRequests.SingleAsync(x => x.Id == _requestId)).Status);
    }

    [Fact]
    public async Task GetPendingReview_MapsAdvisoryResultsWithoutPrivateReviewData()
    {
        var flagged = PendingResult(_requestId, withFlag: true);
        var insufficient = PendingResult(Guid.NewGuid(), withFlag: false);
        _db.ReliefRequests.Add(NewRequest(insufficient.RequestId));
        _db.SaveChanges();
        await _repository.CreateWithFlagsAsync(flagged);
        await _repository.CreateWithFlagsAsync(insufficient);
        var privateReason = "restricted synthetic reviewer note";
        var review = NewReview(flagged.Id, ScreeningReviewDecision.RequiresFurtherVerification, privateReason);
        await _repository.AppendReviewAtomicallyAsync(flagged.Id, review, ScreeningReviewStatus.PendingReview,
            null, ScreeningReviewStatus.PendingReview, 0, null);

        var responses = await Service().AdminGetFlaggedRequestsAsync(_adminId);
        var body = System.Text.Json.JsonSerializer.Serialize(responses);

        Assert.Equal(2, responses.Count);
        Assert.Contains(responses, x => x.Outcome == ScreeningOutcome.FlaggedForHumanReview);
        Assert.Contains(responses, x => x.Outcome == ScreeningOutcome.InsufficientInformation);
        Assert.DoesNotContain(privateReason, body);
        Assert.DoesNotContain(_reviewerId.ToString(), body);
        Assert.DoesNotContain("Synthetic request location", body);
        Assert.DoesNotContain("synthetic-owner", body);
    }

    [Fact]
    public async Task Review_FurtherVerificationRemainsPendingAndDismissFlagsCompletesReview()
    {
        var result = PendingResult(_requestId, withFlag: true);
        await _repository.CreateWithFlagsAsync(result);
        var service = Service();

        var followup = await service.AdminReviewScreeningAsync(result.Id,
            ReviewRequest(ScreeningReviewDecision.RequiresFurtherVerification, "  follow-up needed  "), _adminId);
        Assert.Equal(ScreeningReviewStatus.PendingReview, followup.ReviewStatus);
        Assert.Null(followup.ReviewedAtUtc);
        Assert.Single(followup.Reviews);
        Assert.DoesNotContain("follow-up needed", System.Text.Json.JsonSerializer.Serialize(followup));

        var completed = await service.AdminReviewScreeningAsync(result.Id,
            ReviewRequest(ScreeningReviewDecision.DismissFlags, "  reviewed by administrator  "), _adminId);
        Assert.Equal(ScreeningReviewStatus.Reviewed, completed.ReviewStatus);
        Assert.NotNull(completed.ReviewedAtUtc);
        Assert.Equal(2, completed.Reviews.Count);
        Assert.DoesNotContain("reviewed by administrator", System.Text.Json.JsonSerializer.Serialize(completed));
        var stored = await _repository.GetByIdAsync(result.Id);
        Assert.NotNull(stored);
        Assert.Equal(2, stored!.Reviews.Count);
        Assert.Equal(ReliefRequestStatus.Submitted,
            (await _db.ReliefRequests.SingleAsync(x => x.Id == _requestId)).Status);
    }

    [Fact]
    public async Task Review_ConfirmConcernCompletesScreeningWithoutChangingRequestStatus()
    {
        var result = PendingResult(_requestId, withFlag: true);
        await _repository.CreateWithFlagsAsync(result);
        var response = await Service().AdminReviewScreeningAsync(result.Id,
            ReviewRequest(ScreeningReviewDecision.ConfirmConcern, "Concern noted for manual follow-up"), _adminId);

        Assert.Equal(ScreeningReviewStatus.Reviewed, response.ReviewStatus);
        Assert.NotNull(response.ReviewedAtUtc);
        Assert.Equal(ScreeningReviewDecision.ConfirmConcern, Assert.Single(response.Reviews).Decision);
        Assert.Equal(ReliefRequestStatus.Submitted,
            (await _db.ReliefRequests.SingleAsync(x => x.Id == _requestId)).Status);
    }

    [Fact]
    public async Task Review_ReportsStaleHistoryConflictAndPreservesCompetingReview()
    {
        var result = PendingResult(_requestId, withFlag: false);
        await _repository.CreateWithFlagsAsync(result);
        var racingRepository = new StaleOnReviewRepository(_repository, _reviewerId);
        var racingService = Service(racingRepository);

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => racingService.AdminReviewScreeningAsync(
            result.Id, ReviewRequest(ScreeningReviewDecision.DismissFlags, "stale attempt"), _adminId));

        var saved = await _repository.GetByIdAsync(result.Id);
        Assert.NotNull(saved);
        Assert.Equal(ScreeningReviewStatus.PendingReview, saved!.ReviewStatus);
        Assert.Null(saved.ReviewedAtUtc);
        Assert.Single(saved.Reviews);
        Assert.Equal(ScreeningReviewDecision.RequiresFurtherVerification, saved.Reviews.Single().Decision);
    }

    private ScreeningService Service(IScreeningRepository? repository = null) => new(
        repository ?? _repository, _db, new HttpContextAccessor { HttpContext = _http }, _authorization, _audit, _clock);

    private void SetActor(Guid userId) => _http.User = new ClaimsPrincipal(new ClaimsIdentity(
        [new Claim("sub", userId.ToString("D"))], "unit-test"));

    private static AnalyzeScreeningRequest AnalyzeRequest() => new() { RequestType = ScreeningRequestType.ReliefRequest };

    private static ReviewScreeningRequest ReviewRequest(ScreeningReviewDecision decision, string reason) => new()
    {
        Decision = decision, ReviewReason = reason
    };

    private RequestScreeningResult PendingResult(Guid requestId, bool withFlag)
    {
        var result = new RequestScreeningResult
        {
            Id = Guid.NewGuid(), RequestId = requestId, RequestType = ScreeningRequestType.ReliefRequest,
            Outcome = withFlag ? ScreeningOutcome.FlaggedForHumanReview : ScreeningOutcome.InsufficientInformation,
            ReviewStatus = ScreeningReviewStatus.PendingReview, RuleSetVersion = "provisional-test-1",
            AnalyzedByActorUserId = _adminId, AnalyzedAtUtc = At
        };
        if (withFlag) result.Flags.Add(new RequestScreeningFlag
        {
            Id = Guid.NewGuid(), ScreeningResultId = result.Id, Type = ScreeningFlagType.InformationInconsistency,
            Severity = ScreeningFlagSeverity.Low,
            Explanation = "Trusted evidence indicates a possible information inconsistency; this is not a determination.",
            DetectedAtUtc = At
        });
        return result;
    }

    private RequestScreeningReview NewReview(Guid screeningId, ScreeningReviewDecision decision, string reason) => new()
    {
        Id = Guid.NewGuid(), ScreeningResultId = screeningId, ReviewerUserId = _reviewerId,
        Decision = decision, ReviewReason = reason, ReviewedAtUtc = At.AddMinutes(1)
    };

    private static ReliefRequest NewRequest(Guid id) => new()
    {
        Id = id, OwnerId = "synthetic-owner", AffectedPersonCount = 1,
        LocationDescription = "Synthetic request location", Latitude = 6.9, Longitude = 79.8,
        Status = ReliefRequestStatus.Submitted, AdminNotes = "private synthetic information",
        CreatedAt = At, UpdatedAt = At,
        Items = [new ReliefRequestItem { Id = Guid.NewGuid(), ReliefRequestId = id, Category = "Food", ItemName = "Rice", Unit = "kg", Quantity = 1 }]
    };

    private static User User(Guid id) => new()
    {
        UserId = id, LoginIdentifier = $"{id:N}@screening-ops.test",
        NormalizedLoginIdentifier = $"{id:N}@screening-ops.test", AccountStatus = "active"
    };

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
    }

    private sealed class TestAuthorizationService : IAuthorizationService
    {
        public bool Allowed { get; set; } = true;
        public string? LastPolicy { get; private set; }

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource,
            IEnumerable<IAuthorizationRequirement> requirements) =>
            Task.FromResult(AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
        {
            LastPolicy = policyName;
            return Task.FromResult(Allowed && policyName == "SharedAdmin"
                ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        }
    }

    private sealed class TestModuleAudit : IModuleAudit
    {
        public List<string> Actions { get; } = [];
        public void Record(string module, string action, string actor, string? resourceId = null, string? detail = null) =>
            Actions.Add(action);
    }

    private sealed class StaleOnReviewRepository(IScreeningRepository inner, Guid competingReviewer) : IScreeningRepository
    {
        private bool _raced;
        public Task<RequestScreeningResult?> GetByIdAsync(Guid id, CancellationToken ct = default) => inner.GetByIdAsync(id, ct);
        public Task<IReadOnlyList<RequestScreeningResult>> GetByRequestAsync(Guid id, ScreeningRequestType type, CancellationToken ct = default) => inner.GetByRequestAsync(id, type, ct);
        public Task<RequestScreeningResult?> GetLatestByRequestAsync(Guid id, ScreeningRequestType type, CancellationToken ct = default) => inner.GetLatestByRequestAsync(id, type, ct);
        public Task<IReadOnlyList<RequestScreeningResult>> GetPendingHumanReviewAsync(CancellationToken ct = default) => inner.GetPendingHumanReviewAsync(ct);
        public Task<IReadOnlyList<RequestScreeningFlag>> GetFlagsAsync(Guid id, CancellationToken ct = default) => inner.GetFlagsAsync(id, ct);
        public Task<IReadOnlyList<RequestScreeningReview>> GetReviewHistoryAsync(Guid id, CancellationToken ct = default) => inner.GetReviewHistoryAsync(id, ct);
        public Task CreateWithFlagsAsync(RequestScreeningResult result, CancellationToken ct = default) => inner.CreateWithFlagsAsync(result, ct);

        public async Task AppendReviewAtomicallyAsync(Guid id, RequestScreeningReview review,
            ScreeningReviewStatus resultingStatus, DateTime? finalAt, ScreeningReviewStatus expectedStatus,
            int expectedCount, DateTime? expectedLatest, CancellationToken ct = default)
        {
            if (!_raced)
            {
                _raced = true;
                var competing = new RequestScreeningReview
                {
                    Id = Guid.NewGuid(), ScreeningResultId = id, ReviewerUserId = competingReviewer,
                    Decision = ScreeningReviewDecision.RequiresFurtherVerification,
                    ReviewReason = "Competing review", ReviewedAtUtc = At.AddMinutes(1)
                };
                await inner.AppendReviewAtomicallyAsync(id, competing, ScreeningReviewStatus.PendingReview, null,
                    ScreeningReviewStatus.PendingReview, expectedCount, expectedLatest, ct);
            }
            await inner.AppendReviewAtomicallyAsync(id, review, resultingStatus, finalAt,
                expectedStatus, expectedCount, expectedLatest, ct);
        }
    }
}
