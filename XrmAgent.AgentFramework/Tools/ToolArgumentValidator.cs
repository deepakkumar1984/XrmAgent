using System.Buffers;
using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>Validates typed tool arguments and produces a deterministic canonical JSON representation.</summary>
public sealed class ToolArgumentValidator
{
    private const int MaximumSchemaDepth = 32;
    private readonly AgentOptions _options;

    /// <summary>Creates a validator from host-enforced argument-size limits.</summary>
    public ToolArgumentValidator(AgentOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>
    /// Validates arguments against the supported generated JSON Schema subset and returns canonical
    /// JSON for approval hashes and idempotency keys.
    /// </summary>
    public JsonElement ValidateAndCanonicalize(ToolDescriptor descriptor, JsonElement arguments)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (Encoding.UTF8.GetByteCount(arguments.GetRawText()) > _options.MaxToolArgumentBytes)
        {
            throw new ToolValidationException("Tool arguments exceed the configured size limit.");
        }

        ValidateValue(descriptor.ArgumentSchema, arguments, "$", depth: 0);
        return Canonicalize(arguments);
    }

    /// <summary>Creates a stable JSON representation with object properties sorted ordinally.</summary>
    public JsonElement Canonicalize(JsonElement arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCanonical(arguments, writer);
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void ValidateValue(JsonElement schema, JsonElement value, string path, int depth)
    {
        if (depth > MaximumSchemaDepth)
        {
            throw new ToolValidationException("Tool argument schema exceeds the supported nesting depth.");
        }

        if (schema.TryGetProperty("type", out var typeElement) &&
            typeElement.ValueKind == JsonValueKind.String)
        {
            ValidateType(typeElement.GetString(), value, path);
        }

        if (schema.TryGetProperty("enum", out var enumElement) &&
            !enumElement.EnumerateArray().Any(candidate => JsonElement.DeepEquals(candidate, value)))
        {
            throw new ToolValidationException($"{path} must match one of the declared values.");
        }

        if (value.ValueKind == JsonValueKind.Object)
        {
            ValidateObject(schema, value, path, depth);
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            ValidateArray(schema, value, path, depth);
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            ValidateStringBounds(schema, value, path);
        }
        else if (value.ValueKind == JsonValueKind.Number)
        {
            ValidateNumberBounds(schema, value, path);
        }
    }

    private static void ValidateObject(JsonElement schema, JsonElement value, string path, int depth)
    {
        var properties = schema.TryGetProperty("properties", out var propertiesElement) &&
            propertiesElement.ValueKind == JsonValueKind.Object
            ? propertiesElement
            : default;
        var requiredNames = schema.TryGetProperty("required", out var requiredElement) &&
            requiredElement.ValueKind == JsonValueKind.Array
            ? requiredElement.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!)
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var allowAdditionalProperties = !schema.TryGetProperty("additionalProperties", out var additionalProperties) ||
            additionalProperties.ValueKind != JsonValueKind.False;

        foreach (var requiredName in requiredNames)
        {
            if (!value.TryGetProperty(requiredName, out _))
            {
                throw new ToolValidationException($"{path}.{requiredName} is required.");
            }
        }

        foreach (var property in value.EnumerateObject())
        {
            if (properties.ValueKind == JsonValueKind.Object &&
                properties.TryGetProperty(property.Name, out var propertySchema))
            {
                ValidateValue(propertySchema, property.Value, $"{path}.{property.Name}", depth + 1);
            }
            else if (!allowAdditionalProperties)
            {
                throw new ToolValidationException($"{path}.{property.Name} is not allowed.");
            }
        }
    }

    private static void ValidateArray(JsonElement schema, JsonElement value, string path, int depth)
    {
        ValidateCollectionBounds(schema, value.GetArrayLength(), path);
        if (!schema.TryGetProperty("items", out var itemSchema))
        {
            return;
        }

        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            ValidateValue(itemSchema, item, $"{path}[{index++}]", depth + 1);
        }
    }

    private static void ValidateStringBounds(JsonElement schema, JsonElement value, string path)
    {
        ValidateCollectionBounds(schema, value.GetString()!.Length, path, "Length");
    }

    private static void ValidateNumberBounds(JsonElement schema, JsonElement value, string path)
    {
        var number = value.GetDouble();
        if (schema.TryGetProperty("minimum", out var minimum) && number < minimum.GetDouble())
        {
            throw new ToolValidationException($"{path} is smaller than the allowed minimum.");
        }

        if (schema.TryGetProperty("maximum", out var maximum) && number > maximum.GetDouble())
        {
            throw new ToolValidationException($"{path} is greater than the allowed maximum.");
        }
    }

    private static void ValidateCollectionBounds(
        JsonElement schema,
        int actual,
        string path,
        string schemaPrefix = "Items")
    {
        var minimumName = schemaPrefix == "Length" ? "minLength" : "minItems";
        var maximumName = schemaPrefix == "Length" ? "maxLength" : "maxItems";
        if (schema.TryGetProperty(minimumName, out var minimum) && actual < minimum.GetInt32())
        {
            throw new ToolValidationException($"{path} is shorter than the allowed minimum.");
        }

        if (schema.TryGetProperty(maximumName, out var maximum) && actual > maximum.GetInt32())
        {
            throw new ToolValidationException($"{path} is longer than the allowed maximum.");
        }
    }

    private static void ValidateType(string? type, JsonElement value, string path)
    {
        var isValid = type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "number" => value.ValueKind == JsonValueKind.Number,
            "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
            "null" => value.ValueKind == JsonValueKind.Null,
            _ => throw new ToolValidationException($"The schema declares unsupported type '{type}'.")
        };

        if (!isValid)
        {
            throw new ToolValidationException($"{path} has an invalid value type.");
        }
    }

    private static void WriteCanonical(JsonElement value, Utf8JsonWriter writer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(property.Value, writer);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteCanonical(item, writer);
                }

                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
