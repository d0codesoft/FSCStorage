using System.Globalization;
using System.Numerics;

namespace scp.filestorage.webui.Models;

public enum ByteDisplayUnit { Bytes, KiB, MiB, GiB }

public static class ExactByteUnits
{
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

    public static string Label(ByteDisplayUnit unit) => unit == ByteDisplayUnit.Bytes ? "B" : unit.ToString();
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
    public long Bytes { get; private set; }
    public string Text { get; private set; } = string.Empty;
    public ByteDisplayUnit Unit { get; private set; } = ByteDisplayUnit.MiB;
    public string? Error { get; private set; }
    private long _minimum;
    private long _maximum;

    public void Load(long bytes, long minimum, long maximum)
    {
        Bytes = bytes;
        _minimum = minimum;
        _maximum = maximum;
        Text = ExactByteUnits.Format(bytes, Unit);
        Validate();
    }

    public bool SetText(string text)
    {
        Text = text;
        return Validate();
    }

    public bool SetUnit(ByteDisplayUnit unit)
    {
        if (!Validate()) return false;
        Unit = unit;
        Text = ExactByteUnits.Format(Bytes, unit);
        return true;
    }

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
