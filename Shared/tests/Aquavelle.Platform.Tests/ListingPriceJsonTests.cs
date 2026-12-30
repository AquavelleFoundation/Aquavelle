// SPDX-License-Identifier: MPL-2.0
using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Aquavelle.Platform.Contracts;
using Xunit;

namespace Aquavelle.Platform.Tests;

public sealed class ListingPriceJsonTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("1.23")]
    [InlineData("1.2300")]
    [InlineData("99999999999998.99")]
    [InlineData("99999999999999.00")]
    public void Generated_request_and_response_write_exact_price_text(string text)
    {
        var price=decimal.Parse(text,CultureInfo.InvariantCulture);
        var request=JsonSerializer.Serialize(Input(price),PlatformJsonContext.Default.ListingInput);
        var response=JsonSerializer.Serialize(new ListingDto{Price=price},PlatformJsonContext.Default.ListingDto);
        foreach(var json in new[]{request,response})
        {
            using var document=JsonDocument.Parse(json);
            var value=document.RootElement.GetProperty("price");
            Assert.Equal(JsonValueKind.String,value.ValueKind);
            Assert.Equal(price.ToString(CultureInfo.InvariantCulture),value.GetString());
        }
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1.23")]
    [InlineData("1.2300")]
    [InlineData("99999999999998.99")]
    [InlineData("99999999999999.00")]
    public void Generated_native_readers_accept_exact_text_and_legacy_numeric_prices(string text)
    {
        var expected=decimal.Parse(text,CultureInfo.InvariantCulture);
        foreach(var literal in new[]{text,JsonSerializer.Serialize(text)})
        {
            var json="{\"title\":\"Fixture\",\"description\":\"Fixture\",\"category\":\"supplies\",\"countryCode\":\"IN\",\"region\":\"Fixture\",\"price\":"+literal+",\"currency\":\"INR\",\"language\":\"en\",\"tags\":[]}";
            Assert.Equal(expected,JsonSerializer.Deserialize(json,PlatformJsonContext.Default.ListingDto)!.Price);
            Assert.Equal(expected,JsonSerializer.Deserialize(json,PlatformJsonContext.Default.ListingInput)!.Price);
        }
    }

    [Fact]
    public void Optional_price_keeps_existing_null_and_omitted_behavior()
    {
        var request=JsonSerializer.Serialize(Input(null),PlatformJsonContext.Default.ListingInput);
        var response=JsonSerializer.Serialize(new ListingDto(),PlatformJsonContext.Default.ListingDto);
        foreach(var json in new[]{request,response})
        {
            using var document=JsonDocument.Parse(json);
            Assert.False(document.RootElement.TryGetProperty("price",out _));
        }
        Assert.Null(JsonSerializer.Deserialize("{\"price\":null}",PlatformJsonContext.Default.ListingDto)!.Price);
        Assert.Null(JsonSerializer.Deserialize(request,PlatformJsonContext.Default.ListingInput)!.Price);
    }

    [Fact]
    public void Price_policy_does_not_convert_revision_or_other_numbers_to_text()
    {
        using var request=JsonDocument.Parse(JsonSerializer.Serialize(Input(1.23m) with{ExpectedRevision=42},PlatformJsonContext.Default.ListingInput));
        using var response=JsonDocument.Parse(JsonSerializer.Serialize(new ListingDto{Price=1.23m,Revision=43},PlatformJsonContext.Default.ListingDto));
        Assert.Equal(JsonValueKind.Number,request.RootElement.GetProperty("expectedRevision").ValueKind);
        Assert.Equal(42,request.RootElement.GetProperty("expectedRevision").GetInt64());
        Assert.Equal(JsonValueKind.Number,response.RootElement.GetProperty("revision").ValueKind);
        Assert.Equal(43,response.RootElement.GetProperty("revision").GetInt64());
    }

    [Theory]
    [InlineData("1.230000000000000000000000000001")]
    [InlineData("0.000000000000000000000000000001")]
    [InlineData("-0.000000000000000000000000000001")]
    [InlineData("99999999999999.000000000000000000000001")]
    [InlineData("99999999999999.01")]
    [InlineData("0.001")]
    [InlineData("123e-3")]
    [InlineData("1e-10000000000000000000000000000000000000")]
    [InlineData("1e10000000000000000000000000000000000000")]
    public void Original_numeric_and_quoted_fraction_or_range_loss_is_rejected_before_decimal_acceptance(string text)
    {
        Assert.False(ListingPrice.TryParseWire(text, out var rejected));
        Assert.Equal(0m, rejected);
        foreach (var literal in new[] { text, JsonSerializer.Serialize(text) })
            AssertInvalidPriceReaders(literal);
    }

    [Theory]
    [InlineData("123e-2", "1.23")]
    [InlineData("12300e-4", "1.23")]
    [InlineData("0.0001e2", "0.01")]
    [InlineData("123e+2", "12300")]
    [InlineData("9999999999999900e-2", "99999999999999")]
    [InlineData("-0.0000e-999999999", "0")]
    public void Exact_legacy_exponents_remain_accepted_by_generated_and_reflection_readers(string text, string expected)
    {
        var price = decimal.Parse(expected, CultureInfo.InvariantCulture);
        foreach (var literal in new[] { text, JsonSerializer.Serialize(text) }) AssertPriceReaders(literal, price);
    }

    [Theory]
    [InlineData("+001.2300", "1.2300")]
    [InlineData(".50", "0.50")]
    [InlineData("5.", "5")]
    [InlineData("+0000", "0")]
    public void Existing_quoted_numeric_grammar_is_preserved(string text, string expected) =>
        AssertPriceReaders(JsonSerializer.Serialize(text), decimal.Parse(expected, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("\"\\u0031.2300\"", "1.2300")]
    [InlineData("\"1.23e\\u002b2\"", "123")]
    public void Escaped_price_strings_are_validated_after_decoding(string literal, string expected) =>
        AssertPriceReaders(literal, decimal.Parse(expected, CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("\"0.00000000000000000000000000000\\u0031\"")]
    [InlineData("\"\"")]
    [InlineData("\" 1.23\"")]
    [InlineData("\"1.23 \"")]
    [InlineData("\"1,234.50\"")]
    [InlineData("\"1.23+\"")]
    [InlineData("\"NaN\"")]
    [InlineData("true")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void Invalid_wire_grammar_or_types_do_not_acquire_native_number_styles(string literal) => AssertInvalidPriceReaders(literal);

    [Fact]
    public void Long_insignificant_zeros_and_zero_exponents_do_not_invent_a_wire_length_limit()
    {
        var precise = "+0001.2300" + new string('0', 4096);
        AssertPriceReaders(JsonSerializer.Serialize(precise), 1.23m);
        var zero = "0e" + new string('9', 4096);
        AssertPriceReaders(zero, 0m);
        AssertPriceReaders(JsonSerializer.Serialize(zero), 0m);
        var tiny = "0." + new string('0', 4096) + "1";
        AssertInvalidPriceReaders(tiny);
        AssertInvalidPriceReaders(JsonSerializer.Serialize(tiny));
    }

    [Theory]
    [InlineData("en-US", "  +1,234.5000 ", "1234.5000")]
    [InlineData("en-IN", "1,23,456.78", "123456.78")]
    [InlineData("de-DE", "1.234,5000", "1234.5000")]
    [InlineData("fr-FR", "1\u202f234,50", "1234.50")]
    [InlineData("fr-FR", "1 234,50", "1234.50")]
    [InlineData("en-US", "1,,234.50", "1234.50")]
    [InlineData("en-US", "1.2300+", "1.2300")]
    [InlineData("en-US", "-0.0000", "0")]
    [InlineData("en-US", "1\0", "1")]
    public void Localized_prices_keep_existing_number_style_value_and_scale(string name, string text, string expected)
    {
        var culture = CultureInfo.GetCultureInfo(name);
        Assert.True(decimal.TryParse(text, NumberStyles.Number, culture, out var original));
        Assert.True(ListingPrice.TryParseLocalized(text, culture, out var price));
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), price);
        Assert.Equal(decimal.GetBits(original), decimal.GetBits(price));
    }

    [Fact]
    public void Localized_multi_character_tokens_and_sign_spacing_use_original_number_grammar()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.PositiveSign = "plus";
        culture.NumberFormat.NegativeSign = "minus";
        culture.NumberFormat.NumberDecimalSeparator = "::";
        culture.NumberFormat.NumberGroupSeparator = "_";
        culture.NumberFormat.NumberNegativePattern = 2;
        foreach (var text in new[] { "plus 1_234::5000", "1_234::5000plus" })
        {
            Assert.True(decimal.TryParse(text, NumberStyles.Number, culture, out var original));
            Assert.True(ListingPrice.TryParseLocalized(text, culture, out var exact));
            Assert.Equal(1234.5000m, exact);
            Assert.Equal(decimal.GetBits(original), decimal.GetBits(exact));
        }
        Assert.True(ListingPrice.TryParseLocalized("minus 0::0000", culture, out var zero));
        Assert.Equal(0m, zero);
        // A sign can overlap digit characters; the existing parser consumes its leading sign first.
        culture.NumberFormat.PositiveSign = "1";
        culture.NumberFormat.NumberDecimalSeparator = ".";
        Assert.True(ListingPrice.TryParseLocalized("1.23", culture, out var signed));
        Assert.Equal(0.23m, signed);
    }

    [Theory]
    [InlineData("en-US", "1.230000000000000000000000000001")]
    [InlineData("de-DE", "1,230000000000000000000000000001")]
    [InlineData("en-US", "0.000000000000000000000000000001")]
    [InlineData("en-US", "99999999999999.000000000000000000000001")]
    [InlineData("en-US", "1e2")]
    [InlineData("en-US", "-1.23")]
    [InlineData("en-US", "1.23-")]
    public void Localized_input_refuses_fraction_loss_or_widened_grammar(string name, string text)
    {
        Assert.False(ListingPrice.TryParseLocalized(text, CultureInfo.GetCultureInfo(name), out var price));
        Assert.Equal(0m, price);
    }

    [Fact]
    public void Split_numeric_tokens_use_the_same_exact_price_admission()
    {
        foreach (var text in new[] { "123450e-2", "1.230000000000000000000000000001" })
        {
            var json = PriceJson(text);
            var bytes = Encoding.UTF8.GetBytes(json);
            var split = json.IndexOf(text, StringComparison.Ordinal) + text.Length / 2;
            var first = new PriceSegment(bytes[..split]);
            var last = first.Append(new PriceSegment(bytes[split..]));
            var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
            var probe = new Utf8JsonReader(sequence);
            while (probe.Read() && probe.TokenType != JsonTokenType.Number) { }
            Assert.True(probe.HasValueSequence);
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            if (text == "123450e-2")
            {
                var generated = new Utf8JsonReader(sequence);
                Assert.Equal(1234.50m, JsonSerializer.Deserialize(ref generated, PlatformJsonContext.Default.ListingInput)!.Price);
                var reflected = new Utf8JsonReader(sequence);
                Assert.Equal(1234.50m, JsonSerializer.Deserialize<ListingInput>(ref reflected, options)!.Price);
                var response = new Utf8JsonReader(sequence);
                Assert.Equal(1234.50m, JsonSerializer.Deserialize(ref response, PlatformJsonContext.Default.ListingDto)!.Price);
            }
            else
            {
                var reader = new Utf8JsonReader(sequence);
                try
                {
                    _ = JsonSerializer.Deserialize(ref reader, PlatformJsonContext.Default.ListingInput);
                    Assert.Fail("The split overprecision token must be refused.");
                }
                catch (JsonException) { }
                reader = new Utf8JsonReader(sequence);
                try
                {
                    _ = JsonSerializer.Deserialize<ListingInput>(ref reader, options);
                    Assert.Fail("The reflected split overprecision token must be refused.");
                }
                catch (JsonException) { }
            }
        }
    }

    [Fact]
    public void Reflection_null_omission_and_typed_writer_behavior_remain_compatible()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        Assert.Null(JsonSerializer.Deserialize<ListingInput>(PriceJson("null"), options)!.Price);
        Assert.Null(JsonSerializer.Deserialize<ListingDto>("{}", options)!.Price);
        using var omitted = JsonDocument.Parse(JsonSerializer.Serialize(Input(null), options));
        Assert.False(omitted.RootElement.TryGetProperty("price", out _));
        foreach (var price in new[] { 1.2300m, 1.234m, -1m })
        {
            // This writer retains existing typed behavior; Server validation still owns
            // programmatically supplied invalid decimals. Lexical read admission is separate.
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(Input(price), options));
            Assert.Equal(price.ToString(CultureInfo.InvariantCulture), document.RootElement.GetProperty("price").GetString());
        }
    }

    private static void AssertPriceReaders(string literal, decimal expected)
    {
        var json = PriceJson(literal);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Equal(expected, JsonSerializer.Deserialize(json, PlatformJsonContext.Default.ListingInput)!.Price);
        Assert.Equal(expected, JsonSerializer.Deserialize(json, PlatformJsonContext.Default.ListingDto)!.Price);
        Assert.Equal(expected, JsonSerializer.Deserialize<ListingInput>(json, options)!.Price);
        Assert.Equal(expected, JsonSerializer.Deserialize<ListingDto>(json, options)!.Price);
    }
    private static void AssertInvalidPriceReaders(string literal)
    {
        var json = PriceJson(literal);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, PlatformJsonContext.Default.ListingInput));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, PlatformJsonContext.Default.ListingDto));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ListingInput>(json, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ListingDto>(json, options));
    }
    private static string PriceJson(string literal) =>
        "{\"title\":\"Synthetic listing\",\"description\":\"Synthetic description\",\"category\":\"supplies\",\"countryCode\":\"IN\",\"region\":\"Synthetic region\",\"price\":"
        + literal + ",\"currency\":\"INR\",\"language\":\"en\",\"tags\":[]}";
    private sealed class PriceSegment : ReadOnlySequenceSegment<byte>
    {
        public PriceSegment(byte[] bytes) => Memory = bytes;
        public PriceSegment Append(PriceSegment next)
        { next.RunningIndex = RunningIndex + Memory.Length; Next = next; return next; }
    }

    private static ListingInput Input(decimal? price)=>new("Fixture listing","Fixture description","supplies","IN","Fixture region",price,"INR","en",[]);
}
