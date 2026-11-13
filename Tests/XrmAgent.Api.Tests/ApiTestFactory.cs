using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.Api.Tests;

internal sealed class ApiTestFactory : WebApplicationFactory<Program>
{
    // Match the checked-in placeholder config; the static test metadata avoids any network call.
    internal const string Issuer = "https://identity.example.invalid/";
    internal const string Audience = "xrm-agent-api";
    private readonly RSA _rsa = RSA.Create(2048);
    private readonly string? _sqlitePath;
    private readonly bool _production;
    internal TestConversationStore Store { get; } = new();
    internal ApiTestFactory(string? sqlitePath = null, bool production = false) { _sqlitePath = sqlitePath; _production = production; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (_production) builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Jwt:Authority"] = Issuer,
            ["Authentication:Jwt:Issuer"] = Issuer,
            ["Authentication:Jwt:Audience"] = Audience,
            ["Agent:MaxHistoryPageSize"] = "3",
            ["ConversationStore:Provider"] = _sqlitePath is null ? null : "Sqlite",
            ["ConversationStore:SqlitePath"] = _sqlitePath
        }));
        builder.ConfigureServices(services =>
        {
            var key = new RsaSecurityKey(_rsa) { KeyId = "local-test-key" };
            var configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
            configuration.SigningKeys.Add(key);
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                options.TokenValidationParameters.ClockSkew = TimeSpan.Zero;
            });
            if (_sqlitePath is null)
            {
                services.RemoveAll<IConversationStore>();
                services.AddSingleton<IConversationStore>(Store);
            }
            services.RemoveAll<ConversationContextOptions>();
            services.AddSingleton(new ConversationContextOptions { MaxHistoryPageSize = 3 });
            services.RemoveAll<IAssistantService>();
            services.AddScoped<IAssistantService, FakeAssistant>();
            services.RemoveAll<IApprovalService>();
            services.AddScoped<IApprovalService, FakeApprovals>();
        });
    }

    internal string Token(string subject = "alice", string tenant = "tenant-a", string? issuer = null,
        string? audience = null, bool expired = false, bool omitSubject = false, string[]? environments = null)
    {
        var claims = new List<Claim> { new("tid", tenant) };
        if (!omitSubject) claims.Add(new Claim("sub", subject));
        foreach (var environment in environments ?? ["env-a", "env-b"]) claims.Add(new Claim("xrm_environment", environment));
        claims.Add(new Claim("xrm_policy", "env-a|Security.Read"));
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken(issuer ?? Issuer, audience ?? Audience, claims,
            notBefore: now.AddMinutes(-10), expires: expired ? now.AddMinutes(-5) : now.AddMinutes(5),
            signingCredentials: new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = "local-test-key" }, SecurityAlgorithms.RsaSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _rsa.Dispose();
    }
}

internal sealed class FakeApprovals : IApprovalService
{
    public Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(PluginExecutionContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<ApprovalRequest>>([Create(Guid.NewGuid(), ApprovalDecision.Pending, context)]);
    public Task<ApprovalRequest> DecideAsync(Guid id, ApprovalDecision decision, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Create(id, decision, context));
    public Task<ApprovalRequest> RequireApprovalAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    private static ApprovalRequest Create(Guid id, ApprovalDecision decision, PluginExecutionContext context) =>
        new(id, "HASH_MUST_NOT_LEAK", context.TenantId, context.CallerId, context.EnvironmentId, DateTimeOffset.UtcNow.AddMinutes(1), decision, false);
}

internal sealed class FakeAssistant : IAssistantService
{
    private static readonly Guid InvocationId = Guid.Parse("c04ce338-6a78-46de-9b5f-03dce276bdc4");
    private static ApprovalRequest Approval() => new(Guid.Parse("4fda409b-c319-40bf-a083-9fb3303830bb"),
        "HASH_MUST_NOT_LEAK", "TENANT_MUST_NOT_LEAK", "OWNER_MUST_NOT_LEAK", "ENVIRONMENT_MUST_NOT_LEAK",
        DateTimeOffset.UtcNow.AddMinutes(2), ApprovalDecision.Pending, false);

    public Task<AssistantTurnResponse> RunAsync(AssistantTurnRequest request, PluginExecutionContext context, CancellationToken cancellationToken)
    {
        if (request.Message == "missing") throw new ConversationNotFoundException();
        if (request.Message == "busy") throw new ConversationConflictException();
        if (request.Message == "timeout") throw new AssistantTurnTimeoutException();
        if (request.Message == "unexpected") throw new InvalidOperationException("SENSITIVE_EXCEPTION_TEXT");
        return Task.FromResult(Response());
    }

