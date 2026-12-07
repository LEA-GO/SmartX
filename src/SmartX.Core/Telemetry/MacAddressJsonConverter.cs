using System.Text.Json;
using System.Text.Json.Serialization;

namespace SmartX.Core.Telemetry;

// Sends a MacAddress as a string. Without it the struct was written as an object that could
// not be read back, so every address reached the client as 00:00:00:00:00:00.
public sealed class MacAddressJsonConverter : JsonConverter<MacAddress>
{
    public override MacAddress Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return MacAddress.Empty;
        }

        if (reader.TokenType != JsonTokenType.String)
        {
            throw new JsonException($"Expected a MAC address string but found {reader.TokenType}.");
        }

        string? text = reader.GetString();

        if (string.IsNullOrWhiteSpace(text))
        {
            return MacAddress.Empty;
        }

        return MacAddress.TryParse(text, out MacAddress address)
            ? address
            : throw new JsonException($"'{text}' is not a valid MAC address.");
    }

    public override void Write(Utf8JsonWriter writer, MacAddress value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());

    public override void WriteAsPropertyName(
        Utf8JsonWriter writer, MacAddress value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.ToString());

    public override MacAddress ReadAsPropertyName(
        ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();

        return MacAddress.TryParse(text, out MacAddress address)
            ? address
            : throw new JsonException($"'{text}' is not a valid MAC address key.");
    }
}
