using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.Infrastructure.Persistence;

public sealed partial class SqliteConversationStore
{
    public Task<ConversationPage> ListAsync(PluginExecutionContext context, int pageSize, string? continuationToken = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ValidatePageSize(pageSize);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        var cursor = ReadCursor(connection, transaction, continuationToken, "list", context, "", pageSize);
        using var command = Command(connection, transaction, """
            SELECT id,environment,title,created_ticks,last_activity_ticks,message_count FROM conversations
            WHERE tenant=$tenant AND owner=$owner AND environment=$environment
              AND ($hasCursor=0 OR last_activity_ticks<$position OR (last_activity_ticks=$position AND id>$positionId))
            ORDER BY last_activity_ticks DESC,id ASC LIMIT $limit;
            """, ("$tenant", context.TenantId), ("$owner", context.CallerId), ("$environment", context.EnvironmentId),
            ("$hasCursor", cursor is null ? 0 : 1), ("$position", cursor?.Position ?? 0),
            ("$positionId", cursor?.PositionId ?? ""), ("$limit", pageSize + 1));
        var rows = new List<(ConversationSummary Summary, long Position, string Id)>();
        using (var reader = command.ExecuteReader())
            while (reader.Read())
            {
                var id = reader.GetString(0);
                var lastActivity = reader.GetInt64(4);
                rows.Add((new ConversationSummary(id, reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                    new DateTimeOffset(reader.GetInt64(3), TimeSpan.Zero), new DateTimeOffset(lastActivity, TimeSpan.Zero), reader.GetInt32(5)), lastActivity, id));
            }
        string? next = null;
        if (rows.Count > pageSize)
        {
            rows.RemoveAt(rows.Count - 1);
            var last = rows[^1];
            next = CreateCursor(connection, transaction, "list", context, "", pageSize, last.Position, last.Id);
        }
        transaction.Commit();
        return Task.FromResult(new ConversationPage(rows.Select(row => row.Summary), next));
    }

    public Task<ConversationHistoryPage?> LoadHistoryAsync(string conversationId, PluginExecutionContext context, int pageSize,
        string? continuationToken = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(context);
        ValidatePageSize(pageSize);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        if (LoadRecord(connection, transaction, conversationId, context) is null)
            return Task.FromResult<ConversationHistoryPage?>(null);
        var cursor = ReadCursor(connection, transaction, continuationToken, "history", context, conversationId, pageSize);
        using var command = Command(connection, transaction,
            "SELECT message_json,sequence FROM messages WHERE conversation_id=$id AND ($hasCursor=0 OR sequence>$position) ORDER BY sequence LIMIT $limit;",
            ("$id", conversationId), ("$hasCursor", cursor is null ? 0 : 1), ("$position", cursor?.Position ?? 0), ("$limit", pageSize + 1));
        var rows = new List<(ConversationMessage Message, long Position)>();
        using (var reader = command.ExecuteReader())
            while (reader.Read()) rows.Add((Deserialize<ConversationMessage>(reader.GetString(0)), reader.GetInt64(1)));
        string? next = null;
        if (rows.Count > pageSize)
        {
            rows.RemoveAt(rows.Count - 1);
            next = CreateCursor(connection, transaction, "history", context, conversationId, pageSize, rows[^1].Position, "");
        }
        transaction.Commit();
        return Task.FromResult<ConversationHistoryPage?>(new ConversationHistoryPage(rows.Select(row => row.Message), next));
    }

    public Task<bool> DeleteAsync(string conversationId, PluginExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(context);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        if (LoadRecord(connection, transaction, conversationId, context) is null) return Task.FromResult(false);
        var changed = Execute(connection, transaction, $"""
            DELETE FROM conversations WHERE id=$id AND tenant=$tenant AND owner=$owner AND environment=$environment
              AND (lease_token IS NULL OR lease_expires<={DbNow});
            """, Boundary(conversationId, context));
        if (changed != 1) throw new ConversationConflictException();
        Execute(connection, transaction, "DELETE FROM page_cursors WHERE kind='history' AND conversation_id=$id;", ("$id", conversationId));
        transaction.Commit();
        return Task.FromResult(true);
    }

    private static void ValidatePageSize(int pageSize)
    {
        if (pageSize <= 0 || pageSize > MaxPageSize) throw new ArgumentOutOfRangeException(nameof(pageSize));
    }

    private sealed record Cursor(long Position, string PositionId);
    private static Cursor? ReadCursor(SqliteConnection connection, SqliteTransaction transaction, string? token,
        string kind, PluginExecutionContext context, string conversationId, int pageSize)
    {
        if (token is null) return null;
        if (token.Length != 64 || !token.All(Uri.IsHexDigit)) throw new ToolValidationException("Invalid continuation token.");
        using var command = Command(connection, transaction, $"""
            SELECT position,position_id FROM page_cursors WHERE token=$token AND kind=$kind AND tenant=$tenant
              AND owner=$owner AND environment=$environment AND conversation_id=$conversation AND page_size=$size AND expires>{DbNow};
            """, ("$token", token), ("$kind", kind), ("$tenant", context.TenantId), ("$owner", context.CallerId),
            ("$environment", context.EnvironmentId), ("$conversation", conversationId), ("$size", pageSize));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new Cursor(reader.GetInt64(0), reader.GetString(1)) : throw new ToolValidationException("Invalid continuation token.");
    }

    private static string CreateCursor(SqliteConnection connection, SqliteTransaction transaction, string kind,
        PluginExecutionContext context, string conversationId, int pageSize, long position, string positionId)
    {
        Execute(connection, transaction, $"DELETE FROM page_cursors WHERE expires<={DbNow};");
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Execute(connection, transaction, $"""
            INSERT INTO page_cursors(token,kind,tenant,owner,environment,conversation_id,page_size,position,position_id,expires)
            VALUES($token,$kind,$tenant,$owner,$environment,$conversation,$size,$position,$positionId,{DbNow}+900000);
            """, ("$token", token), ("$kind", kind), ("$tenant", context.TenantId), ("$owner", context.CallerId),
            ("$environment", context.EnvironmentId), ("$conversation", conversationId), ("$size", pageSize),
            ("$position", position), ("$positionId", positionId));
        return token;
    }
}
