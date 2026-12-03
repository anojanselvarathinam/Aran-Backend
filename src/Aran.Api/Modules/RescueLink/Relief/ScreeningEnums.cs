namespace Aran.Api.Modules.RescueLink.Relief;

// Provisional enum values and shared request relationships; confirm during integration.
public enum ScreeningRequestType
{
    SOS,
    ReliefRequest
}

// Advisory screening outcomes only; none represent automatic rejection or verified authenticity.
public enum ScreeningOutcome
{
    NoFlagsDetected,
    FlaggedForHumanReview,
    InsufficientInformation
}

// Provisional review workflow values; review remains separate from emergency processing.
public enum ScreeningReviewStatus
{
    NotRequired,
    PendingReview,
    Reviewed
}

// Provisional indicators of possible inconsistencies, not determinations of fraud.
public enum ScreeningFlagType
{
    PotentialDuplicate,
    LocationInconsistency,
    InformationInconsistency,
    MissingInformation
}

// Provisional values for prioritizing human review only.
public enum ScreeningFlagSeverity
{
    Low,
    Medium,
    High
}

// Provisional human review decisions; none automatically reject or suppress a request.
public enum ScreeningReviewDecision
{
    DismissFlags,
    RequiresFurtherVerification,
    ConfirmConcern
}
