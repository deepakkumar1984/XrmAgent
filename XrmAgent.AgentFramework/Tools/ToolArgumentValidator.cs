using System.Buffers;
using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>Validates tool arguments and creates deterministic, duplicate-free JSON.</summary>
public sealed class ToolArgumentValidator
{
    private readonly AgentOptions _options;

    public ToolArgumentValidator(AgentOptions options) =>
        _options = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>Validates against the same dialect enforced when the descriptor is constructed.</summary>
    public JsonElement ValidateAndCanonicalize(ToolDescriptor descriptor, JsonElement arguments)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ValidateSize(arguments);
        ToolSchema.ValidateArguments(descriptor.ArgumentSchema, arguments);
        return WriteCanonical(arguments);
    }

    /// <summary>
    /// Sorts object properties ordinally. Numeric lexemes and Unicode code points are preserved;
    /// semantically equivalent numbers or Unicode strings are not collapsed to the same hash.
    /// </summary>
    public JsonElement Canonicalize(JsonElement arguments)
    {
        ValidateSize(arguments);
        ToolSchema.RejectDuplicateNames(arguments);
        return WriteCanonical(arguments);
    }

    private void ValidateSize(JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.Undefined ||
            Encoding.UTF8.GetByteCount(arguments.GetRawText()) > _options.MaxToolArgumentBytes)
            throw new ToolValidationException("Tool arguments are missing or exceed the configured size limit.");
    }

    private JsonElement WriteCanonical(JsonElement arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) WriteValue(arguments, writer);
        if (buffer.WrittenCount > _options.MaxToolArgumentBytes)
            throw new ToolValidationException("Canonicalized tool arguments exceed the configured size limit.");
        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void WriteValue(JsonElement value, Utf8JsonWriter writer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteValue(property.Value, writer);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteValue(item, writer);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
