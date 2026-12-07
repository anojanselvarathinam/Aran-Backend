using System.Collections;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Aran.Api.Modules.RescueLink.Relief;
using Xunit;

namespace Aran.UnitTests;

public sealed class ScreeningServiceTests
{
    private const string ReliefNamespace = "Aran.Api.Modules.RescueLink.Relief.";
    private static readonly DateTime FixedUtc = new(2026, 12, 3, 11, 0, 0, DateTimeKind.Utc);
    private static readonly Assembly ApiAssembly = typeof(ScreeningService).Assembly;
    private static readonly Type EvidenceType = InternalType("TrustedScreeningEvidence");

    [Fact]
    [Trait("TestCase", "SCR-01")]
    public void SCR01_Analyze_CreatesValidAdvisorySosScreeningResult()
    {
        // Arrange
        var fixture = AnalysisFixture(ScreeningRequestType.SOS);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Equal(fixture.RequestId, result.RequestId);
        Assert.Equal(ScreeningRequestType.SOS, result.RequestType);
        Assert.Equal(ScreeningOutcome.NoFlagsDetected, result.Outcome);
        Assert.Equal(ScreeningReviewStatus.NotRequired, result.ReviewStatus);
        Assert.Empty(result.Flags);
    }

    [Fact]
    [Trait("TestCase", "SCR-02")]
    public void SCR02_Analyze_CreatesValidAdvisoryReliefRequestScreeningResult()
    {
        // Arrange
        var fixture = AnalysisFixture(ScreeningRequestType.ReliefRequest);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Equal(fixture.RequestId, result.RequestId);
        Assert.Equal(ScreeningRequestType.ReliefRequest, result.RequestType);
        Assert.Equal(ScreeningOutcome.NoFlagsDetected, result.Outcome);
        Assert.Equal(ScreeningReviewStatus.NotRequired, result.ReviewStatus);
    }

