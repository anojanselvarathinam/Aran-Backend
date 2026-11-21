using System.Numerics;

namespace Aran.Api.Modules.NearFix.Quotations;

/// <summary>Validated itemized LKR amounts. Labor is kept separate from fees and parts.</summary>
internal sealed record ItemizedQuotationAmounts
{
    public ItemizedQuotationAmounts(decimal labor, decimal inspectionFee, decimal materialsOrParts)
    {
        ValidateNonnegative(labor, nameof(labor));
        ValidateNonnegative(inspectionFee, nameof(inspectionFee));
        ValidateNonnegative(materialsOrParts, nameof(materialsOrParts));
        Labor = labor;
        InspectionFee = inspectionFee;
        MaterialsOrParts = materialsOrParts;
        Total = SumExactly(labor, inspectionFee, materialsOrParts);
    }

    public decimal Labor { get; }
    public decimal InspectionFee { get; }
    public decimal MaterialsOrParts { get; }
    public decimal Total { get; }

    internal static void ValidateNonnegative(decimal? amount, string parameterName, string message = "Amounts must be non-negative.")
    {
        if (amount is < 0)
            throw new ArgumentOutOfRangeException(parameterName, message);
    }

    private static decimal SumExactly(decimal labor, decimal inspectionFee, decimal materialsOrParts)
    {
        // Align the decimal coefficients before adding so intermediate rounding cannot lose an amount.
        var amounts = new[] { decimal.GetBits(labor), decimal.GetBits(inspectionFee), decimal.GetBits(materialsOrParts) };
        var scale = amounts.Max(bits => bits[3] >> 16);
        var coefficient = BigInteger.Zero;
        foreach (var bits in amounts)
        {
            var value = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
            coefficient += value * BigInteger.Pow(10, scale - (bits[3] >> 16));
        }

        var maxCoefficient = (BigInteger)decimal.MaxValue;
        while (coefficient > maxCoefficient && scale > 0 && coefficient % 10 == 0)
        {
            coefficient /= 10;
            scale--;
        }

        if (coefficient > maxCoefficient)
            throw new OverflowException("The itemized total cannot be represented exactly as a decimal.");

        return new decimal(unchecked((int)(uint)(coefficient & uint.MaxValue)),
            unchecked((int)(uint)((coefficient >> 32) & uint.MaxValue)),
            unchecked((int)(uint)(coefficient >> 64)), false, (byte)scale);
    }
}
