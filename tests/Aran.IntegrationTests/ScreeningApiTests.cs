using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Aran.Api.Infrastructure.Persistence;
using Aran.Api.Infrastructure.Security;
using Aran.Api.Modules.RescueLink.Relief;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Aran.IntegrationTests;

public sealed class ScreeningApiTests : IClassFixture<RescueLinkWebApplicationFactory>
{
    private readonly RescueLinkWebApplicationFactory _factory;
    private readonly Guid _adminId = Guid.NewGuid();

    public ScreeningApiTests(RescueLinkWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task ScreeningRoutes_RequireAuthenticationAndSharedAdmin()
    {
        var requestId = SeedReliefRequest();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().PostAsJsonAsync(AnalyzePath(requestId), new { requestType = (int)ScreeningRequestType.ReliefRequest })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().GetAsync("/api/rescuelink/admin/screening/flagged")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Client().PatchAsJsonAsync($"/api/rescuelink/admin/screening/{Guid.NewGuid()}/review", ReviewBody(0, "Reason"))).StatusCode);

        var donor = Client(Token(Guid.NewGuid(), "donor"));
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.PostAsJsonAsync(AnalyzePath(requestId), new { requestType = (int)ScreeningRequestType.ReliefRequest })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.GetAsync("/api/rescuelink/admin/screening/flagged")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await donor.PatchAsJsonAsync($"/api/rescuelink/admin/screening/{Guid.NewGuid()}/review", ReviewBody(0, "Reason"))).StatusCode);
    }

    [Fact]
    public async Task Analyze_ReturnsInsufficientInformationAndDoesNotChangeRequestStatusOrExposePrivateData()
    {
        var requestId = SeedReliefRequest();
        var admin = AdminClient();
        var response = await admin.PostAsJsonAsync(AnalyzePath(requestId),
            new { requestType = (int)ScreeningRequestType.ReliefRequest });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.Equal((int)ScreeningOutcome.InsufficientInformation, json.RootElement.GetProperty("outcome").GetInt32());
        Assert.Equal((int)ScreeningReviewStatus.PendingReview, json.RootElement.GetProperty("reviewStatus").GetInt32());
        Assert.Empty(json.RootElement.GetProperty("flags").EnumerateArray());
        Assert.DoesNotContain("private screening location", body);
        Assert.DoesNotContain("private owner identifier", body);
        Assert.DoesNotContain("private request notes", body);
        Assert.DoesNotContain(_adminId.ToString(), body);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        Assert.Equal(ReliefRequestStatus.Submitted, (await db.ReliefRequests.SingleAsync(x => x.Id == requestId)).Status);
    }

    [Fact]
    public async Task FlaggedEndpoint_ReturnsPendingResultsForHumanReview()
    {
        var requestId = SeedReliefRequest();
        var admin = AdminClient();
        var analyzed = await admin.PostAsJsonAsync(AnalyzePath(requestId),
            new { requestType = (int)ScreeningRequestType.ReliefRequest });
        Assert.Equal(HttpStatusCode.OK, analyzed.StatusCode);

        var pending = await admin.GetAsync("/api/rescuelink/admin/screening/flagged");
        Assert.Equal(HttpStatusCode.OK, pending.StatusCode);
        using var json = JsonDocument.Parse(await pending.Content.ReadAsStringAsync());
        Assert.Contains(json.RootElement.EnumerateArray(), item =>
            item.GetProperty("requestId").GetGuid() == requestId
            && item.GetProperty("outcome").GetInt32() == (int)ScreeningOutcome.InsufficientInformation);
    }

    [Fact]
    public async Task ReviewEndpoint_AppliesAllHumanDecisionsAndKeepsFurtherVerificationPending()
    {
        var admin = AdminClient();
        var furtherId = await AnalyzeForReview(admin);
        var followup = await admin.PatchAsJsonAsync(ReviewPath(furtherId),
            ReviewBody((int)ScreeningReviewDecision.RequiresFurtherVerification, " private follow-up reason "));
        Assert.Equal(HttpStatusCode.OK, followup.StatusCode);
        var followupBody = await followup.Content.ReadAsStringAsync();
        using (var followupJson = JsonDocument.Parse(followupBody))
        {
            Assert.Equal((int)ScreeningReviewStatus.PendingReview, followupJson.RootElement.GetProperty("reviewStatus").GetInt32());
            Assert.Equal(JsonValueKind.Null, followupJson.RootElement.GetProperty("reviewedAtUtc").ValueKind);
            Assert.Single(followupJson.RootElement.GetProperty("reviews").EnumerateArray());
        }
        Assert.DoesNotContain("private follow-up reason", followupBody);
        Assert.DoesNotContain(_adminId.ToString(), followupBody);

        var dismissed = await admin.PatchAsJsonAsync(ReviewPath(furtherId),
            ReviewBody((int)ScreeningReviewDecision.DismissFlags, " private dismissal note "));
        Assert.Equal(HttpStatusCode.OK, dismissed.StatusCode);
        using (var json = JsonDocument.Parse(await dismissed.Content.ReadAsStringAsync()))
        {
            Assert.Equal((int)ScreeningReviewStatus.Reviewed, json.RootElement.GetProperty("reviewStatus").GetInt32());
            Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("reviewedAtUtc").ValueKind);
            Assert.Equal(2, json.RootElement.GetProperty("reviews").GetArrayLength());
        }

        var concernId = await AnalyzeForReview(admin);
        var concern = await admin.PatchAsJsonAsync(ReviewPath(concernId),
            ReviewBody((int)ScreeningReviewDecision.ConfirmConcern, " private concern note "));
        Assert.Equal(HttpStatusCode.OK, concern.StatusCode);
        using var concernJson = JsonDocument.Parse(await concern.Content.ReadAsStringAsync());
        Assert.Equal((int)ScreeningReviewStatus.Reviewed, concernJson.RootElement.GetProperty("reviewStatus").GetInt32());
        Assert.Equal((int)ScreeningReviewDecision.ConfirmConcern,
            concernJson.RootElement.GetProperty("reviews")[0].GetProperty("decision").GetInt32());
        Assert.DoesNotContain("private concern note", await concern.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task MissingRequestsInvalidAndCompletedReviewsReturnExpectedErrors()
    {
        var admin = AdminClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PostAsJsonAsync(AnalyzePath(Guid.NewGuid()), new { requestType = (int)ScreeningRequestType.ReliefRequest })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PatchAsJsonAsync(ReviewPath(Guid.NewGuid()), ReviewBody(0, "Review"))).StatusCode);

        var id = await AnalyzeForReview(admin);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PatchAsJsonAsync(ReviewPath(id), ReviewBody(999, "Review"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PatchAsJsonAsync(ReviewPath(id), ReviewBody((int)ScreeningReviewDecision.DismissFlags, "Review"))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PatchAsJsonAsync(ReviewPath(id), ReviewBody((int)ScreeningReviewDecision.ConfirmConcern, "Second review"))).StatusCode);
    }

    [Fact]
    public async Task StaleReviewConflictReturnsConflictWithoutReopeningOrChangingRequestStatus()
    {
        var requestId = SeedReliefRequest();
        var admin = AdminClient();
        var analyze = await admin.PostAsJsonAsync(AnalyzePath(requestId),
            new { requestType = (int)ScreeningRequestType.ReliefRequest });
        using var analyzedJson = JsonDocument.Parse(await analyze.Content.ReadAsStringAsync());
        var resultId = analyzedJson.RootElement.GetProperty("id").GetGuid();
        _factory.ScreeningRepository.ConflictNextReviewForId = resultId;

        var response = await admin.PatchAsJsonAsync(ReviewPath(resultId),
            ReviewBody((int)ScreeningReviewDecision.DismissFlags, "Review"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var saved = await _factory.ScreeningRepository.GetByIdAsync(resultId);
        Assert.NotNull(saved);
        Assert.Equal(ScreeningReviewStatus.PendingReview, saved!.ReviewStatus);
        Assert.Empty(saved.Reviews);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        Assert.Equal(ReliefRequestStatus.Submitted, (await db.ReliefRequests.SingleAsync(x => x.Id == requestId)).Status);
    }

    [Fact]
    public async Task SosAnalysisFailsSafelyAndInvalidInputDoesNotPersistResults()
    {
        var requestId = SeedReliefRequest();
        var admin = AdminClient();
        Assert.Equal(HttpStatusCode.NotImplemented,
            (await admin.PostAsJsonAsync(AnalyzePath(requestId), new { requestType = (int)ScreeningRequestType.SOS })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync(AnalyzePath(requestId), new { requestType = 999 })).StatusCode);
        Assert.DoesNotContain(_factory.ScreeningRepository.Snapshot(), result => result.RequestId == requestId);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        Assert.Equal(ReliefRequestStatus.Submitted, (await db.ReliefRequests.SingleAsync(x => x.Id == requestId)).Status);
    }

    private async Task<Guid> AnalyzeForReview(HttpClient admin)
    {
        var requestId = SeedReliefRequest();
        var response = await admin.PostAsJsonAsync(AnalyzePath(requestId),
            new { requestType = (int)ScreeningRequestType.ReliefRequest });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private Guid SeedReliefRequest()
    {
        var request = new ReliefRequest
        {
            Id = Guid.NewGuid(), OwnerId = "private owner identifier", AffectedPersonCount = 2,
            LocationDescription = "private screening location", Latitude = 6.9, Longitude = 79.8,
            Status = ReliefRequestStatus.Submitted, AdminNotes = "private request notes",
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
        };
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AranDbContext>();
        db.ReliefRequests.Add(request);
        db.SaveChanges();
        return request.Id;
    }

    private HttpClient AdminClient() => Client(Token(_adminId, "admin"));

    private HttpClient Client(string? token = null)
    {
        var client = _factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private string Token(Guid subject, params string[] roles)
    {
        using var scope = _factory.Services.CreateScope();
        var issuer = scope.ServiceProvider.GetRequiredService<IRescueLinkTestTokenIssuer>();
        var isAdmin = roles.Any(r => r.Equals("admin", StringComparison.OrdinalIgnoreCase));
        if (isAdmin)
        {
            var sid = Guid.NewGuid();
            _factory.EnsureAdminPrincipal(subject, sid);
            return issuer.CreateAccessToken(subject, roles, adminSessionId: sid);
        }
        var msid = Guid.NewGuid();
        _factory.EnsureMobilePrincipal(subject, msid, roles);
        return issuer.CreateAccessToken(subject, roles, mobileSessionId: msid);
    }

    private static string AnalyzePath(Guid requestId) => $"/api/rescuelink/admin/screening/{requestId}/analyze";
    private static string ReviewPath(Guid resultId) => $"/api/rescuelink/admin/screening/{resultId}/review";
    private static object ReviewBody(int decision, string reason) => new { decision, reviewReason = reason };
}

/// <summary>Test-host-only repository double; repository persistence and concurrency are tested separately with SQLite.</summary>
internal sealed class TestScreeningRepository : IScreeningRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, RequestScreeningResult> _results = [];
    public Guid? ConflictNextReviewForId { get; set; }

    public IReadOnlyList<RequestScreeningResult> Snapshot()
    {
        lock (_gate) return _results.Values.Select(Copy).ToArray();
    }

    public Task<RequestScreeningResult?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult(_results.TryGetValue(id, out var result) ? Copy(result) : null);
    }

    public Task<IReadOnlyList<RequestScreeningResult>> GetByRequestAsync(Guid requestId, ScreeningRequestType requestType, CancellationToken ct = default) =>
        List(x => x.RequestId == requestId && x.RequestType == requestType, ct);

    public async Task<RequestScreeningResult?> GetLatestByRequestAsync(Guid requestId, ScreeningRequestType requestType, CancellationToken ct = default) =>
        (await List(x => x.RequestId == requestId && x.RequestType == requestType, ct))
            .OrderByDescending(x => x.AnalyzedAtUtc).ThenByDescending(x => x.Id).FirstOrDefault();

    public Task<IReadOnlyList<RequestScreeningResult>> GetPendingHumanReviewAsync(CancellationToken ct = default) =>
        List(x => x.ReviewStatus == ScreeningReviewStatus.PendingReview
            && x.Outcome is ScreeningOutcome.FlaggedForHumanReview or ScreeningOutcome.InsufficientInformation, ct);

    public Task<IReadOnlyList<RequestScreeningFlag>> GetFlagsAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<RequestScreeningFlag>>(
            _results.TryGetValue(id, out var result) ? result.Flags.Select(Copy).ToArray() : []);
    }

    public Task<IReadOnlyList<RequestScreeningReview>> GetReviewHistoryAsync(Guid id, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<RequestScreeningReview>>(
            _results.TryGetValue(id, out var result) ? result.Reviews.OrderBy(x => x.ReviewedAtUtc).Select(Copy).ToArray() : []);
    }

    public Task CreateWithFlagsAsync(RequestScreeningResult result, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
            if (!_results.TryAdd(result.Id, Copy(result))) throw new InvalidOperationException("Duplicate test screening result.");
        return Task.CompletedTask;
    }

    public Task AppendReviewAtomicallyAsync(Guid id, RequestScreeningReview review,
        ScreeningReviewStatus resultingStatus, DateTime? finalReviewedAtUtc,
        ScreeningReviewStatus expectedStatus, int expectedReviewHistoryCount,
        DateTime? expectedLatestReviewAtUtc, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (ConflictNextReviewForId == id)
            {
                ConflictNextReviewForId = null;
                throw new DbUpdateConcurrencyException("Test repository forced a stale review conflict.");
            }
            if (!_results.TryGetValue(id, out var result)) throw new KeyNotFoundException();
            var latest = result.Reviews.Select(x => (DateTime?)x.ReviewedAtUtc).Max();
            if (result.ReviewStatus != expectedStatus || result.Reviews.Count != expectedReviewHistoryCount
                || latest != expectedLatestReviewAtUtc)
                throw new DbUpdateConcurrencyException("Stale test screening review.");
            result.Reviews.Add(Copy(review));
            result.ReviewStatus = resultingStatus;
            result.ReviewedAtUtc = finalReviewedAtUtc;
        }
        return Task.CompletedTask;
    }

    private Task<IReadOnlyList<RequestScreeningResult>> List(Func<RequestScreeningResult, bool> filter, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate) return Task.FromResult<IReadOnlyList<RequestScreeningResult>>(_results.Values.Where(filter).Select(Copy).ToArray());
    }

    private static RequestScreeningResult Copy(RequestScreeningResult result) => new()
    {
        Id = result.Id, RequestId = result.RequestId, RequestType = result.RequestType, Outcome = result.Outcome,
        ReviewStatus = result.ReviewStatus, RuleSetVersion = result.RuleSetVersion,
        AnalyzedByActorUserId = result.AnalyzedByActorUserId, AnalyzedAtUtc = result.AnalyzedAtUtc,
        ReviewedAtUtc = result.ReviewedAtUtc, Flags = result.Flags.Select(Copy).ToList(),
        Reviews = result.Reviews.Select(Copy).ToList()
    };

    private static RequestScreeningFlag Copy(RequestScreeningFlag flag) => new()
    {
        Id = flag.Id, ScreeningResultId = flag.ScreeningResultId, Type = flag.Type, Severity = flag.Severity,
        Explanation = flag.Explanation, RelatedRequestId = flag.RelatedRequestId, DetectedAtUtc = flag.DetectedAtUtc
    };

    private static RequestScreeningReview Copy(RequestScreeningReview review) => new()
    {
        Id = review.Id, ScreeningResultId = review.ScreeningResultId, ReviewerUserId = review.ReviewerUserId,
        Decision = review.Decision, ReviewReason = review.ReviewReason, ReviewedAtUtc = review.ReviewedAtUtc
    };
}
