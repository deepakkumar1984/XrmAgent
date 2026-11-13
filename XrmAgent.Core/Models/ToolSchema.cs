using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using XrmAgent.Core.Exceptions;

namespace XrmAgent.Core.Models;

/// <summary>Validates the deliberately limited JSON Schema dialect accepted for tool arguments.</summary>
/// <remarks>Unknown keywords are rejected. Objects are closed and arrays require an item schema.
/// Numbers have bounded precision/exponents and are compared exactly rather than as doubles.</remarks>
public static class ToolSchema
{
    private const int MaxDepth = 32;
    private const int MaxSchemaBytes = 262_144;
    private const int MaxNumberDigits = 512;
    private const int MaxExponent = 1_000;

    /// <summary>Validates a complete tool schema when its descriptor is created at startup.</summary>
    public static void ValidateDefinition(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || Encoding.UTF8.GetByteCount(schema.GetRawText()) > MaxSchemaBytes)
            throw new ToolValidationException("Tool schema must be a bounded JSON object.");
        RejectDuplicateNames(schema);
        ValidateSchemaNode(schema, 0, root: true);
    }

    /// <summary>Validates arguments using the same supported dialect as descriptor creation.</summary>
    public static void ValidateArguments(JsonElement schema, JsonElement arguments)
    {
        RejectDuplicateNames(arguments);
        ValidateValue(schema, arguments, "$", 0);
    }

    /// <summary>Converts an exactly integral JSON number, including decimal/exponent spellings, to Int64.</summary>
    public static long ReadInt64(JsonElement value)
    {
        var number = ParseNumber(value);
        if (!IsInteger(number)) throw new ToolValidationException("Expected an integer.");
        if (number.Significand.IsZero) return 0;
        if (number.Exponent > 19) throw new ToolValidationException("Integer is outside the supported range.");
        var integer = number.Significand * BigInteger.Pow(10, number.Exponent);
        if (integer < long.MinValue || integer > long.MaxValue) throw new ToolValidationException("Integer is outside the supported range.");
        return (long)integer;
    }

    /// <summary>Rejects duplicate names, including nested names and names using different JSON escapes.</summary>
    public static void RejectDuplicateNames(JsonElement value) => RejectDuplicateNames(value, 0);

    private static void RejectDuplicateNames(JsonElement value, int depth)
    {
        if (depth > MaxDepth) throw new ToolValidationException("JSON exceeds the supported nesting depth.");
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new ToolValidationException("Duplicate JSON property name.");
                RejectDuplicateNames(property.Value, depth + 1);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray()) RejectDuplicateNames(item, depth + 1);
        }
        else if (value.ValueKind == JsonValueKind.Undefined)
        {
            throw new ToolValidationException("JSON value is undefined.");
        }
    }

    private static void ValidateSchemaNode(JsonElement schema, int depth, bool root = false)
    {
        if (depth > MaxDepth || schema.ValueKind != JsonValueKind.Object)
            throw new ToolValidationException("Tool schema has an unsupported shape or depth.");

        var (type, nullable) = ReadType(schema);
        if (root && (type != "object" || nullable))
            throw new ToolValidationException("Tool arguments must use a non-null object schema.");

        foreach (var property in schema.EnumerateObject())
        {
            var allowed = property.Name switch
            {
                "type" or "title" or "description" or "enum" => true,
                "properties" or "required" or "additionalProperties" => type == "object",
                "items" or "minItems" or "maxItems" => type == "array",
                "minLength" or "maxLength" => type == "string",
                "minimum" or "maximum" => type is "integer" or "number",
                _ => false
            };
            if (!allowed) throw new ToolValidationException($"Unsupported tool schema keyword '{property.Name}'.");
            if ((property.Name is "title" or "description") && property.Value.ValueKind != JsonValueKind.String)
                throw new ToolValidationException("Schema annotations must be strings.");
        }

        if (type == "object")
        {
            if (!schema.TryGetProperty("additionalProperties", out var additional) || additional.ValueKind != JsonValueKind.False)
                throw new ToolValidationException("Object schemas must explicitly disallow additional properties.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (schema.TryGetProperty("properties", out var properties))
            {
                if (properties.ValueKind != JsonValueKind.Object) throw new ToolValidationException("Schema properties must be an object.");
                foreach (var property in properties.EnumerateObject())
                {
                    names.Add(property.Name);
                    ValidateSchemaNode(property.Value, depth + 1);
                }
            }

            if (schema.TryGetProperty("required", out var required))
            {
                if (required.ValueKind != JsonValueKind.Array) throw new ToolValidationException("Schema required must be an array.");
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in required.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String || !seen.Add(entry.GetString()!) || !names.Contains(entry.GetString()!))
                        throw new ToolValidationException("Required properties must be unique and declared.");
                }
            }
        }
        else if (type == "array")
        {
            if (!schema.TryGetProperty("items", out var items)) throw new ToolValidationException("Array schemas must declare items.");
            ValidateSchemaNode(items, depth + 1);
            ValidateCountBounds(schema, "minItems", "maxItems");
        }
        else if (type == "string")
        {
            ValidateCountBounds(schema, "minLength", "maxLength");
        }
        else if (type is "integer" or "number")
        {
            var min = ReadNumberBound(schema, "minimum");
            var max = ReadNumberBound(schema, "maximum");
            if (min is not null && max is not null && Compare(min.Value, max.Value) > 0)
                throw new ToolValidationException("Schema minimum exceeds maximum.");
        }

        if (schema.TryGetProperty("enum", out var enumValues))
        {
            if (enumValues.ValueKind != JsonValueKind.Array || enumValues.GetArrayLength() is 0 or > 256 || type is "object" or "array")
                throw new ToolValidationException("Only bounded non-empty primitive enums are supported.");
            var seen = new List<JsonElement>();
            foreach (var item in enumValues.EnumerateArray())
            {
                if (!MatchesType(type, nullable, item)) throw new ToolValidationException("Schema enum contains a value of the wrong type.");
                if (seen.Any(existing => EquivalentPrimitive(existing, item))) throw new ToolValidationException("Schema enum values must be unique.");
                seen.Add(item);
            }
        }
    }

    private static (string Type, bool Nullable) ReadType(JsonElement schema)
    {
        if (!schema.TryGetProperty("type", out var type)) throw new ToolValidationException("Every schema node must declare a type.");
        string? name;
        var nullable = false;
        if (type.ValueKind == JsonValueKind.String)
        {
            name = type.GetString();
        }
        else if (type.ValueKind == JsonValueKind.Array && type.GetArrayLength() == 2)
        {
            var values = type.EnumerateArray().ToArray();
            if (values.Any(value => value.ValueKind != JsonValueKind.String)) throw new ToolValidationException("Invalid nullable type union.");
            var names = values.Select(value => value.GetString()).ToArray();
            if (names.Count(value => value == "null") != 1) throw new ToolValidationException("Only nullable type unions are supported.");
            name = names.Single(value => value != "null");
            nullable = true;
        }
        else throw new ToolValidationException("Unsupported schema type declaration.");

        if (name is not ("object" or "array" or "string" or "boolean" or "integer" or "number" or "null"))
            throw new ToolValidationException("Unsupported schema type.");
        return (name, nullable);
    }

    private static void ValidateValue(JsonElement schema, JsonElement value, string path, int depth)
    {
        if (depth > MaxDepth) throw new ToolValidationException("Arguments exceed the supported nesting depth.");
        var (type, nullable) = ReadType(schema);
        if (!MatchesType(type, nullable, value)) throw new ToolValidationException($"{path} has an invalid value type.");
        if (schema.TryGetProperty("enum", out var values) &&
            !values.EnumerateArray().Any(candidate => EquivalentPrimitive(candidate, value)))
            throw new ToolValidationException($"{path} must match a declared enum value.");
        if (value.ValueKind == JsonValueKind.Null) return;

        if (type == "object")
        {
            var properties = schema.TryGetProperty("properties", out var declared) ? declared : default;
            if (schema.TryGetProperty("required", out var required))
                foreach (var entry in required.EnumerateArray())
                    if (!value.TryGetProperty(entry.GetString()!, out _)) throw new ToolValidationException($"{path} is missing a required property.");
            foreach (var property in value.EnumerateObject())
            {
                if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(property.Name, out var child))
                    throw new ToolValidationException($"{path} contains an unknown property.");
                ValidateValue(child, property.Value, $"{path}.{property.Name}", depth + 1);
            }
        }
        else if (type == "array")
        {
            CheckCount(schema, value.GetArrayLength(), "minItems", "maxItems", path);
            var items = schema.GetProperty("items");
            foreach (var item in value.EnumerateArray()) ValidateValue(items, item, path + "[]", depth + 1);
        }
        else if (type == "string")
        {
            CheckCount(schema, value.GetString()!.EnumerateRunes().Count(), "minLength", "maxLength", path);
        }
        else if (type is "integer" or "number")
        {
            var number = ParseNumber(value);
            var min = ReadNumberBound(schema, "minimum");
            var max = ReadNumberBound(schema, "maximum");
            if ((min is not null && Compare(number, min.Value) < 0) || (max is not null && Compare(number, max.Value) > 0))
                throw new ToolValidationException($"{path} is outside its numeric bounds.");
        }
    }

    private static bool MatchesType(string type, bool nullable, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return nullable || type == "null";
        return type switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "number" => value.ValueKind == JsonValueKind.Number && IsValidNumber(value),
            "integer" => value.ValueKind == JsonValueKind.Number && IsInteger(ParseNumber(value)),
            _ => false
        };
    }

    private static bool IsValidNumber(JsonElement value) { _ = ParseNumber(value); return true; }
    private static bool IsInteger(ExactNumber value) => value.Significand.IsZero || value.Exponent >= 0;
    private static bool EquivalentPrimitive(JsonElement left, JsonElement right) =>
        left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number
            ? Compare(ParseNumber(left), ParseNumber(right)) == 0
            : JsonElement.DeepEquals(left, right);

    private static void ValidateCountBounds(JsonElement schema, string minName, string maxName)
    {
        var min = ReadCount(schema, minName);
        var max = ReadCount(schema, maxName);
        if (min is not null && max is not null && min > max) throw new ToolValidationException("Schema minimum exceeds maximum.");
    }

    private static int? ReadCount(JsonElement schema, string name)
    {
        if (!schema.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var count) || count < 0)
            throw new ToolValidationException("Schema length limits must be non-negative integers.");
        return count;
    }

    private static void CheckCount(JsonElement schema, int count, string minName, string maxName, string path)
    {
        var min = ReadCount(schema, minName);
        var max = ReadCount(schema, maxName);
        if ((min is not null && count < min) || (max is not null && count > max))
            throw new ToolValidationException($"{path} is outside its length bounds.");
    }

    private static ExactNumber? ReadNumberBound(JsonElement schema, string name) =>
        schema.TryGetProperty(name, out var value) ? ParseNumber(value) : null;

    private static ExactNumber ParseNumber(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Number) throw new ToolValidationException("Numeric bounds must be numbers.");
        var raw = value.GetRawText();
        var exponentIndex = raw.IndexOfAny(['e', 'E']);
        var mantissa = exponentIndex < 0 ? raw : raw[..exponentIndex];
        var explicitExponent = 0;
        if (exponentIndex >= 0 && (!int.TryParse(raw.AsSpan(exponentIndex + 1), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out explicitExponent) || Math.Abs((long)explicitExponent) > MaxExponent))
            throw new ToolValidationException("Number exponent exceeds the supported range.");
        var dot = mantissa.IndexOf('.');
        var fractionalDigits = dot < 0 ? 0 : mantissa.Length - dot - 1;
        var digits = mantissa.Replace(".", "", StringComparison.Ordinal);
        if (digits.TrimStart('-').Length > MaxNumberDigits || !BigInteger.TryParse(digits, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var significand))
            throw new ToolValidationException("Number precision exceeds the supported range.");
        var exponent = explicitExponent - fractionalDigits;
        while (!significand.IsZero && significand % 10 == 0) { significand /= 10; exponent++; }
        return new ExactNumber(significand, exponent);
    }

    private static int Compare(ExactNumber left, ExactNumber right)
    {
        var exponent = Math.Min(left.Exponent, right.Exponent);
        return (left.Significand * BigInteger.Pow(10, left.Exponent - exponent))
            .CompareTo(right.Significand * BigInteger.Pow(10, right.Exponent - exponent));
    }

    private readonly record struct ExactNumber(BigInteger Significand, int Exponent);
}
