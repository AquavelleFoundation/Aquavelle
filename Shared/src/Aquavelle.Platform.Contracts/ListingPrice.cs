// SPDX-License-Identifier: MPL-2.0
using System.Globalization;

namespace Aquavelle.Platform.Contracts;

/// <summary>Admits the exact original value of an optional India listing price before decimal conversion.</summary>
public static class ListingPrice
{
    private const ulong MaximumCents = 9_999_999_999_999_900;
    private const NumberStyles WireStyles = NumberStyles.AllowLeadingSign |
        NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    /// <summary>Reads existing invariant numeric/string wire spellings, including exact exponents.</summary>
    public static bool TryParseWire(ReadOnlySpan<char> text, out decimal price)
    {
        price = default;
        var index = 0;
        var negative = false;
        if (index < text.Length && text[index] is '+' or '-') negative = text[index++] == '-';
        var digits = new ExactDigits();
        while (index < text.Length && char.IsAsciiDigit(text[index])) digits.Add(text[index++] - '0');
        var decimalPosition = digits.Count;
        if (index < text.Length && text[index] == '.')
        {
            index++;
            while (index < text.Length && char.IsAsciiDigit(text[index])) digits.Add(text[index++] - '0');
        }
        if (digits.Count == 0) return false;
        long exponent = 0;
        if (index < text.Length && text[index] is 'e' or 'E')
        {
            index++;
            var negativeExponent = false;
            if (index < text.Length && text[index] is '+' or '-') negativeExponent = text[index++] == '-';
            var start = index;
            // Beyond the entire spelling plus the 16 output digits, an exponent cannot
            // rescue a nonzero value into the accepted range. Saturation never rounds it.
            var limit = (long)text.Length + 32;
            while (index < text.Length && char.IsAsciiDigit(text[index]))
                exponent = Math.Min(limit, exponent * 10 + text[index++] - '0');
            if (index == start) return false;
            if (negativeExponent) exponent = -exponent;
        }
        if (index != text.Length || !digits.TryCents(decimalPosition, exponent, negative, out var cents)) return false;
        // Only after the original coefficient/scale is proved exact do we use the existing
        // decimal grammar and preserve its insignificant scale for compatible string output.
        if (!decimal.TryParse(text, WireStyles, CultureInfo.InvariantCulture, out price) || price != cents / 100m)
        { price = default; return false; }
        return true;
    }

    /// <summary>Preserves NumberStyles.Number and the original selected regional format.</summary>
    /// <remarks>Blank/null means no price in the editor; its caller retains that existing optional-input rule.</remarks>
    public static bool TryParseLocalized(string? text, CultureInfo culture, out decimal price)
    {
        ArgumentNullException.ThrowIfNull(culture);
        price = default;
        if (text is null) return false;
        var source = text.AsSpan();
        var format = culture.NumberFormat;
        var index = 0;
        SkipWhite(source, ref index);
        var leadingSign = ReadSign(source, ref index, format, out var negative);
        SkipWhite(source, ref index);
        var digits = new ExactDigits();
        var decimalSeen = false;
        long decimalPosition = 0;
        while (index < source.Length)
        {
            if (char.IsAsciiDigit(source[index])) { digits.Add(source[index++] - '0'); continue; }
            if (!decimalSeen && Match(source, index, format.NumberDecimalSeparator))
            {
                decimalPosition = digits.Count;
                decimalSeen = true;
                index += format.NumberDecimalSeparator.Length;
                continue;
            }
            if (!decimalSeen && digits.Count != 0 && Match(source, index, format.NumberGroupSeparator))
            { index += format.NumberGroupSeparator.Length; continue; }
            break;
        }
        if (!decimalSeen) decimalPosition = digits.Count;
        SkipWhite(source, ref index);
        if (!leadingSign) _ = ReadSign(source, ref index, format, out negative);
        if (digits.Count == 0 || !digits.TryCents(decimalPosition, 0, negative, out var cents)) return false;
        // This final authoritative grammar check retains the platform's sign/group/space
        // rules (including rejected suffixes); the scanner above never normalizes raw input.
        if (!decimal.TryParse(text, NumberStyles.Number, culture, out price) || price != cents / 100m)
        { price = default; return false; }
        return true;
    }

    private static bool ReadSign(ReadOnlySpan<char> text, ref int index, NumberFormatInfo format, out bool negative)
    {
        negative = false;
        if (Match(text, index, format.PositiveSign)) { index += format.PositiveSign.Length; return true; }
        if (Match(text, index, format.NegativeSign))
        { index += format.NegativeSign.Length; negative = true; return true; }
        // Some regional negative signs admit an ASCII hyphen. The final NumberStyles
        // parse decides actual compatibility rather than widening that grammar here.
        if (index < text.Length && text[index] == '-') { index++; negative = true; return true; }
        return false;
    }
    private static bool Match(ReadOnlySpan<char> text, int index, string token)
    {
        if (token.Length == 0 || token.Length > text.Length - index) return false;
        for (var offset = 0; offset < token.Length; offset++)
            if (text[index + offset] != token[offset] &&
                !(text[index + offset] == ' ' && token[offset] is '\u00a0' or '\u202f')) return false;
        return true;
    }
    private static void SkipWhite(ReadOnlySpan<char> text, ref int index)
    {
        while (index < text.Length && (text[index] == ' ' || text[index] is >= '\t' and <= '\r')) index++;
    }

    private struct ExactDigits
    {
        private bool _nonzero;
        private long _first, _last;
        private ulong _prefix, _coefficient;
        private int _kept;
        public long Count { get; private set; }
        public void Add(int digit)
        {
            var position = Count++;
            if (!_nonzero && digit == 0) return;
            if (!_nonzero) { _nonzero = true; _first = position; }
            if (_kept < 16) { _prefix = _prefix * 10 + (uint)digit; _kept++; }
            if (digit != 0)
            {
                _last = position;
                if (_last - _first < 16) _coefficient = _prefix;
            }
        }
        public readonly bool TryCents(long decimalPosition, long exponent, bool negative, out ulong cents)
        {
            cents = 0;
            if (!_nonzero) return true; // Even very long zero spellings do not consume coefficient capacity.
            var significant = _last - _first + 1;
            var power = decimalPosition + exponent - _last + 1;
            if (negative || significant > 16 || power < 0 || power > 16 - significant) return false;
            cents = _coefficient;
            for (long index = 0; index < power; index++) cents *= 10; // At most 15 bounded multiplications.
            return cents <= MaximumCents;
        }
    }
}
