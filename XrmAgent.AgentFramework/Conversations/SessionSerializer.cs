using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;

namespace XrmAgent.AgentFramework.Conversations;

/// <summary>Serializes provider session state with a bounded schema-versioned payload.</summary>
public sealed class SessionSerializer
{
    /// <summary>The persisted payload version supported by this serializer.</summary>
    public const int CurrentSchemaVersion = 1;

    private readonly AgentOptions _options;
    private readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Creates a serializer using the configured session-size boundary.</summary>
    public SessionSerializer(AgentOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>Serializes session state after confirming it fits the storage boundary.</summary>
    public string Serialize<TSession>(TSession session)
    {
        var payload = JsonSerializer.Serialize(session, _jsonOptions);
        ValidateSize(payload);
        return payload;
    }

    /// <summary>Restores a compatible session payload or rejects an unsupported schema version.</summary>
    public TSession Deserialize<TSession>(string payload, int schemaVersion)
    {
        if (schemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidOperationException(
                $"Conversation session schema version {schemaVersion} is not supported.");
        }

        ValidateSize(payload);
        return JsonSerializer.Deserialize<TSession>(payload, _jsonOptions)
            ?? throw new InvalidOperationException("Conversation session payload is invalid.");
    }

    /// <summary>Enforces the configured byte boundary before storage or deserialization.</summary>
    public void ValidateSize(string payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (Encoding.UTF8.GetByteCount(payload) > _options.MaxSerializedSessionBytes)
        {
            throw new InvalidOperationException("Conversation session payload exceeds the configured size limit.");
        }
    }
}
