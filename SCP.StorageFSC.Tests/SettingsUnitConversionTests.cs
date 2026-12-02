// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using scp.filestorage.webui.Models;

namespace SCP.StorageFSC.Tests;

/// <summary>
/// Exercises exact conversion between displayed transfer units and canonical byte counts.
/// </summary>
public sealed class SettingsUnitConversionTests
{
    /// <summary>
    /// Verifies that formatting and parsing in each supported unit preserves the supplied byte count.
    /// </summary>
    /// <param name="value">Canonical number of bytes to format and parse.</param>
    [Theory]
    [InlineData(1L)]
    [InlineData(524288L)]
    [InlineData(1048577L)]
    [InlineData(1310720L)]
    [InlineData(long.MaxValue)]
    public void AllUnits_RoundTripEveryByteExactly(long value)
    {
        foreach (var unit in Enum.GetValues<ByteDisplayUnit>())
        {
            var text = ExactByteUnits.Format(value, unit);
            Assert.True(ExactByteUnits.TryParse(text, unit, 1, long.MaxValue, out var actual, out var error), error);
            Assert.Equal(value, actual);
        }
    }

    /// <summary>
    /// Verifies that accepted decimal input produces the exact integer byte count.
    /// </summary>
    /// <param name="text">Decimal text to parse.</param>
    /// <param name="unit">Unit applied to the input.</param>
    /// <param name="expected">Expected byte count after conversion.</param>
    [Theory]
    [InlineData("0.5", ByteDisplayUnit.MiB, 524288L)]
    [InlineData("1.25", ByteDisplayUnit.MiB, 1310720L)]
    [InlineData("512", ByteDisplayUnit.KiB, 524288L)]
    [InlineData("1.00000095367431640625", ByteDisplayUnit.MiB, 1048577L)]
    [InlineData("0.000000000931322574615478515625", ByteDisplayUnit.GiB, 1L)]
    public void DecimalInput_ConvertsToExactIntegerBytes(string text, ByteDisplayUnit unit, long expected)
    {
        Assert.True(ExactByteUnits.TryParse(text, unit, 1, long.MaxValue, out var actual, out var error), error);
        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Verifies that nonnumeric input and values that do not represent whole bytes fail validation.
    /// </summary>
    /// <param name="text">Text presented to the byte parser.</param>
    /// <param name="unit">Unit applied to the input.</param>
    [Theory]
    [InlineData("0.1", ByteDisplayUnit.Bytes)]
    [InlineData("1.0000000000000000000000000000001", ByteDisplayUnit.Bytes)]
    [InlineData("0.1", ByteDisplayUnit.KiB)]
    [InlineData("0", ByteDisplayUnit.Bytes)]
    [InlineData("-1", ByteDisplayUnit.Bytes)]
    [InlineData("9223372036854775808", ByteDisplayUnit.Bytes)]
    [InlineData("1e3", ByteDisplayUnit.Bytes)]
    [InlineData("1,25", ByteDisplayUnit.MiB)]
    [InlineData("NaN", ByteDisplayUnit.MiB)]
    public void InvalidOrFractionalByteInput_IsRejected(string text, ByteDisplayUnit unit)
    {
        Assert.False(ExactByteUnits.TryParse(text, unit, 1, long.MaxValue, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    /// <summary>
    /// Verifies that the provided minimum and maximum byte counts are inclusive and enforced without rounding.
    /// </summary>
    [Fact]
    public void ServerCapabilities_AreUsedAsExactInclusiveBounds()
    {
        Assert.True(ExactByteUnits.TryParse("0.5", ByteDisplayUnit.MiB, 524288, 524288, out var bytes, out _));
        Assert.Equal(524288, bytes);
        Assert.False(ExactByteUnits.TryParse("524287", ByteDisplayUnit.Bytes, 524288, 524288, out _, out _));
        Assert.False(ExactByteUnits.TryParse("524289", ByteDisplayUnit.Bytes, 524288, 524288, out _, out _));
    }
}
