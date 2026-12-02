namespace Aran.Api.Modules.RescueLink.Relief;

/// <summary>
/// Placeholder seam for Developer 02 logistics contracts.
/// No inventory, donation or delivery implementation exists in this repository.
/// </summary>
public interface IReliefLogisticsGateway
{
    /// <summary>Returns false until an approved inventory/delivery provider is registered.</summary>
    bool IsAvailable { get; }
}

public sealed class UnavailableReliefLogisticsGateway : IReliefLogisticsGateway
{
    public bool IsAvailable => false;
}
