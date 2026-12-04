using System.ComponentModel.DataAnnotations;
using System.Text;
using Aran.Api.Common;

namespace Aran.UnitTests;

public sealed class OperationReferenceNormalizerTests
{
    [Fact]
    public void Normalize_CaseDifferencesProduceTheSameCanonicalKey()
    {
        var upper = OperationReferenceNormalizer.Normalize("Donation-RCPT-42");
        var lower = OperationReferenceNormalizer.Normalize("donation-rcpt-42");

        Assert.Equal("Donation-RCPT-42", upper.Value);
        Assert.True(OperationReferenceNormalizer.KeysEqual(upper.CanonicalKey, lower.CanonicalKey));
    }

    [Fact]
    public void Normalize_UsesUnicodeSimpleCaseFoldingWithoutFullOrTurkicFolding()
    {
        var kelvin = OperationReferenceNormalizer.Normalize("Key");
        var key = OperationReferenceNormalizer.Normalize("KEY");
        var sharpS = OperationReferenceNormalizer.Normalize("straße");
        var ss = OperationReferenceNormalizer.Normalize("strasse");
        var dottedI = OperationReferenceNormalizer.Normalize("İ");
        var dotlessI = OperationReferenceNormalizer.Normalize("ı");
        var latinI = OperationReferenceNormalizer.Normalize("i");

        Assert.True(OperationReferenceNormalizer.KeysEqual(kelvin.CanonicalKey, key.CanonicalKey));
        Assert.False(OperationReferenceNormalizer.KeysEqual(sharpS.CanonicalKey, ss.CanonicalKey));
        Assert.False(OperationReferenceNormalizer.KeysEqual(dottedI.CanonicalKey, latinI.CanonicalKey));
        Assert.False(OperationReferenceNormalizer.KeysEqual(dotlessI.CanonicalKey, latinI.CanonicalKey));
    }

    [Fact]
    public void Normalize_PreservesSinhalaTamilAndDoesNotApplyUnicodeNormalization()
    {
        const string sinhala = "පරිත්‍යාග-අංක-7";
        const string tamil = "நிவாரணம்-எண்-7";
        var sinhalaResult = OperationReferenceNormalizer.Normalize(sinhala);
        var tamilResult = OperationReferenceNormalizer.Normalize(tamil);
        var composed = OperationReferenceNormalizer.Normalize("é");
        var decomposed = OperationReferenceNormalizer.Normalize("e\u0301");

        Assert.Equal(sinhala, sinhalaResult.Value);
        Assert.Equal(Encoding.UTF8.GetBytes(sinhala), sinhalaResult.CanonicalKey);
        Assert.Equal(tamil, tamilResult.Value);
        Assert.Equal(Encoding.UTF8.GetBytes(tamil), tamilResult.CanonicalKey);
        Assert.False(OperationReferenceNormalizer.KeysEqual(composed.CanonicalKey, decomposed.CanonicalKey));
    }

    [Fact]
    public void Normalize_TrimsOnlyPinnedUnicodeWhiteSpaceAndRetainsTrimmedOriginal()
    {
        var normalized = OperationReferenceNormalizer.Normalize("\u3000 Ref-01 \u0085");
        var controlNotWhitespace = OperationReferenceNormalizer.Normalize("\u001CRef-01\u001C");

        Assert.Equal("Ref-01", normalized.Value);
        Assert.Equal("\u001CRef-01\u001C", controlNotWhitespace.Value);
        Assert.Equal(OperationReferenceNormalizer.ContractVersion, "OperationReference-V1");
        Assert.Equal(OperationReferenceNormalizer.UnicodeVersion, "16.0.0");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \u3000\u0085")]
    [InlineData("bad\0reference")]
    [Trait("Category", "OperationReference")]
    public void Normalize_RejectsBlankAndNulReferences(string? input)
    {
        Assert.Throws<ValidationException>(() => OperationReferenceNormalizer.Normalize(input));
    }

    [Fact]
    public void Normalize_RejectsUnpairedHighAndLowSurrogatesConstructedAtRuntime()
    {
        var unpairedHigh = new string(new[] { 'a', '\uD800', 'b' });
        var unpairedLow = new string(new[] { 'a', '\uDC00', 'b' });

        Assert.Throws<ValidationException>(() => OperationReferenceNormalizer.Normalize(unpairedHigh));
        Assert.Throws<ValidationException>(() => OperationReferenceNormalizer.Normalize(unpairedLow));
    }

    [Fact]
    public void Normalize_AcceptsTheValidReplacementCharacter()
    {
        const string replacementCharacter = "a\uFFFD-b";

        var result = OperationReferenceNormalizer.Normalize(replacementCharacter);

        Assert.Equal(replacementCharacter, result.Value);
        Assert.Equal(Encoding.UTF8.GetBytes(replacementCharacter), result.CanonicalKey);
    }

    [Fact]
    public void Normalize_EnforcesMaximumLengthInUtf16CodeUnits()
    {
        var maxLength = OperationReferenceNormalizer.Normalize(new string('a', 128));

        Assert.Equal(128, maxLength.Value.Length);
        Assert.Throws<ValidationException>(() => OperationReferenceNormalizer.Normalize(new string('a', 129)));
    }

    [Fact]
    public void Normalize_FoldsSupplementaryPlaneCasePairs()
    {
        var capitalDeseret = OperationReferenceNormalizer.Normalize("\U00010400-ref");
        var smallDeseret = OperationReferenceNormalizer.Normalize("\U00010428-REF");

        Assert.True(OperationReferenceNormalizer.KeysEqual(capitalDeseret.CanonicalKey, smallDeseret.CanonicalKey));
    }
}
