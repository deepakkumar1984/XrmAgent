using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Selects a bounded, authorized set of tools for one conversation turn.</summary>
public interface IToolRouter
{
    /// <summary>
    /// Ranks metadata only; execution-time authorization remains mandatory for every invocation.
    /// </summary>
    Task<ToolSelection> SelectAsync(
        string message,
        PluginExecutionContext context,
        IReadOnlyList<string> previousToolNames,
        CancellationToken cancellationToken);

    /// <summary>
    /// Selects tools with explicit, untrusted plugin preferences. Hints never grant authorization
    /// or override enabled categories and selection limits.
    /// </summary>
    Task<ToolSelection> SelectAsync(
        string message,
        PluginExecutionContext context,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string> pluginHints,
        CancellationToken cancellationToken);
}
