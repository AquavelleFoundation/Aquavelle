// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aquavelle.Platform.Contracts;

/// <summary>Preserves listing-only decimal/string compatibility while refusing lexical rounding on read.</summary>
public sealed class ListingPriceJsonConverter : JsonConverter<decimal?>
{
    public override bool HandleNull => true;
    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        string? text;
        if (reader.TokenType == JsonTokenType.String) text = reader.GetString();
        else if (reader.TokenType == JsonTokenType.Number)
            text = reader.HasValueSequence
                ? Encoding.UTF8.GetString(reader.ValueSequence.ToArray())
                : Encoding.UTF8.GetString(reader.ValueSpan);
        else throw InvalidPrice();
        if (text is null || !ListingPrice.TryParseWire(text.AsSpan(), out var price)) throw InvalidPrice();
        return price;
    }
    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue();
        else writer.WriteStringValue(value.Value.ToString(CultureInfo.InvariantCulture));
    }
    private static JsonException InvalidPrice() => new("Use an exact listing price within the supported INR range and cent precision.");
}
