using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace fsc_adm_cli.Services;

// The HTTP contract uses an integer enum; preserve the admin client's public string property.
internal sealed class SaveFileStatusStringConverter : JsonConverter<string>
{
    public SaveFileStatusStringConverter() { }

    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String) return reader.GetString()!;
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var value))
            throw new JsonException("The upload status must be a string or integer enum value.");
        return value switch
        {
            0 => "Success", 1 => "ValidationError", 2 => "AccessDenied", 3 => "StorageFailed",
            4 => "DatabaseFailed", 5 => "DuplicateFile", 6 => "AlreadyExists",
            _ => value.ToString(CultureInfo.InvariantCulture)
        };
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
