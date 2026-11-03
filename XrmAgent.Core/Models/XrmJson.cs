using System.Text.Json;
using System.Text.Json.Serialization;

namespace XrmAgent.Core.Models;

/// <summary>Defines the public JSON representation used for tool-result size checks and HTTP output.</summary>
public static class XrmJson
{
    /// <summary>Gets immutable serialization options for measuring a public tool-result envelope.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    /// <summary>Applies the public naming and enum rules to an HTTP serializer.</summary>
    public static void Configure(JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.Converters.Add(new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false));
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        Configure(options);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