    public async IAsyncEnumerable<AssistantStreamEvent> RunStreamingAsync(AssistantTurnRequest request,
        PluginExecutionContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (request.Message == "fail-before") throw new InvalidOperationException("SENSITIVE_EXCEPTION_TEXT");
        yield return new AssistantStreamEvent(AssistantStreamEventKind.ApprovalRequired, approval: Approval());
        yield return new AssistantStreamEvent(AssistantStreamEventKind.Content, contentMessageId: "message-1",
            contentPart: new ConversationContentPart(ConversationContentKind.ThinkingSummary, "Displayable summary", partId: "part-1"));
        await Task.Yield();
        if (request.Message == "fail-after") throw new InvalidOperationException("SENSITIVE_EXCEPTION_TEXT");
        if (request.Message == "timeout-after") throw new AssistantTurnTimeoutException();
        yield return new AssistantStreamEvent(AssistantStreamEventKind.ToolResult, toolExecution: Execution());
        yield return new AssistantStreamEvent(AssistantStreamEventKind.Completed, response: Response());
    }

    private static AssistantTurnResponse Response() => new("complete", "session-1", [Execution()], [Approval()],
        [new AssistantOutputMessage(ConversationMessageRole.Assistant,
            [new ConversationContentPart(ConversationContentKind.Refusal, "Displayable refusal", partId: "part-2")], "message-2")]);

    private static ToolExecutionRecord Execution()
    {
        using var data = System.Text.Json.JsonDocument.Parse("""{"name":"safe","secret":"MUST_NOT_LEAK"}""");
        return new ToolExecutionRecord("security_get_roles", new ToolResult(ToolResultStatus.Success, data.RootElement), InvocationId);
    }
}

internal sealed class TestConversationStore : IConversationStore
{
    private readonly ConcurrentDictionary<string, ConversationRecord> _records = new();
    internal int LastPageSize { get; private set; }
    internal bool LeakRecords { get; set; }
    private bool Owned(string id, PluginExecutionContext context, out ConversationRecord? record)
    {
        var exists = _records.TryGetValue(id, out record);
        return exists && record!.TenantId == context.TenantId && record.OwnerId == context.CallerId && record.EnvironmentId == context.EnvironmentId;
    }
    public Task<ConversationPage> ListAsync(PluginExecutionContext context, int pageSize, string? continuationToken = null, CancellationToken cancellationToken = default)
    {
        LastPageSize = pageSize;
        return Task.FromResult(new ConversationPage([]));
    }
    public Task<ConversationRecord?> LoadAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Owned(id, context, out var record) || (LeakRecords && record is not null) ? record : null);
    public Task<ConversationHistoryPage?> LoadHistoryAsync(string id, PluginExecutionContext context, int pageSize, string? continuationToken = null, CancellationToken cancellationToken = default)
    {
        LastPageSize = pageSize;
        return Task.FromResult(Owned(id, context, out _) ? new ConversationHistoryPage([]) : null);
    }
    public Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(string id, PluginExecutionContext context, int maxTokens, ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<ConversationMessage>?> LoadSummarySourceAsync(string id, PluginExecutionContext context, long? afterSequence, long beforeSequence, int maxMessages, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IConversationTurnLease?> TryAcquireTurnLeaseAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ConversationRecord> RecoverAbandonedTurnAsync(string id, PluginExecutionContext context, IConversationTurnLease lease, ITextTokenCounter tokenCounter, int maximumPersistedTokenCount, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task BeginTurnAsync(string id, string turnId, string userMessage, long expectedVersion, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RecordToolEvidenceAsync(string id, string turnId, ToolExecutionEvidence evidence, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RecordApprovalEvidenceAsync(string id, string turnId, Guid approvalId, PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<ConversationRecord> SaveAsync(ConversationRecord record, long expectedVersion, CancellationToken cancellationToken = default)
    {
        _records[record.ConversationId] = record;
        return Task.FromResult(record);
    }
    public Task<ConversationRecord> SaveTurnAsync(ConversationRecord record, IReadOnlyList<ConversationMessage> messages, long expectedVersion, int maxTokens, PluginExecutionContext context, IConversationTurnLease lease, ITextTokenCounter tokenCounter, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<bool> DeleteAsync(string id, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(Owned(id, context, out _) && _records.TryRemove(id, out _));
}
