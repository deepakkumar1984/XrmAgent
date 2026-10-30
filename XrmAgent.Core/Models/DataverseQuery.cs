namespace XrmAgent.Core.Models;

/// <summary>Describes a bounded Dataverse read without exposing provider SDK request types.</summary>
public sealed class DataverseQuery
{
    /// <summary>Creates a query for a known entity with an explicit field and page-size boundary.</summary>
    public DataverseQuery(
        string entityLogicalName,
        IEnumerable<string> columns,
        int pageSize,
        string? filter = null,
        string? continuationToken = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityLogicalName);
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);

        EntityLogicalName = entityLogicalName;
        Columns = Array.AsReadOnly(columns.ToArray());
        PageSize = pageSize;
        Filter = filter;
        ContinuationToken = continuationToken;
    }

    /// <summary>Gets the entity logical name selected by an approved plugin.</summary>
    public string EntityLogicalName { get; }

    /// <summary>Gets the approved fields to return.</summary>
    public IReadOnlyList<string> Columns { get; }

    /// <summary>Gets the host-validated maximum number of rows to return.</summary>
    public int PageSize { get; }

    /// <summary>Gets an optional plugin-validated filter expression.</summary>
    public string? Filter { get; }

    /// <summary>Gets an opaque token used to continue a previously bounded query.</summary>
    public string? ContinuationToken { get; }
}
