using Aran.Api.Modules.NearFix.Providers;
using Aran.Api.Modules.NearFix.ServiceDiscovery;

namespace Aran.Api.Modules.NearFix.Quotations;

/// <summary>
/// Provisional LKR amounts supplied by backend code for the selected provider, category,
/// and service. Null means unknown. Use an explicit zero for a component with no charge.
/// </summary>
internal sealed record ServiceEstimatePrices(decimal? Labor, decimal? InspectionFee, decimal? MaterialsOrParts);

internal sealed record ServiceEstimate(decimal Labor, decimal InspectionFee, decimal MaterialsOrParts, decimal Total)
{
    public string Currency => "LKR";
}

internal enum ServiceEstimateStatus
{
    Available,
    PricingUnavailable,
    ProviderIneligible,
    ServiceNotOffered
}

internal sealed record ServiceEstimateResult(ServiceEstimateStatus Status, ServiceEstimate? Estimate = null);

internal static class ServiceEstimateCalculator
{
    public static ServiceEstimateResult Calculate(
        Guid? providerId,
        Guid? categoryId,
        ResolvedServiceArea? serviceArea,
        string serviceName,
        ProviderProfileInput? profile,
        ServiceEstimatePrices? prices)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        var eligibleProfile = ProviderProfileLookup.Find(providerId, categoryId, serviceArea, profile);
        if (eligibleProfile is null)
            return new ServiceEstimateResult(ServiceEstimateStatus.ProviderIneligible);

        if (!eligibleProfile.OfferedServices.Contains(serviceName, StringComparer.Ordinal))
            return new ServiceEstimateResult(ServiceEstimateStatus.ServiceNotOffered);

        if (prices is { Labor: < 0 } or { InspectionFee: < 0 } or { MaterialsOrParts: < 0 })
            throw new ArgumentOutOfRangeException(nameof(prices), "Estimate amounts must be non-negative.");

        if (prices is not { Labor: decimal labor, InspectionFee: decimal inspectionFee, MaterialsOrParts: decimal parts })
            return new ServiceEstimateResult(ServiceEstimateStatus.PricingUnavailable);

        var estimate = new ServiceEstimate(labor, inspectionFee, parts, labor + inspectionFee + parts);
        return new ServiceEstimateResult(ServiceEstimateStatus.Available, estimate);
    }
}
