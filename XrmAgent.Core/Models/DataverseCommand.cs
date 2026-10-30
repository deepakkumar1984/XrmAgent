using System.Text.Json;

namespace XrmAgent.Core.Models;

/// <summary>Describes one explicitly supported Dataverse operation without exposing SDK request types.</summary>
public sealed class DataverseCommand
{
    /// <summary>Creates a command and snapshots its plugin-defined arguments.</summary>
    public DataverseCommand(string operationName, JsonElement arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operationName);

        OperationName = operationName;
        Arguments = arguments.Clone();
    }

    /// <summary>Gets the operation name that the gateway must match against its allow-list.</summary>
    public string OperationName { get; }

    /// <summary>Gets the validated command arguments; it is not an arbitrary SDK request.</summary>
    public JsonElement Arguments { get; }
}
