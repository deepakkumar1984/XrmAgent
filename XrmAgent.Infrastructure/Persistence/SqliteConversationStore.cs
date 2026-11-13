using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.Infrastructure.Persistence;

/// <summary>Local-disk development store. All workers must use the same local machine and database file.</summary>
/// <remarks>SQLite on a network filesystem is not a distributed lock and this store does not encrypt
/// transcript contents. It must not be presented as a production multi-host persistence solution.</remarks>
public sealed partial class SqliteConversationStore : IConversationStore
{
    private const string DbNow = "CAST((julianday('now') - 2440587.5) * 86400000 AS INTEGER)";
    private const int MaxPageSize = 1000;
    private const int MaxJournalEntries = 1024;
    private const int MaxUserMessageBytes = 1_048_576;
    private const int MaxSessionBytes = 4 * 1024 * 1024;
    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private const int MaxTurnMessages = 4096;
    private const long ApplicationId = 0x58524D41;
    private readonly string _connectionString;
    private readonly long _leaseMilliseconds;

    public SqliteConversationStore(string absoluteDatabasePath, TimeSpan? leaseDuration = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(absoluteDatabasePath);
        if (!Path.IsPathFullyQualified(absoluteDatabasePath) || absoluteDatabasePath.StartsWith(@"\\", StringComparison.Ordinal))
            throw new ArgumentException("Use an absolute local database file path.", nameof(absoluteDatabasePath));
        var duration = leaseDuration ?? TimeSpan.FromSeconds(30);
        if (duration < TimeSpan.FromMilliseconds(300) || duration > TimeSpan.FromMinutes(30))
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        _leaseMilliseconds = checked((long)duration.TotalMilliseconds);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(absoluteDatabasePath), Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private, ForeignKeys = true, Pooling = false, DefaultTimeout = 2
        }.ToString();
        Initialize();
    }

    private SqliteConnection Open(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var connection = new SqliteConnection(_connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private void Initialize()
    {
        using var connection = Open(CancellationToken.None);
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = Scalar<long>(connection, transaction, "PRAGMA user_version;");
        var applicationId = Scalar<long>(connection, transaction, "PRAGMA application_id;");
        if (version == 0 && applicationId == 0)
        {
            var existingObjects = Scalar<long>(connection, transaction,
                "SELECT COUNT(*) FROM sqlite_master WHERE type IN ('table','view','trigger') AND name NOT LIKE 'sqlite_%';");
            if (existingObjects != 0) throw new InvalidOperationException("The SQLite file is not an empty conversation database.");
        }
        else if (version != 1 || applicationId != ApplicationId)
            throw new InvalidOperationException("Unsupported or unrelated SQLite conversation database.");
        else
        {
            var tables = Scalar<long>(connection, transaction, """
                SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN
                  ('conversations','messages','turn_journals','tool_evidence','approval_evidence','turn_receipts','page_cursors');
                """);
            if (tables != 7) throw new InvalidOperationException("SQLite conversation database schema is incomplete.");
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS conversations (
                id TEXT PRIMARY KEY, tenant TEXT NOT NULL, owner TEXT NOT NULL, environment TEXT NOT NULL,
                record_json TEXT NOT NULL, version INTEGER NOT NULL, last_activity_ticks INTEGER NOT NULL,
                created_ticks INTEGER NOT NULL, title TEXT, message_count INTEGER NOT NULL,
                fence INTEGER NOT NULL DEFAULT 0, lease_token TEXT, lease_expires INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS conversation_owner_idx ON conversations(tenant, owner, environment, last_activity_ticks DESC, id);
            CREATE TABLE IF NOT EXISTS messages (
                conversation_id TEXT NOT NULL, sequence INTEGER NOT NULL, turn_id TEXT NOT NULL, message_json TEXT NOT NULL,
                PRIMARY KEY(conversation_id, sequence),
                FOREIGN KEY(conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS turn_journals (
                conversation_id TEXT PRIMARY KEY, turn_id TEXT NOT NULL, user_message TEXT NOT NULL,
                fence INTEGER NOT NULL, expected_version INTEGER NOT NULL,
                FOREIGN KEY(conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS tool_evidence (
                ordinal INTEGER PRIMARY KEY AUTOINCREMENT, conversation_id TEXT NOT NULL, turn_id TEXT NOT NULL,
                invocation_id TEXT NOT NULL, provider_call_id TEXT NOT NULL, evidence_json TEXT NOT NULL,
                UNIQUE(conversation_id, turn_id, invocation_id),
                UNIQUE(conversation_id, turn_id, provider_call_id),
                FOREIGN KEY(conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS approval_evidence (
                conversation_id TEXT NOT NULL, turn_id TEXT NOT NULL, approval_id TEXT NOT NULL,
                PRIMARY KEY(conversation_id, turn_id, approval_id),
                FOREIGN KEY(conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS turn_receipts (
                conversation_id TEXT NOT NULL, turn_id TEXT NOT NULL, status INTEGER NOT NULL,
                PRIMARY KEY(conversation_id,turn_id),
                FOREIGN KEY(conversation_id) REFERENCES conversations(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS page_cursors (
                token TEXT PRIMARY KEY, kind TEXT NOT NULL, tenant TEXT NOT NULL, owner TEXT NOT NULL,
                environment TEXT NOT NULL, conversation_id TEXT NOT NULL, page_size INTEGER NOT NULL,
                position INTEGER NOT NULL, position_id TEXT NOT NULL, expires INTEGER NOT NULL
            );
            PRAGMA user_version=1;
            PRAGMA application_id=1481788737;
            """;
        command.ExecuteNonQuery();
        transaction.Commit();
        using var wal = connection.CreateCommand();
        wal.CommandText = "PRAGMA journal_mode=WAL;";
        if (!string.Equals(Convert.ToString(wal.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture), "wal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("SQLite WAL mode is required for the local store.");
    }

    public Task<ConversationRecord?> LoadAsync(string conversationId, PluginExecutionContext context, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(context);
        using var connection = Open(cancellationToken);
        return Task.FromResult(LoadRecord(connection, null, conversationId, context));
    }

    public Task<ConversationRecord> SaveAsync(ConversationRecord record, long expectedVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (expectedVersion != -1 || record.MessageCount != 0 || record.PersistedTokenCount != 0 || record.ConcurrencyVersion != 0 ||
            record.NextMessageSequence is not (0 or null) || record.LastTurnId is not null || record.RollingSummary is not null ||
            record.RollingSummaryTokenCount != 0 || record.SummaryFromSequence is not null || record.SummaryThroughSequence is not null ||
            record.Title?.Length > 200)
            throw new InvalidOperationException("SaveAsync only creates an empty conversation.");
        ValidateSession(record.SerializedSession);
        using var connection = Open(cancellationToken);
        try
        {
            Execute(connection, null, """
                INSERT INTO conversations(id, tenant, owner, environment, record_json, version, last_activity_ticks,created_ticks,title,message_count)
                VALUES($id, $tenant, $owner, $environment, $json, 0, $ticks,$created,$title,0);
                """, ("$id", record.ConversationId), ("$tenant", record.TenantId), ("$owner", record.OwnerId),
                ("$environment", record.EnvironmentId), ("$json", Serialize(record)), ("$ticks", record.LastActivityAt.UtcTicks),
                ("$created", record.CreatedAt.UtcTicks), ("$title", (object?)record.Title!));
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19) { throw new ConversationConflictException(); }
        return Task.FromResult(record);
    }

    public Task<IConversationTurnLease?> TryAcquireTurnLeaseAsync(string conversationId, PluginExecutionContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentNullException.ThrowIfNull(context);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var changed = Execute(connection, transaction, $"""
            UPDATE conversations SET fence=fence+1, lease_token=$token, lease_expires={DbNow}+$duration
            WHERE id=$id AND tenant=$tenant AND owner=$owner AND environment=$environment
              AND (lease_token IS NULL OR lease_expires <= {DbNow}) AND fence < 9223372036854775807;
            """, Boundary(conversationId, context).Concat([("$token", token), ("$duration", _leaseMilliseconds)]).ToArray());
        if (changed == 0) { transaction.Commit(); return Task.FromResult<IConversationTurnLease?>(null); }
        var fence = Scalar<long>(connection, transaction, "SELECT fence FROM conversations WHERE id=$id;", ("$id", conversationId));
        transaction.Commit();
        return Task.FromResult<IConversationTurnLease?>(new Lease(this, conversationId, context, fence, token));
    }

    public Task BeginTurnAsync(string conversationId, string turnId, string userMessage, long expectedVersion,
        PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(turnId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userMessage);
        if (turnId.Length > 128 || Encoding.UTF8.GetByteCount(userMessage) > MaxUserMessageBytes) throw new ArgumentOutOfRangeException(nameof(userMessage));
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        var current = RequireLease(connection, transaction, conversationId, context, lease);
        if (current.ConcurrencyVersion != expectedVersion) throw new ConversationConflictException();
        var existing = LoadJournal(connection, transaction, conversationId);
        if (existing is not null)
        {
            if (existing.TurnId != turnId || existing.Fence != lease.FencingToken || existing.Version != expectedVersion || existing.UserMessage != userMessage)
                throw new ConversationConflictException();
        }
        else
        {
            if (Scalar<long>(connection, transaction, "SELECT COUNT(*) FROM turn_receipts WHERE conversation_id=$id AND turn_id=$turn;", ("$id", conversationId), ("$turn", turnId)) != 0)
                throw new ConversationConflictException();
            Execute(connection, transaction, "INSERT INTO turn_journals(conversation_id, turn_id, user_message, fence, expected_version) VALUES($id,$turn,$message,$fence,$version);",
                ("$id", conversationId), ("$turn", turnId), ("$message", userMessage), ("$fence", lease.FencingToken), ("$version", expectedVersion));
        }
        RequireLease(connection, transaction, conversationId, context, lease);
        transaction.Commit();
        return Task.CompletedTask;
    }

    public Task RecordToolEvidenceAsync(string conversationId, string turnId, ToolExecutionEvidence evidence,
        PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        RequireActiveJournal(connection, transaction, conversationId, turnId, context, lease);
        var invocation = evidence.InvocationId.ToString("D");
        var old = Scalar<string?>(connection, transaction,
            "SELECT evidence_json FROM tool_evidence WHERE conversation_id=$id AND turn_id=$turn AND invocation_id=$invocation;",
            ("$id", conversationId), ("$turn", turnId), ("$invocation", invocation));
        var json = Serialize(evidence);
        if (old is not null && old != json) throw new ConversationConflictException();
        if (old is null)
        {
            var count = Scalar<long>(connection, transaction, "SELECT COUNT(*) FROM tool_evidence WHERE conversation_id=$id AND turn_id=$turn;", ("$id", conversationId), ("$turn", turnId));
            if (count >= MaxJournalEntries) throw new InvalidOperationException("Turn evidence limit exceeded.");
            if (Scalar<long>(connection, transaction, "SELECT COUNT(*) FROM tool_evidence WHERE conversation_id=$id AND turn_id=$turn AND provider_call_id=$call;",
                ("$id", conversationId), ("$turn", turnId), ("$call", evidence.ProviderCallId)) != 0) throw new ConversationConflictException();
            Execute(connection, transaction, "INSERT INTO tool_evidence(conversation_id,turn_id,invocation_id,provider_call_id,evidence_json) VALUES($id,$turn,$invocation,$call,$json);",
                ("$id", conversationId), ("$turn", turnId), ("$invocation", invocation), ("$call", evidence.ProviderCallId), ("$json", json));
        }
        if (evidence.ApprovalId is Guid approvalId) InsertApproval(connection, transaction, conversationId, turnId, approvalId);
        RequireLease(connection, transaction, conversationId, context, lease);
        transaction.Commit();
        return Task.CompletedTask;
    }

    public Task RecordApprovalEvidenceAsync(string conversationId, string turnId, Guid approvalId,
        PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default)
    {
        if (approvalId == Guid.Empty) throw new ArgumentException("An approval ID is required.", nameof(approvalId));
        using var connection = Open(cancellationToken);
        using var transaction = connection.BeginTransaction(deferred: false);
        RequireActiveJournal(connection, transaction, conversationId, turnId, context, lease);
        InsertApproval(connection, transaction, conversationId, turnId, approvalId);
        RequireLease(connection, transaction, conversationId, context, lease);
        transaction.Commit();
        return Task.CompletedTask;
    }

    private static void InsertApproval(SqliteConnection connection, SqliteTransaction transaction, string id, string turn, Guid approval)
    {
        if (Scalar<long>(connection, transaction, "SELECT COUNT(*) FROM approval_evidence WHERE conversation_id=$id AND turn_id=$turn AND approval_id=$approval;",
            ("$id", id), ("$turn", turn), ("$approval", approval.ToString("D"))) != 0) return;
        var count = Scalar<long>(connection, transaction, "SELECT COUNT(*) FROM approval_evidence WHERE conversation_id=$id AND turn_id=$turn;", ("$id", id), ("$turn", turn));
        if (count >= MaxJournalEntries) throw new InvalidOperationException("Turn approval limit exceeded.");
        Execute(connection, transaction, "INSERT OR IGNORE INTO approval_evidence(conversation_id,turn_id,approval_id) VALUES($id,$turn,$approval);",
            ("$id", id), ("$turn", turn), ("$approval", approval.ToString("D")));
    }

    private sealed class Lease(SqliteConversationStore store, string id, PluginExecutionContext context, long fence, string token) : IConversationTurnLease
    {
        private int _disposed;
        public string ConversationId => id;
        public long FencingToken => fence;
        public TimeSpan RenewalInterval => TimeSpan.FromMilliseconds(store._leaseMilliseconds / 3);
        internal string Token => token;
        internal SqliteConversationStore Store => store;
        internal PluginExecutionContext Context => context;
        public Task<bool> IsHeldAsync(CancellationToken cancellationToken = default) =>
            Volatile.Read(ref _disposed) != 0 ? Task.FromResult(false) : store.CheckLeaseAsync(this, false, cancellationToken);
        public Task<bool> RenewAsync(CancellationToken cancellationToken = default) =>
            Volatile.Read(ref _disposed) != 0 ? Task.FromResult(false) : store.CheckLeaseAsync(this, true, cancellationToken);
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) await store.ReleaseLeaseAsync(this);
        }
    }

    private Task<bool> CheckLeaseAsync(Lease lease, bool renew, CancellationToken cancellationToken)
    {
        using var connection = Open(cancellationToken);
        var parameters = Boundary(lease.ConversationId, lease.Context).Concat([("$fence", (object)lease.FencingToken), ("$token", lease.Token), ("$duration", _leaseMilliseconds)]).ToArray();
        var predicate = $"id=$id AND tenant=$tenant AND owner=$owner AND environment=$environment AND fence=$fence AND lease_token=$token AND lease_expires>{DbNow}";
        var result = renew
            ? Execute(connection, null, $"UPDATE conversations SET lease_expires={DbNow}+$duration WHERE {predicate};", parameters) != 0
            : Scalar<long>(connection, null, $"SELECT COUNT(*) FROM conversations WHERE {predicate};", parameters) != 0;
        return Task.FromResult(result);
    }

    private Task ReleaseLeaseAsync(Lease lease)
    {
        using var connection = Open(CancellationToken.None);
        Execute(connection, null, "UPDATE conversations SET lease_token=NULL, lease_expires=0 WHERE id=$id AND fence=$fence AND lease_token=$token;",
            ("$id", lease.ConversationId), ("$fence", lease.FencingToken), ("$token", lease.Token));
        return Task.CompletedTask;
    }

    private ConversationRecord RequireLease(SqliteConnection connection, SqliteTransaction transaction, string id, PluginExecutionContext context, IConversationTurnLease lease)
    {
        if (lease is not Lease own || !ReferenceEquals(own.Store, this) || own.ConversationId != id ||
            own.Context.TenantId != context.TenantId || own.Context.CallerId != context.CallerId || own.Context.EnvironmentId != context.EnvironmentId)
            throw new ConversationConflictException();
        var predicate = $"id=$id AND tenant=$tenant AND owner=$owner AND environment=$environment AND fence=$fence AND lease_token=$token AND lease_expires>{DbNow}";
        var json = Scalar<string?>(connection, transaction, $"SELECT record_json FROM conversations WHERE {predicate};",
            Boundary(id, context).Concat([("$fence", (object)own.FencingToken), ("$token", own.Token)]).ToArray());
        return json is null ? throw new ConversationConflictException() : Deserialize<ConversationRecord>(json);
    }

    private Journal RequireActiveJournal(SqliteConnection connection, SqliteTransaction transaction, string id, string turn,
        PluginExecutionContext context, IConversationTurnLease lease)
    {
        var record = RequireLease(connection, transaction, id, context, lease);
        var journal = LoadJournal(connection, transaction, id);
        return journal is null || journal.TurnId != turn || journal.Fence != lease.FencingToken || journal.Version != record.ConcurrencyVersion
            ? throw new ConversationConflictException() : journal;
    }

    private static Journal? LoadJournal(SqliteConnection connection, SqliteTransaction transaction, string id)
    {
        using var command = Command(connection, transaction, "SELECT turn_id,user_message,fence,expected_version FROM turn_journals WHERE conversation_id=$id;", ("$id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new Journal(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3)) : null;
    }
    private sealed record Journal(string TurnId, string UserMessage, long Fence, long Version);

    private static ConversationRecord? LoadRecord(SqliteConnection connection, SqliteTransaction? transaction, string id, PluginExecutionContext context)
    {
        var json = Scalar<string?>(connection, transaction,
            "SELECT record_json FROM conversations WHERE id=$id AND tenant=$tenant AND owner=$owner AND environment=$environment;", Boundary(id, context));
        return json is null ? null : Deserialize<ConversationRecord>(json);
    }

    private static (string, object)[] Boundary(string id, PluginExecutionContext context) =>
        [("$id", id), ("$tenant", context.TenantId), ("$owner", context.CallerId), ("$environment", context.EnvironmentId)];
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, XrmJson.Options);
    private static void ValidateSession(string serializedSession)
    {
        if (Encoding.UTF8.GetByteCount(serializedSession) > MaxSessionBytes)
            throw new InvalidOperationException("Conversation session exceeds the local storage limit.");
        using var document = JsonDocument.Parse(serializedSession, new JsonDocumentOptions { MaxDepth = 64 });
    }
    private static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, XrmJson.Options) ?? throw new InvalidOperationException("Stored data is invalid.");
    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }
    private static int Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object)[] parameters)
    { using var command = Command(connection, transaction, sql, parameters); return command.ExecuteNonQuery(); }
    private static T Scalar<T>(SqliteConnection connection, SqliteTransaction? transaction, string sql, params (string, object)[] parameters)
    {
        using var command = Command(connection, transaction, sql, parameters);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? default! : (T)value;
    }
}
