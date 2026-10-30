using System.Buffers;
using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>Removes unsafe data and enforces a strict serialized size limit on tool output.</summary>
public sealed class ToolResultSanitizer
{
    private static readonly string[] SensitivePropertyFragments =
    [
        "password",
        "secret",
        "token",
        "credential",
        "connectionstring",
        "connection_string",
        "apikey",
        "api_key"
    ];

    private readonly AgentOptions _options;

    /// <summary>Creates a sanitizer using the configured maximum tool-result size.</summary>
    public ToolResultSanitizer(AgentOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Sanitizes structured data and safely omits it if it cannot fit within the output limit.</summary>
    public ToolResult Sanitize(ToolResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (result.Data is not JsonElement data)
        {
            return result;
        }

        var sanitizedData = SanitizeData(data);
        if (Encoding.UTF8.GetByteCount(sanitizedData.GetRawText()) <= _options.MaxToolResultBytes)
        {
            return new ToolResult(
                result.Status,
                sanitizedData,
                result.ErrorCode,
                result.ContinuationToken,
                result.IsTruncated);
        }

        using var truncatedDocument = JsonDocument.Parse(
            """{"notice":"The tool result exceeded the output limit. Use a continuation token or a narrower query."}""");
        return new ToolResult(
            result.Status,
            truncatedDocument.RootElement.Clone(),
            result.ErrorCode,
            result.ContinuationToken,
            isTruncated: true);
    }

    private static JsonElement SanitizeData(JsonElement data)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteSanitized(data, writer);
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void WriteSanitized(JsonElement value, Utf8JsonWriter writer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    if (IsSensitiveProperty(property.Name))
                    {
                        continue;
                    }

                    writer.WritePropertyName(property.Name);
                    WriteSanitized(property.Value, writer);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteSanitized(item, writer);
                }

                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static bool IsSensitiveProperty(string propertyName) =>
        SensitivePropertyFragments.Any(fragment =>
            propertyName.Contains(fragment, StringComparison.OrdinalIgnoreCase));
}
