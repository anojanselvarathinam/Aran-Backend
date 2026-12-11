namespace Aran.Api.Modules.RescueLink.Relief;

// Provisional route relationships and workflow values; confirm during integration.
public enum DeliveryRouteType
{
    DonorToHub,
    DonorToShelter,
    HubToHub,
    HubToShelter,
    DonorToRecipient
}

// Provisional workflow values; confirm during integration.
public enum DeliveryStatus
{
    PendingAssignment,
    Assigned,
    Accepted,
    PickedUp,
    InTransit,
    AwaitingConfirmation,
    PartiallyDelivered,
    Delivered,
    Cancelled
}

// Provisional identity types; confirm shared identity mapping during integration.
public enum DeliveryActorType
{
    Donor,
    Volunteer,
    AuthorizedHubStaff
}

// Provisional workflow values; confirm during integration.
public enum DeliveryAssignmentStatus
{
    Pending,
    Accepted,
    Rejected,
    Cancelled
}