    [Fact]
    [Trait("TestCase", "SCR-03")]
    public void SCR03_Analyze_SufficientEvidenceWithoutVerifiedConcernsHasNoFlags()
    {
        // Arrange
        var fixture = AnalysisFixture(evidenceSufficient: true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Equal(ScreeningOutcome.NoFlagsDetected, result.Outcome);
        Assert.Empty(result.Flags);
        Assert.NotEqual("Verified", result.Outcome.ToString());
    }

    [Fact]
    [Trait("TestCase", "SCR-04")]
    public void SCR04_Analyze_VerifiedPotentialDuplicateCreatesAdvisoryFlag()
    {
        // Arrange
        var fixture = AnalysisFixture(hasDuplicate: true);
        fixture.AddEvidence(ScreeningFlagType.PotentialDuplicate, isVerified: true, relatedRequestId: Guid.NewGuid());

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        var flag = Assert.Single(result.Flags);
        Assert.Equal(ScreeningFlagType.PotentialDuplicate, flag.Type);
        Assert.Equal(ScreeningFlagSeverity.Medium, flag.Severity);
        Assert.Null(flag.RelatedRequestId);
        Assert.Contains("possible", flag.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ScreeningOutcome.FlaggedForHumanReview, result.Outcome);
    }

    [Fact]
    [Trait("TestCase", "SCR-05")]
    public void SCR05_Analyze_VerifiedLocationInconsistencyCreatesAdvisoryFlag()
    {
        // Arrange
        var fixture = AnalysisFixture(hasLocationInconsistency: true);
        fixture.AddEvidence(ScreeningFlagType.LocationInconsistency, isVerified: true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        var flag = Assert.Single(result.Flags);
        Assert.Equal(ScreeningFlagType.LocationInconsistency, flag.Type);
        Assert.Equal(ScreeningFlagSeverity.Medium, flag.Severity);
        Assert.Contains("not a determination", flag.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("TestCase", "SCR-06")]
    public void SCR06_Analyze_VerifiedInformationInconsistencyCreatesAdvisoryFlag()
    {
        // Arrange
        var fixture = AnalysisFixture(hasInformationInconsistency: true);
        fixture.AddEvidence(ScreeningFlagType.InformationInconsistency, isVerified: true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        var flag = Assert.Single(result.Flags);
        Assert.Equal(ScreeningFlagType.InformationInconsistency, flag.Type);
        Assert.Equal(ScreeningFlagSeverity.Low, flag.Severity);
        Assert.Contains("not a determination", flag.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("TestCase", "SCR-07")]
    public void SCR07_Analyze_MultipleVerifiedConcernsCreateDistinctFlags()
    {
        // Arrange
        var fixture = AnalysisFixture(hasDuplicate: true, hasLocationInconsistency: true, hasInformationInconsistency: true,
            missingRequiredInformation: true, evidenceSufficient: false);
        fixture.AddEvidence(ScreeningFlagType.PotentialDuplicate, true, Guid.NewGuid());
        fixture.AddEvidence(ScreeningFlagType.LocationInconsistency, true);
        fixture.AddEvidence(ScreeningFlagType.InformationInconsistency, true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Equal(ScreeningOutcome.FlaggedForHumanReview, result.Outcome);
        Assert.Equal(ScreeningReviewStatus.PendingReview, result.ReviewStatus);
        Assert.Equal(3, result.Flags.Count);
        Assert.Equal(3, result.Flags.Select(flag => flag.Type).Distinct().Count());
    }

    [Fact]
    [Trait("TestCase", "SCR-08")]
    public void SCR08_Analyze_RepeatedEvidenceDoesNotDuplicateFlagType()
    {
        // Arrange
        var fixture = AnalysisFixture(hasLocationInconsistency: true);
        fixture.AddEvidence(ScreeningFlagType.LocationInconsistency, true);
        fixture.AddEvidence(ScreeningFlagType.LocationInconsistency, true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Single(result.Flags);
        Assert.Equal(ScreeningFlagType.LocationInconsistency, result.Flags.Single().Type);
    }

    [Fact]
    [Trait("TestCase", "SCR-09")]
    public void SCR09_Analyze_UnverifiedEvidenceDoesNotCreateCredibilityFlag()
    {
        // Arrange
        var fixture = AnalysisFixture(hasLocationInconsistency: true);
        fixture.AddEvidence(ScreeningFlagType.LocationInconsistency, isVerified: false);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Empty(result.Flags);
        Assert.Equal(ScreeningOutcome.NoFlagsDetected, result.Outcome);
    }

    [Fact]
    [Trait("TestCase", "SCR-10")]
    public void SCR10_Analyze_InsufficientEvidenceRequiresHumanReviewWithoutFlags()
    {
        // Arrange
        var fixture = AnalysisFixture(evidenceSufficient: false, missingRequiredInformation: true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Equal(ScreeningOutcome.InsufficientInformation, result.Outcome);
        Assert.Equal(ScreeningReviewStatus.PendingReview, result.ReviewStatus);
        Assert.Empty(result.Flags);
        Assert.NotEqual(ScreeningOutcome.FlaggedForHumanReview, result.Outcome);
    }

    [Fact]
    [Trait("TestCase", "SCR-11")]
    public void SCR11_Analyze_RejectsContradictoryEvidenceSufficiencyIndicators()
    {
        // Arrange
        var fixture = AnalysisFixture(evidenceSufficient: true, missingRequiredInformation: true);

        // Act / Assert
        Assert.Throws<ValidationException>(() => Analyze(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-12")]
    public void SCR12_Analyze_RejectsMismatchedSnapshotRequestId()
    {
        // Arrange
        var fixture = AnalysisFixture();
        fixture.SnapshotRequestId = Guid.NewGuid();

        // Act / Assert
        Assert.Throws<ValidationException>(() => Analyze(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-13")]
    public void SCR13_Analyze_RejectsMismatchedSnapshotRequestType()
    {
        // Arrange
        var fixture = AnalysisFixture(ScreeningRequestType.SOS);
        fixture.SnapshotRequestType = ScreeningRequestType.ReliefRequest;

        // Act / Assert
        Assert.Throws<ValidationException>(() => Analyze(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-14")]
    public void SCR14_Analyze_RejectsEvidenceForDifferentRequestIdOrType()
    {
        // Arrange
        var wrongId = AnalysisFixture();
        wrongId.AddEvidence(ScreeningFlagType.LocationInconsistency, true, evidenceRequestId: Guid.NewGuid());
        var wrongType = AnalysisFixture(ScreeningRequestType.SOS);
        wrongType.AddEvidence(ScreeningFlagType.LocationInconsistency, true, evidenceRequestType: ScreeningRequestType.ReliefRequest);

        // Act / Assert
        Assert.Throws<ValidationException>(() => Analyze(wrongId, FixedUtc));
        Assert.Throws<ValidationException>(() => Analyze(wrongType, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-15")]
    public void SCR15_Analyze_RejectsNullEvidenceEntry()
    {
        // Arrange
        var fixture = AnalysisFixture();
        fixture.AddNullEvidence();

        // Act / Assert
        Assert.Throws<ValidationException>(() => Analyze(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-16")]
    public void SCR16_Analyze_RejectsUndefinedEvidenceFlagType()
    {
        // Arrange
        var fixture = AnalysisFixture();
        fixture.AddEvidence((ScreeningFlagType)999, isVerified: true);

        // Act / Assert
        Assert.Throws<ValidationException>(() => Analyze(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-17")]
    public void SCR17_Analyze_EmptyRelatedRequestIdCannotCreateDuplicateFlag()
    {
        // Arrange
        var fixture = AnalysisFixture(hasDuplicate: true);
        fixture.AddEvidence(ScreeningFlagType.PotentialDuplicate, true, Guid.Empty);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Empty(result.Flags);
        Assert.Equal(ScreeningOutcome.NoFlagsDetected, result.Outcome);
    }

    [Fact]
    [Trait("TestCase", "SCR-18")]
    public void SCR18_Analyze_SelfReferencingDuplicateEvidenceCannotCreateDuplicateFlag()
    {
        // Arrange
        var fixture = AnalysisFixture(hasDuplicate: true);
        fixture.AddEvidence(ScreeningFlagType.PotentialDuplicate, true, fixture.RequestId);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.Empty(result.Flags);
        Assert.Equal(ScreeningOutcome.NoFlagsDetected, result.Outcome);
    }

    [Fact]
    [Trait("TestCase", "SCR-19")]
    public void SCR19_Analyze_RejectsEmptyTrustedAnalyzerIdentity()
    {
        // Arrange
        var fixture = AnalysisFixture();
        fixture.AnalyzerId = Guid.Empty;

        // Act / Assert
        Assert.Throws<ArgumentException>(() => Analyze(fixture, FixedUtc));
    }

    [Fact]
    [Trait("TestCase", "SCR-20")]
    public void SCR20_Analyze_FlaggedAndInsufficientResultsRemainPendingReview()
    {
        // Arrange
        var flagged = AnalysisFixture(hasInformationInconsistency: true);
        flagged.AddEvidence(ScreeningFlagType.InformationInconsistency, true);
        var insufficient = AnalysisFixture(evidenceSufficient: false, missingRequiredInformation: true);

        // Act
        var flaggedResult = Analyze(flagged, FixedUtc);
        var insufficientResult = Analyze(insufficient, FixedUtc);

        // Assert
        Assert.Equal(ScreeningOutcome.FlaggedForHumanReview, flaggedResult.Outcome);
        Assert.Equal(ScreeningReviewStatus.PendingReview, flaggedResult.ReviewStatus);
        Assert.Equal(ScreeningOutcome.InsufficientInformation, insufficientResult.Outcome);
        Assert.Equal(ScreeningReviewStatus.PendingReview, insufficientResult.ReviewStatus);
    }

    [Fact]
    [Trait("TestCase", "SCR-21")]
    public void SCR21_Review_AuthorizedReviewerCanReviewPendingResult()
    {
        // Arrange
        var result = PendingResult();
        var reviewerId = Guid.NewGuid();
        var request = ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Reviewed evidence");

        // Act
        var reviewed = Review(result, result.Id, request, Reviewer(result.Id, reviewerId, true), FixedUtc);

        // Assert
        Assert.Same(result, reviewed);
        Assert.Equal(ScreeningReviewStatus.Reviewed, result.ReviewStatus);
        Assert.Equal(FixedUtc, result.ReviewedAtUtc);
        var review = Assert.Single(result.Reviews);
        Assert.Equal(result.Id, review.ScreeningResultId);
        Assert.Equal(reviewerId, review.ReviewerUserId);
        Assert.Equal("Reviewed evidence", review.ReviewReason);
        Assert.Equal(FixedUtc, review.ReviewedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "SCR-22")]
    public void SCR22_Review_RejectsUnauthorizedReviewer()
    {
        // Arrange
        var result = PendingResult();
        var reviewer = Reviewer(result.Id, Guid.NewGuid(), authorized: false);
        var before = ReviewSnapshot(result);

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Review(result, result.Id,
            ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Reason"), reviewer, FixedUtc));
        Assert.Equal(before, ReviewSnapshot(result));
    }

    [Fact]
    [Trait("TestCase", "SCR-23")]
    public void SCR23_Review_RejectsMismatchedReviewerOrScreeningResultIdentity()
    {
        // Arrange
        var mismatchedReviewer = PendingResult();
        var otherReviewer = Reviewer(Guid.NewGuid(), Guid.NewGuid(), true);
        var mismatchedResult = PendingResult();
        var request = ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Reason");

        // Act / Assert
        Assert.Throws<UnauthorizedAccessException>(() => Review(mismatchedReviewer, mismatchedReviewer.Id, request, otherReviewer, FixedUtc));
        Assert.Throws<UnauthorizedAccessException>(() => Review(mismatchedResult, Guid.NewGuid(), request,
            Reviewer(mismatchedResult.Id, Guid.NewGuid(), true), FixedUtc));
        Assert.Empty(mismatchedReviewer.Reviews);
        Assert.Empty(mismatchedResult.Reviews);
    }

    [Theory]
    [InlineData(ScreeningReviewStatus.Reviewed)]
    [InlineData(ScreeningReviewStatus.NotRequired)]
    [Trait("TestCase", "SCR-24")]
    public void SCR24_Review_RejectsNonPendingResultsWithoutMutation(ScreeningReviewStatus status)
    {
        // Arrange
        var result = PendingResult();
        result.ReviewStatus = status;
        var before = ReviewSnapshot(result);

        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => Review(result, result.Id,
            ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Reason"), Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc));
        Assert.Equal(before, ReviewSnapshot(result));
    }

    [Fact]
    [Trait("TestCase", "SCR-25")]
    public void SCR25_Review_DismissFlagsCompletesReviewAndRecordsDecision()
    {
        // Arrange
        var result = PendingResult();
        var reviewerId = Guid.NewGuid();

        // Act
        Review(result, result.Id, ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Checked"),
            Reviewer(result.Id, reviewerId, true), FixedUtc);

        // Assert
        Assert.Equal(ScreeningReviewStatus.Reviewed, result.ReviewStatus);
        Assert.Equal(FixedUtc, result.ReviewedAtUtc);
        Assert.Equal(ScreeningReviewDecision.DismissFlags, Assert.Single(result.Reviews).Decision);
    }

    [Fact]
    [Trait("TestCase", "SCR-26")]
    public void SCR26_Review_FurtherVerificationLeavesResultPendingWithoutFinalTimestamp()
    {
        // Arrange
        var result = PendingResult();
        var reviewedAt = FixedUtc;

        // Act
        Review(result, result.Id, ValidReviewRequest(ScreeningReviewDecision.RequiresFurtherVerification, "Verify source"),
            Reviewer(result.Id, Guid.NewGuid(), true), reviewedAt);

        // Assert
        Assert.Equal(ScreeningReviewStatus.PendingReview, result.ReviewStatus);
        Assert.Null(result.ReviewedAtUtc);
        Assert.Equal(ScreeningReviewDecision.RequiresFurtherVerification, Assert.Single(result.Reviews).Decision);
    }

    [Fact]
    [Trait("TestCase", "SCR-27")]
    public void SCR27_Review_ConfirmConcernCompletesOnlyTheScreeningReview()
    {
        // Arrange
        var result = PendingResult();
        var requestId = result.RequestId;
        var outcome = result.Outcome;

        // Act
        Review(result, result.Id, ValidReviewRequest(ScreeningReviewDecision.ConfirmConcern, "Concern confirmed"),
            Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc);

        // Assert
        Assert.Equal(ScreeningReviewStatus.Reviewed, result.ReviewStatus);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(requestId, result.RequestId);
        Assert.Equal(ScreeningReviewDecision.ConfirmConcern, Assert.Single(result.Reviews).Decision);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [Trait("TestCase", "SCR-28")]
    public void SCR28_Review_RejectsNullEmptyOrWhitespaceReason(string? reason)
    {
        // Arrange
        var result = PendingResult();
        var before = ReviewSnapshot(result);
        var request = ValidReviewRequest(ScreeningReviewDecision.DismissFlags, reason);

        // Act / Assert
        Assert.Throws<ValidationException>(() => Review(result, result.Id, request, Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc));
        Assert.Equal(before, ReviewSnapshot(result));
    }

    [Fact]
    [Trait("TestCase", "SCR-29")]
    public void SCR29_Review_TrimsReasonBeforeStoring()
    {
        // Arrange
        var result = PendingResult();
        var request = ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "  Trimmed reason  ");

        // Act
        Review(result, result.Id, request, Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc);

        // Assert
        Assert.Equal("Trimmed reason", Assert.Single(result.Reviews).ReviewReason);
    }

    [Fact]
    [Trait("TestCase", "SCR-30")]
    public void SCR30_Review_PreservesPriorReviewHistoryAcrossPermittedReviews()
    {
        // Arrange
        var result = PendingResult();
        var previous = new RequestScreeningReview
        {
            Id = Guid.NewGuid(), ScreeningResultId = result.Id, ReviewerUserId = Guid.NewGuid(),
            Decision = ScreeningReviewDecision.RequiresFurtherVerification, ReviewReason = "Earlier review",
            ReviewedAtUtc = FixedUtc.AddMinutes(-10)
        };
        result.Reviews.Add(previous);

        // Act
        Review(result, result.Id, ValidReviewRequest(ScreeningReviewDecision.RequiresFurtherVerification, "More verification"),
            Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc);
        Review(result, result.Id, ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Resolved"),
            Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc.AddMinutes(5));

        // Assert
        Assert.Equal(3, result.Reviews.Count);
        Assert.Same(previous, result.Reviews.First());
        Assert.Equal("Earlier review", result.Reviews.First().ReviewReason);
        Assert.Equal(FixedUtc.AddMinutes(5), result.ReviewedAtUtc);
    }

    [Theory]
    [InlineData(DateTimeKind.Local)]
    [InlineData(DateTimeKind.Unspecified)]
    [Trait("TestCase", "SCR-31")]
    public void SCR31_AnalyzeAndReview_RejectNonUtcTimestamps(DateTimeKind kind)
    {
        // Arrange
        var timestamp = DateTime.SpecifyKind(FixedUtc, kind);
        var fixture = AnalysisFixture();
        var result = PendingResult();
        var before = ReviewSnapshot(result);

        // Act / Assert
        Assert.Throws<ArgumentException>(() => Analyze(fixture, timestamp));
        Assert.Throws<ArgumentException>(() => Review(result, result.Id,
            ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Reason"), Reviewer(result.Id, Guid.NewGuid(), true), timestamp));
        Assert.Equal(before, ReviewSnapshot(result));
    }

    [Fact]
    [Trait("TestCase", "SCR-32")]
    public void SCR32_Review_RejectsChronologicallyInvalidTimestampsWithoutMutation()
    {
        // Arrange
        var beforeAnalysis = PendingResult();
        beforeAnalysis.AnalyzedAtUtc = FixedUtc.AddMinutes(1);
        var beforePrevious = PendingResult();
        beforePrevious.Reviews.Add(new RequestScreeningReview
        {
            Id = Guid.NewGuid(), ScreeningResultId = beforePrevious.Id, ReviewerUserId = Guid.NewGuid(),
            Decision = ScreeningReviewDecision.RequiresFurtherVerification, ReviewReason = "Future review",
            ReviewedAtUtc = FixedUtc.AddMinutes(1)
        });
        var analysisSnapshot = ReviewSnapshot(beforeAnalysis);
        var historySnapshot = ReviewSnapshot(beforePrevious);
        var request = ValidReviewRequest(ScreeningReviewDecision.DismissFlags, "Reason");

        // Act / Assert
        Assert.Throws<ValidationException>(() => Review(beforeAnalysis, beforeAnalysis.Id, request,
            Reviewer(beforeAnalysis.Id, Guid.NewGuid(), true), FixedUtc));
        Assert.Throws<ValidationException>(() => Review(beforePrevious, beforePrevious.Id, request,
            Reviewer(beforePrevious.Id, Guid.NewGuid(), true), FixedUtc));
        Assert.Equal(analysisSnapshot, ReviewSnapshot(beforeAnalysis));
        Assert.Equal(historySnapshot, ReviewSnapshot(beforePrevious));
    }

    [Fact]
    [Trait("TestCase", "SCR-33")]
    public void SCR33_Analyze_GeneratesIdsTimestampsAndCurrentRuleSetVersion()
    {
        // Arrange
        var fixture = AnalysisFixture(hasLocationInconsistency: true);
        fixture.AddEvidence(ScreeningFlagType.LocationInconsistency, true);

        // Act
        var result = Analyze(fixture, FixedUtc);

        // Assert
        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.Equal(FixedUtc, result.AnalyzedAtUtc);
        Assert.Equal("provisional-1.1", result.RuleSetVersion);
        var flag = Assert.Single(result.Flags);
        Assert.NotEqual(Guid.Empty, flag.Id);
        Assert.Equal(result.Id, flag.ScreeningResultId);
        Assert.Equal(FixedUtc, flag.DetectedAtUtc);
    }

    [Fact]
    [Trait("TestCase", "SCR-34")]
    public void SCR34_ToResponse_ExcludesActorsRelatedRequestIdsAndPrivateReasons()
    {
        // Arrange
        var result = PendingResult();
        var analyzerId = Guid.NewGuid();
        var reviewerId = Guid.NewGuid();
        var relatedRequestId = Guid.NewGuid();
        result.AnalyzedByActorUserId = analyzerId;
        result.Flags.Add(new RequestScreeningFlag
        {
            Id = Guid.NewGuid(), ScreeningResultId = result.Id, Type = ScreeningFlagType.PotentialDuplicate,
            Severity = ScreeningFlagSeverity.Medium, Explanation = "Fixed safe explanation",
            RelatedRequestId = relatedRequestId, DetectedAtUtc = FixedUtc
        });
        result.Reviews.Add(new RequestScreeningReview
        {
            Id = Guid.NewGuid(), ScreeningResultId = result.Id, ReviewerUserId = reviewerId,
            Decision = ScreeningReviewDecision.ConfirmConcern, ReviewReason = "PRIVATE_REVIEW_REASON", ReviewedAtUtc = FixedUtc
        });

        // Act
        var response = Invoke<ScreeningResultResponse>("ToResponse", [typeof(RequestScreeningResult)], result);
        var json = JsonSerializer.Serialize(response);

        // Assert
        Assert.DoesNotContain(analyzerId.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain(reviewerId.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain(relatedRequestId.ToString(), json, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE_REVIEW_REASON", json, StringComparison.Ordinal);
        Assert.DoesNotContain("AnalyzedByActorUserId", typeof(ScreeningResultResponse).GetProperties().Select(p => p.Name));
        Assert.DoesNotContain("RelatedRequestId", typeof(ScreeningFlagResponse).GetProperties().Select(p => p.Name));
        Assert.DoesNotContain("ReviewReason", typeof(ScreeningReviewResponse).GetProperties().Select(p => p.Name));
        Assert.Null(GetNullableProperty<DateTime>(response, "ReviewedAtUtc"));
    }

    [Fact]
    [Trait("TestCase", "SCR-35")]
    public void SCR35_AnalyzeAndReview_ExposeAdvisoryOutcomesWithoutRequestRejection()
    {
        // Arrange
        var fixture = AnalysisFixture(hasInformationInconsistency: true);
        fixture.AddEvidence(ScreeningFlagType.InformationInconsistency, true);
        var result = Analyze(fixture, FixedUtc);
        var originalRequestId = result.RequestId;

        // Act
        Review(result, result.Id, ValidReviewRequest(ScreeningReviewDecision.ConfirmConcern, "Concern confirmed"),
            Reviewer(result.Id, Guid.NewGuid(), true), FixedUtc.AddMinutes(1));

        // Assert
        Assert.Equal(ScreeningOutcome.FlaggedForHumanReview, result.Outcome);
        Assert.Equal(ScreeningReviewStatus.Reviewed, result.ReviewStatus);
        Assert.Equal(originalRequestId, result.RequestId);
        Assert.DoesNotContain("Rejected", Enum.GetNames<ScreeningOutcome>());
    }

    private static AnalysisFixtureData AnalysisFixture(
        ScreeningRequestType requestType = ScreeningRequestType.SOS,
        bool evidenceSufficient = true,
        bool hasDuplicate = false,
        bool hasLocationInconsistency = false,
        bool hasInformationInconsistency = false,
        bool missingRequiredInformation = false)
    {
        var requestId = Guid.NewGuid();
        return new AnalysisFixtureData
        {
            RequestId = requestId,
            AnalyzerId = Guid.NewGuid(),
            Request = new AnalyzeScreeningRequest { RequestType = requestType },
            SnapshotRequestId = requestId,
            SnapshotRequestType = requestType,
            EvidenceSufficient = evidenceSufficient,
            HasPotentialDuplicateEvidence = hasDuplicate,
            HasLocationInconsistencyEvidence = hasLocationInconsistency,
            HasInformationInconsistencyEvidence = hasInformationInconsistency,
            MissingRequiredInformation = missingRequiredInformation,
            Evidence = NewEvidenceList()
        };
    }

    private static RequestScreeningResult Analyze(AnalysisFixtureData fixture, DateTime utcNow)
    {
        var snapshot = CreateInternalRecord("TrustedScreeningRequestSnapshot", fixture.SnapshotRequestId,
            fixture.SnapshotRequestType, fixture.EvidenceSufficient, fixture.HasPotentialDuplicateEvidence,
            fixture.HasLocationInconsistencyEvidence, fixture.HasInformationInconsistencyEvidence,
            fixture.MissingRequiredInformation);
        return Invoke<RequestScreeningResult>(
            "Analyze",
            [typeof(Guid), typeof(AnalyzeScreeningRequest), typeof(Guid), InternalType("TrustedScreeningRequestSnapshot"), EvidenceEnumerableType, typeof(DateTime?)],
            fixture.RequestId, fixture.Request, fixture.AnalyzerId, snapshot, fixture.Evidence, utcNow);
    }

    private static RequestScreeningResult PendingResult() => new()
    {
        Id = Guid.NewGuid(),
        RequestId = Guid.NewGuid(),
        RequestType = ScreeningRequestType.SOS,
        Outcome = ScreeningOutcome.FlaggedForHumanReview,
        ReviewStatus = ScreeningReviewStatus.PendingReview,
        RuleSetVersion = "provisional-1.1",
        AnalyzedByActorUserId = Guid.NewGuid(),
        AnalyzedAtUtc = FixedUtc.AddHours(-1),
        Flags = [],
        Reviews = []
    };

    private static ReviewScreeningRequest ValidReviewRequest(ScreeningReviewDecision decision, string? reason) => new()
    {
        Decision = decision,
        ReviewReason = reason!
    };

    private static object Reviewer(Guid resultId, Guid reviewerId, bool authorized) =>
        CreateInternalRecord("TrustedScreeningReviewer", resultId, reviewerId, authorized);

    private static RequestScreeningResult Review(RequestScreeningResult result, Guid resultId,
        ReviewScreeningRequest request, object reviewer, DateTime utcNow) => Invoke<RequestScreeningResult>(
        "Review",
        [typeof(RequestScreeningResult), typeof(Guid), typeof(ReviewScreeningRequest), InternalType("TrustedScreeningReviewer"), typeof(DateTime?)],
        result, resultId, request, reviewer, utcNow);

    private static object? Invoke(string name, Type[] parameterTypes, params object?[] arguments)
    {
        var method = typeof(ScreeningService).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic,
            binder: null, types: parameterTypes, modifiers: null)
            ?? throw new MissingMethodException(typeof(ScreeningService).FullName, name);
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }
    }

    private static T Invoke<T>(string name, Type[] parameterTypes, params object?[] arguments) =>
        (T)(Invoke(name, parameterTypes, arguments) ?? throw new InvalidOperationException($"{name} returned null."));

    private static T? InvokeNullable<T>(string name, Type[] parameterTypes, params object?[] arguments) where T : struct =>
        (T?)Invoke(name, parameterTypes, arguments);

    private static T? GetNullableProperty<T>(object instance, string name) where T : struct
    {
        var property = instance.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public)
            ?? throw new MissingMemberException(instance.GetType().FullName, name);
        return (T?)property.GetValue(instance);
    }

    private static Type EvidenceEnumerableType => typeof(IEnumerable<>).MakeGenericType(EvidenceType);

    private static IList NewEvidenceList() => (IList)(Activator.CreateInstance(typeof(List<>).MakeGenericType(EvidenceType))
        ?? throw new InvalidOperationException("Could not create trusted evidence list."));

    private static object Evidence(Guid requestId, ScreeningRequestType requestType, ScreeningFlagType type,
        bool isVerified, Guid? relatedRequestId = null) =>
        CreateInternalRecord("TrustedScreeningEvidence", requestId, requestType, type, isVerified, relatedRequestId);

    private static object CreateInternalRecord(string name, params object?[] args)
    {
        var type = InternalType(name);
        var constructor = type.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Single(candidate => candidate.GetParameters().Length == args.Length);
        return constructor.Invoke(args);
    }

    private static Type InternalType(string name) => ApiAssembly.GetType(ReliefNamespace + name, throwOnError: true)!;

    private static (ScreeningReviewStatus Status, DateTime? ReviewedAt, int ReviewCount, string? FirstReason) ReviewSnapshot(RequestScreeningResult result) =>
        (result.ReviewStatus, result.ReviewedAtUtc, result.Reviews.Count, result.Reviews.FirstOrDefault()?.ReviewReason);

    private sealed class AnalysisFixtureData
    {
        public required Guid RequestId { get; init; }
        public required Guid AnalyzerId { get; set; }
        public required AnalyzeScreeningRequest Request { get; init; }
        public required Guid SnapshotRequestId { get; set; }
        public required ScreeningRequestType SnapshotRequestType { get; set; }
        public required bool EvidenceSufficient { get; init; }
        public required bool HasPotentialDuplicateEvidence { get; init; }
        public required bool HasLocationInconsistencyEvidence { get; init; }
        public required bool HasInformationInconsistencyEvidence { get; init; }
        public required bool MissingRequiredInformation { get; init; }
        public required IList Evidence { get; init; }

        public void AddEvidence(ScreeningFlagType type, bool isVerified, Guid? relatedRequestId = null,
            Guid? evidenceRequestId = null, ScreeningRequestType? evidenceRequestType = null) =>
            Evidence.Add(ScreeningServiceTests.Evidence(evidenceRequestId ?? RequestId, evidenceRequestType ?? Request.RequestType!.Value,
                type, isVerified, relatedRequestId));

        public void AddNullEvidence() => Evidence.Add(null);
    }
}
