using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DavidHome.MediaLibrary.Reporting.Integrations;

/// <summary>Preserves source identities represented as strings or integers without lossy numeric conversion.</summary>
internal sealed class ProviderIdentifierConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString()!,
            JsonTokenType.Number when reader.TryGetInt64(out var value) => value.ToString(CultureInfo.InvariantCulture),
            _ => throw new JsonException("A provider identity must be a string or integer.")
        };

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value);
}
