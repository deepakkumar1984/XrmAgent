using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Supplies the trusted identity and environment resolved by the host.</summary>
public interface IExecutionContextAccessor
{
    /// <summary>
    /// Gets the server-created context for the current request.
    /// It must never be populated from model-provided tool arguments.
    /// </summary>
    PluginExecutionContext GetRequiredContext();
}
