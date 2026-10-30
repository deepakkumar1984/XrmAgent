using System.Collections.ObjectModel;

namespace XrmAgent.Core.Models;

/// <summary>Captures the bounded tool set selected for one conversation turn.</summary>
public sealed class ToolSelection
{
    /// <summary>Creates a selection and copies the supplied diagnostics into immutable collections.</summary>
    public ToolSelection(
        IEnumerable<string> selectedToolNames,
        IReadOnlyDictionary<string, string>? reasons = null,
        bool usedFallback = false)
    {
        ArgumentNullException.ThrowIfNull(selectedToolNames);

        SelectedToolNames = Array.AsReadOnly(selectedToolNames.ToArray());
        Reasons = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(reasons ?? new Dictionary<string, string>(), StringComparer.Ordinal));
        UsedFallback = usedFallback;
    }

    /// <summary>Gets the globally unique tool names exposed to the model for this turn.</summary>
    public IReadOnlyList<string> SelectedToolNames { get; }

    /// <summary>Gets internal diagnostics explaining why each selected tool was included.</summary>
    public IReadOnlyDictionary<string, string> Reasons { get; }

    /// <summary>Gets whether the router used its configured low-confidence fallback.</summary>
    public bool UsedFallback { get; }
}
