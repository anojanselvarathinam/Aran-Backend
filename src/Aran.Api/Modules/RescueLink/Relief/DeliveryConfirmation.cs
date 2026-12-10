namespace Aran.Api.Modules.RescueLink.Relief;

public class DeliveryConfirmation
{
    public Guid Id { get; set; }

    public Guid DeliveryId { get; set; }

    public Guid DeliveryItemId { get; set; }

    public decimal ConfirmedReceivedQuantity { get; set; }

    public decimal MissingQuantity { get; set; }

    public Guid ConfirmingActorUserId { get; set; }

    public string ConfirmationOperationReference { get; set; } = string.Empty;

    /// <summary>OperationReference-V1 canonical bytes, derived by OperationReferenceNormalizer.</summary>
    public byte[] ConfirmationOperationReferenceKey { get; set; } = [];

    public string? DiscrepancyNotes { get; set; }

    public DateTime ConfirmedAtUtc { get; set; }
}
