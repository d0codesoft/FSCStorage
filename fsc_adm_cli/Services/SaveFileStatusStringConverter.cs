// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace fsc_adm_cli.Services;

// The HTTP contract uses an integer enum; preserve the admin client's public string property.
/// <summary>Reads legacy textual and numeric upload status values through the administrative DTO's string surface.</summary>
internal sealed class SaveFileStatusStringConverter : JsonConverter<string>
{
    /// <summary>Initializes a new instance of the SaveFileStatusStringConverter class.</summary>
    public SaveFileStatusStringConverter() { }

    /// <summary>Converts a status token to its textual representation for administrative callers.</summary>
    /// <param name="reader">JSON reader positioned at the status value.</param>
    /// <param name="typeToConvert">Target CLR type requested by the JSON serializer.</param>
    /// <param name="options">Options used by the calling JSON serializer.</param>
    /// <returns>String value representing the incoming status.</returns>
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

    /// <summary>Writes the textual upload status to JSON.</summary>
    /// <param name="writer">JSON writer receiving the status value.</param>
    /// <param name="value">Status text to write to the JSON stream.</param>
    /// <param name="options">Options used by the calling JSON serializer.</param>
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
