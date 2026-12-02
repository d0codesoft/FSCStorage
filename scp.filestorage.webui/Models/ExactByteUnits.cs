// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Globalization;
using System.Numerics;

namespace scp.filestorage.webui.Models;

/// <summary>Selects the binary unit used to display or enter an exact byte count.</summary>
public enum ByteDisplayUnit { /** <summary>Counts individual bytes without a scale factor.</summary> */ Bytes, /** <summary>Represents groups of 1,024 bytes.</summary> */ KiB, /** <summary>Represents groups of 1,048,576 bytes.</summary> */ MiB, /** <summary>Represents groups of 1,073,741,824 bytes.</summary> */ GiB }

/// <summary>Converts between an integer byte count and human-entered binary-unit text without rounding.</summary>
public static class ExactByteUnits
{
    /// <summary>Formats an exact byte count in the selected binary unit.</summary>
    /// <param name="bytes">Whole-byte value to express in the selected unit.</param>
    /// <param name="unit">Binary display scale used to convert the byte count.</param>
    /// <returns>Invariant numeric text representing the exact byte count in the selected unit.</returns>
    public static string Format(long bytes, ByteDisplayUnit unit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        var divisor = Factor(unit);
        var whole = Math.DivRem(bytes, divisor, out var remainder);
        var result = whole.ToString(CultureInfo.InvariantCulture);
        if (remainder == 0) return result;
        var fraction = new System.Text.StringBuilder();
        while (remainder != 0)
        {
            // The largest divisor is 2^30, so multiplying a remainder by ten is safe.
            remainder *= 10;
            fraction.Append((char)('0' + remainder / divisor));
            remainder %= divisor;
        }
        return result + "." + fraction;
    }

    /// <summary>Parses invariant numeric input and rejects values that cannot represent a whole byte within the range.</summary>
    /// <param name="text">User-entered invariant numeric text or configured duration, as applicable.</param>
    /// <param name="unit">Binary display scale used to convert the byte count.</param>
    /// <param name="minimum">Inclusive permitted lower bound for the byte count.</param>
    /// <param name="maximum">Inclusive permitted upper bound for the byte count.</param>
    /// <param name="bytes">Parsed whole-byte count when validation succeeds.</param>
    /// <param name="error">Validation explanation when the supplied text is rejected.</param>
    /// <returns>True when the input is an exact byte count inside the permitted bounds.</returns>
    public static bool TryParse(string? text, ByteDisplayUnit unit, long minimum, long maximum, out long bytes, out string? error)
    {
        bytes = 0;
        error = "Enter a decimal number using a dot, without grouping or an exponent.";
        text = text?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > 96) return false;
        var point = text.IndexOf('.');
        if (point != text.LastIndexOf('.') || point == 0 || point == text.Length - 1) return false;
        if (text.Any(character => !char.IsAsciiDigit(character) && character != '.')) return false;
        var digits = point < 0 ? text : text.Remove(point, 1);
        var scale = point < 0 ? BigInteger.One : BigInteger.Pow(10, text.Length - point - 1);
        // Exact base-ten arithmetic is required here: Int64/GiB can require more than the
        // 28 significant digits of System.Decimal. No floating-point rounding is permitted.
        var numerator = BigInteger.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture) * Factor(unit);
        var integer = BigInteger.DivRem(numerator, scale, out var remainder);
        if (remainder != 0)
        {
            error = "The value must represent a whole number of bytes.";
            return false;
        }
        if (integer < minimum || integer > maximum)
        {
            error = $"Enter between {minimum.ToString(CultureInfo.InvariantCulture)} and {maximum.ToString(CultureInfo.InvariantCulture)} bytes.";
            return false;
        }
        bytes = (long)integer;
        error = null;
        return true;
    }

    /// <summary>Returns the short label for the selected byte unit.</summary>
    /// <param name="unit">Binary display scale used to convert the byte count.</param>
    /// <returns>Short display label identifying the measurement unit.</returns>
    public static string Label(ByteDisplayUnit unit) => unit == ByteDisplayUnit.Bytes ? "B" : unit.ToString();
    /// <summary>Returns the byte multiplier for the selected binary unit.</summary>
    /// <param name="unit">Binary display scale used to convert the byte count.</param>
    /// <returns>Number of bytes represented by one unit.</returns>
    private static long Factor(ByteDisplayUnit unit) => unit switch
    {
        ByteDisplayUnit.Bytes => 1,
        ByteDisplayUnit.KiB => 1024,
        ByteDisplayUnit.MiB => 1048576,
        ByteDisplayUnit.GiB => 1073741824,
        _ => throw new ArgumentOutOfRangeException(nameof(unit))
    };
}

/// <summary>Display changes preserve the canonical integer; invalid text remains visible until corrected.</summary>
public sealed class ExactByteEditor
{
    /// <summary>Gets or sets the parsed whole-byte value retained by the editor.</summary>
    public long Bytes { get; private set; }
    /// <summary>Gets or sets the user's editable representation in the selected display unit.</summary>
    public string Text { get; private set; } = string.Empty;
    /// <summary>Gets or sets the binary scale used to display and interpret the editor text.</summary>
    public ByteDisplayUnit Unit { get; private set; } = ByteDisplayUnit.MiB;
    /// <summary>Gets or sets the validation message for the current input, when invalid.</summary>
    public string? Error { get; private set; }
    /// <summary>Inclusive lower limit for the editor's byte count.</summary>
    private long _minimum;
    /// <summary>Inclusive upper limit for the editor's byte count.</summary>
    private long _maximum;

    /// <summary>Loads a byte count and bounds before formatting the current editor value.</summary>
    /// <param name="bytes">Whole-byte value to load into the editor.</param>
    /// <param name="minimum">Inclusive permitted lower bound for the byte count.</param>
    /// <param name="maximum">Inclusive permitted upper bound for the byte count.</param>
    public void Load(long bytes, long minimum, long maximum)
    {
        Bytes = bytes;
        _minimum = minimum;
        _maximum = maximum;
        Text = ExactByteUnits.Format(bytes, Unit);
        Validate();
    }

    /// <summary>Evaluates edited text in the currently selected unit.</summary>
    /// <param name="text">User-entered invariant numeric text or configured duration, as applicable.</param>
    /// <returns>True when the edited text yields an accepted byte count.</returns>
    public bool SetText(string text)
    {
        Text = text;
        return Validate();
    }

    /// <summary>Changes the display unit without rounding the stored byte count.</summary>
    /// <param name="unit">Binary display scale used to convert the byte count.</param>
    /// <returns>True when the editor can change units while preserving the byte count.</returns>
    public bool SetUnit(ByteDisplayUnit unit)
    {
        if (!Validate()) return false;
        Unit = unit;
        Text = ExactByteUnits.Format(Bytes, unit);
        return true;
    }

    /// <summary>Checks the current input against the supplied bounds and records any error.</summary>
    /// <param name="minimum">Inclusive permitted lower bound for the byte count.</param>
    /// <param name="maximum">Inclusive permitted upper bound for the byte count.</param>
    /// <returns>True when the current text passes the new bounds.</returns>
    public bool Validate(long? minimum = null, long? maximum = null)
    {
        _minimum = minimum ?? _minimum;
        _maximum = maximum ?? _maximum;
        var valid = ExactByteUnits.TryParse(Text, Unit, _minimum, _maximum, out var bytes, out var error);
        Error = error;
        if (valid) Bytes = bytes;
        return valid;
    }
}
