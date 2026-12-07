namespace Aran.Api.Modules.RescueLink.Donations;

public enum DonationStatus
{
    Pending,
    Accepted,
    Rejected,
    Withdrawn,
    AwaitingReceipt,
    PartiallyReceived,
    Received
}

public enum DonationDeliveryMethod
{
    SelfDelivery,
    VolunteerCollection
}

public enum DonationCategory
{
    Food,
    DrinkingWater,
    MedicalSupplies,
    TemporaryShelterSupplies,
    Clothing,
    BabySupplies,
    HygieneSupplies,
    Other
}
