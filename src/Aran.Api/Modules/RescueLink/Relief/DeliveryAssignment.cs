namespace Aran.Api.Modules.RescueLink.Relief;

public class DeliveryAssignment
{
    public Guid Id { get; set; }

    public Guid DeliveryId { get; set; }

    public Guid AssignedActorUserId { get; set; }

    public DeliveryActorType ActorType { get; set; }

    public Guid AssignedByUserId { get; set; }

    public DeliveryAssignmentStatus Status { get; set; } = DeliveryAssignmentStatus.Pending;

    public DateTime AssignedAtUtc { get; set; }

    public DateTime? RespondedAtUtc { get; set; }

    public string? RejectionReason { get; set; }
}
