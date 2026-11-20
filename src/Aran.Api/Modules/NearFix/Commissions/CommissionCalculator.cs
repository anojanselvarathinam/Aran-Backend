namespace Aran.Api.Modules.NearFix.Commissions;

/// <summary>
/// Calculates commission on the final eligible labor amount in LKR.
/// Exclude separately itemized materials and parts from that amount.
/// The result is a calculation only and provides no evidence of payment or collection.
/// Any future integration must apply commission only to completed, paid NearFix jobs.
/// </summary>
internal static class CommissionCalculator
{
    private const decimal FirstThreshold = 10_000m;
    private const decimal SecondThreshold = 50_000m;

    public static decimal Calculate(decimal eligibleLaborLkr)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(eligibleLaborLkr);

        var firstBand = Math.Min(eligibleLaborLkr, FirstThreshold);
        var secondBand = Math.Clamp(eligibleLaborLkr - FirstThreshold, 0m, SecondThreshold - FirstThreshold);
        var thirdBand = Math.Max(eligibleLaborLkr - SecondThreshold, 0m);

        return firstBand * 0.10m + secondBand * 0.15m + thirdBand * 0.20m;
    }
}
