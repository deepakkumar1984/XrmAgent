# Conversation and registry learning guide

Phases 4 and 5 introduce conversation contracts, a Development-only SQLite store, and an explicitly approved static registry. The host currently approves no production plugins. A real provider and a production distributed store are still required before the full phase 4 exit condition is satisfied.

## 1. Follow one turn

Start with `XrmAssistantService.RunAsync` or `RunStreamingAsync`. One cancellation deadline starts before a conversation is created or loaded. `ConversationService` obtains an owner-bound lease and reloads the record under that lease. The router then selects tools, the context is rebound after their schemas are known, and the runtime receives the remaining duration and prompt/output limits. Every supplied tool wrapper checks the lease, links its cancellation to the turn, and records returned execution evidence.

Before the first model request the orchestrator writes an active turn journal. Returned tool outcomes are journaled before they are sent back to the runtime. On success, it atomically saves the canonical result and closes the journal, then emits the completed response. It does not build the final answer by concatenating streaming deltas. On failure, disconnect, or timeout, it attempts a separately bounded save with the corresponding status. If the worker dies, the next owner-bound lease holder recovers the abandoned journal as an interrupted turn. History does not show that recovered turn until recovery runs. A crash between an external response and its journal write can still lose that outcome; future writes need a separate durable audit/idempotency design.

`ConversationContentPart` separates who spoke from what was produced. A final answer is the concatenation of final `Text` parts. `ThinkingSummary` is only for a provider's explicitly displayable summary, and is never a request for hidden reasoning. A `ToolCall` and its `ToolResult` use the same call ID and tool name; their text is a safe summary, not raw arguments. A refusal or pending approval can complete with an empty answer. For example:

```csharp
var message = new AssistantOutputMessage(
    ConversationMessageRole.Assistant,
    [new ConversationContentPart(ConversationContentKind.Refusal, "I cannot do that.")]);

var result = new AssistantRuntimeResult(
    answer: "",
    sessionState: sessionJson.RootElement,
    outputMessages: [message]);
```

Version 2 transcript messages have a turn ID, a message ID, ordered part IDs, tokenizer identity, turn status, and sequence. The user entry also carries known approval IDs, including those observed before an interruption. The public response adds typed `messages` while retaining `answer`; history retains `content` and adds typed `parts`. Streaming adds a `content` event. See [the API contract](api-contract.md) for details.

When a provider supplies a function call, the phase 6 adapter must pass its call ID into the guarded tool boundary before invocation. This lets the journal and a recovered transcript retain the same call ID even if the process stops:

```csharp
var execution = await selectedTool.InvokeRawAsync(rawArguments, providerCallId, cancellationToken);
// execution.InvocationId is the application ID; execution.ProviderCallId is the provider ID.
```

The overload without a provider ID uses the application invocation ID, which is suitable for local callers. Public IDs are bounded ASCII identifiers; the runtime must reject or safely map provider IDs that do not fit that contract.

## 2. Sequence numbers and migration

`MessageCount` means retained messages; `NextMessageSequence` is a separate monotonic counter. If retention leaves two entries from sequences 40 and 41, the next append starts at 42, not 2. `ConversationService.AppendTurnAsync` allocates from the counter and supplies both the expected version and lease to `SaveTurnAsync`. The storage implementation must update the record and messages in one transaction.

Nonempty legacy records without version 2 typed groups are rejected for another turn. They must be migrated before use. Do not fill the next sequence from the retained count: inspect the authoritative sequence high-water mark, including archived entries, or use a separately persisted allocator. Reconstruct each user/assistant/tool group and its call correlation from trustworthy records. If a tool call cannot be reconstructed, retain it as historical evidence and exclude that incomplete group from provider context; do not fabricate a provider call. Assign tokenizer identity, recalculate counts, verify ordering, and commit the migration atomically. Preserve the original transcript and test rollback before applying a migration to real data. No production migration tool or production store is supplied here.

`ConversationContextWindowBuilder` takes a contiguous suffix of whole user-led groups and excludes interrupted or unresolved groups. Approval-bearing turns stay out of model history until a later phase can reconcile the approval decision in the transcript. A history suffix beginning with an orphan assistant/tool message is not sent to the model. When older entries are omitted, `ExtractiveConversationSummarizer` samples at most `Agent:MaxSummarySourceMessages` entries (default and maximum 64) and creates a token-bounded, explicitly lossy excerpt with first/last sequence provenance. `Agent:MaxSummaryTokens` defaults to 1,024; the actual reserve is also limited to one quarter of the space left after the current message and instructions. It excludes thinking summaries and labels interrupted or approval-bearing turns. Summaries are untrusted data and can omit important details; the full retained transcript remains available. Model-context compaction itself does not delete history.

## 3. Local SQLite and production storage

To enable the local store, create a local directory with restricted access and set an absolute database path before starting the API in Development:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ConversationStore__Provider = "Sqlite"
$env:ConversationStore__SqlitePath = "C:\Work\xrmagent-local\conversations.db"
dotnet run --project XrmAgent.Api
```

The directory must already exist. The database, WAL and shared-memory files can contain unencrypted conversation/session data. Use a local disk and protect these files with appropriate OS permissions. The store is rejected in the Production environment; it does not implement encryption, multi-host coordination, backups, production audit or secure deletion. `/health/ready` stays `503` because the provider runtime and other required services are missing.

`IConversationTurnLease` defines a store-issued monotonic fence, renewal interval, ownership check, and renewal. The real store must tie the lease to tenant, owner, environment, and conversation, use a shared expiry clock, and deny renewal after expiry. It must support takeover after a crash and must issue a larger fence for each successful acquisition.

The `SaveTurnAsync` contract requires the following checks and update **inside one storage transaction**:

```text
load owner-bound record and active lease for update
require record.version == expectedVersion
require lease is unexpired and lease.fence == suppliedFence
require first appended sequence == record.nextMessageSequence
recount existing retained messages if tokenizer identity changed
append all turn messages; update status, session, counters and version
commit
```

The SQLite implementation uses one local database file, transactions, a database-clock lease expiry, a random lease token and monotonically increasing fence. It journals minimal evidence, keeps evidence and turn receipts after transcript retention, and uses random server-side pagination tokens bound to owner, environment, query and page size. It rejects sessions or transcript messages above 4 MiB and turns above 4,096 messages; it rewrites retained messages in the transaction and is intended for development workloads. Do not share the SQLite file over a network filesystem. An `IsHeldAsync` check before dispatch cannot fence an external side effect if the lease expires immediately afterward. Writes remain disabled. Before enabling them, design a production durable execution ledger and downstream fencing/idempotency mechanism appropriate to Dataverse, including unknown outcomes and recovery.

The store's `LoadRecentHistoryAsync` recalculates stale counts **before** selecting its bounded, complete-turn suffix. `SaveTurnAsync` recalculates retained totals when tokenizer identity changes. The orchestration layer counts instructions, selected tool name/description/schema, summary, history and current message as a preliminary bound.

`BudgetedModelClient` compiles an immutable request and applies the output and byte limits. **The full-request input token check is temporarily disabled by default**, as requested. An oversized input may therefore be rejected by Azure; `MaxPromptTokens` does not prove the actual request fits. Existing preliminary history-selection and storage limits are separate and remain in place. To restore full-request checks after a verified counter is available, enable them explicitly:

```csharp
var prompt = ModelPromptSnapshot.FromRuntimeRequest(runtimeRequest, continuationMessages);
var client = new BudgetedModelClient(providerAdapter, tokenCounter,
    runtimeRequest.MaxPromptTokens, runtimeRequest.ReservedOutputTokens,
    enforceInputTokenBudget: true);
var responseBytes = await client.SendAsync(prompt, cancellationToken);
```

The future phase 6 runtime must route every provider call through this client. With counting enabled, the provider adapter must count its actual framed input and encode the output cap in the bytes it sends; counting is asynchronous so a supported remote count endpoint can be used. [Official OpenAI documentation](https://developers.openai.com/api/docs/guides/token-counting) explains that local text tokenizers alone do not account reliably for tool schemas and framing, and that output limits can include non-visible formatting and reasoning tokens. Azure support for exact complete-request counting has not been established: [Microsoft's Azure Responses REST reference](https://learn.microsoft.com/en-us/rest/api/microsoft-foundry/azureopenai/responses) documents response operations but does not list a preflight input-count operation. This does not prove that no other supported Azure counting method exists. The selected transcript is authoritative; opaque provider state must not silently add a second history.

### Azure Responses adapter: learn by following the request

`AzureResponsesModelAdapter` prepares the Azure v1 Responses JSON, including deployment, instructions, text history, tool schemas, `max_output_tokens`, `stream`, and `store: false`. It freezes the request bytes before sending them. It sends `api-key` in an HTTP header, disables automatic redirects and bounds the response body. The model adapter returns raw JSON or SSE bytes; it does not parse a completion, run tools, or register an `IAssistantRuntime`.

The confirmed deployment is `gpt-6.1-terra`, version `2026-10-26`. [Microsoft's model documentation](https://learn.microsoft.com/en-us/azure/foundry/openai/how-to/reasoning) lists a 1,050,000-token context, 922,000-token maximum input, and 128,000-token maximum output for that version. Verify those limits and the deployed version again when configuring a real deployment. The existing active prompt and output defaults are 128,000 and 16,000. The following is a wiring example, **not an enabled runtime**:

```csharp
// Namespaces: XrmAgent.Infrastructure.AI, XrmAgent.AgentFramework.Agents.
// Set AZURE_OPENAI_RESPONSES_ENDPOINT and AZURE_OPENAI_API_KEY outside source control.
var endpoint = new Uri(Environment.GetEnvironmentVariable("AZURE_OPENAI_RESPONSES_ENDPOINT")
    ?? throw new InvalidOperationException("Missing Azure endpoint."));
var options = new AzureResponsesModelOptions(endpoint, "gpt-6.1-terra",
    "azure-gpt-6.1-terra-2026-10-26", 1_050_000, 922_000, 128_000);
using var adapter = new AzureResponsesModelAdapter(options, _ =>
    ValueTask.FromResult(Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY")
        ?? throw new InvalidOperationException("Missing Azure API key.")));
// The current default skips the complete input-token check; output and byte limits still apply.
var modelClient = new BudgetedModelClient(adapter, tokenCounter: null,
    maxPromptTokens: 128_000, reservedOutputTokens: 16_000);
```

The endpoint should be the complete HTTPS `/openai/v1/responses` URL, held in local configuration or a secret-managed deployment. The key provider can later read a secret store; never put a key in source control or send it in a URL. No real key is needed for the local tests. Microsoft documents the [Responses request and API-key header](https://learn.microsoft.com/en-us/azure/foundry/openai/how-to/responses) and the [v1 API lifecycle](https://learn.microsoft.com/en-us/azure/foundry/openai/api-version-lifecycle).

On 13 November 2026, the opt-in live probe sent one harmless text request with `store: false` and a 1,024-token output cap to the configured `gpt-6.1-terra` deployment. Azure returned a completed text response. This verifies that basic connection and request; it does not verify live streaming, tool calls, exact token counting, or the app runtime. The standalone probe is intentionally separate from the normal test suite:

```powershell
dotnet run --project Tests/XrmAgent.AzureResponsesProbe -- --live
```

This command sends a real, potentially billable request using the endpoint and key in the current process environment. The probe does not print the key or response text.

To finish this integration manually:

1. Verify whether this Azure deployment offers an exact input-count API, including instructions, message framing and every tool schema. If it does, implement `IAzureResponsesInputTokenCounter` against that documented Azure contract; otherwise obtain a provider-supported exact method. Do not assume the OpenAI count URL exists on Azure. Implement a verified `ITextTokenCounter` for preliminary conversation selection and persistence, with the same tokenizer identity. A byte or character count is not a production substitute.
2. Supply the verified counter to the adapter and re-enable the check with `enforceInputTokenBudget: true` in `BudgetedModelClient` for **every** model request. Tests must prove the counted inputs match the frozen bytes transmitted, including streaming and tool results. The mock probe's fake counter only tests control flow.
3. Implement the phase 6 runtime: parse Responses JSON and typed SSE events, recognize failure/incomplete/refusal events, and retain the provider's canonical final output. Handle disconnects, cancellation, byte limits and malformed or incomplete streams. No runtime is wired into the API yet.
4. Design secure, short-lived tool continuation state before enabling function calls. Persisted `ToolCall` and `ToolResult` text is only a safe summary; it cannot reconstruct original validated arguments or provider reasoning. The current adapter explicitly rejects non-text history and tool continuations instead of inventing them. Preserve matching call IDs and all required reasoning/function items, ensure their entire next request is counted, and never leak raw arguments into the public transcript.
5. Run a controlled test against the actual deployment with an authorized key, using harmless prompts and a test-safe tool. Verify the output cap, version, streaming, tool schemas, token count, errors and data-retention behavior. The local simulation does not validate Azure availability or behavior.

`postman/simulations/azure-responses.context.yaml` records local simulation assumptions and the run command. Its stand-in was built locally because the Postman CLI was signed out; no owner's published mock was searched. It uses a fake key and fake counter, and never contacts Azure.

## 4. Add a trusted static plugin

The API currently builds an empty `PluginCatalogBuilder`. To experiment, add a static project reference, implement a trusted plugin and a scoped tool type, then explicitly approve both in the composition root. The plugin and tool type must be public and in the same assembly. The manifest must match `Describe()` exactly.

```csharp
public sealed class GreetingPlugin : IPlugin
{
    public PluginDescriptor Describe() =>
        new("greeting", "1.0", "Greeting lookup", ["Demo"], ["greeting"]);

    public void RegisterServices(IServiceCollection services) =>
        services.AddScoped<GreetingTools>();
}

public sealed class GreetingTools
{
    [AgentTool(Name = "greeting_read", Description = "Read a greeting",
        Category = "Demo", OperationKind = ToolOperationKind.Read,
        RequiredPolicy = "Demo.Read")]
    public Task<ToolResult> Read(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var data = JsonSerializer.SerializeToElement(new { greeting = $"Hello, {name}" });
        return Task.FromResult(new ToolResult(ToolResultStatus.Success, data));
    }
}
```

```csharp
var manifest = new ApprovedPluginManifest(
    ManifestVersion: 1, HostContractVersion: 1,
    Id: "greeting", Version: "1.0", Description: "Greeting lookup",
    AssemblyName: typeof(GreetingPlugin).Assembly.GetName().Name!,
    EntryPoint: typeof(GreetingPlugin).FullName!,
    Categories: ["Demo"], Tags: ["greeting"]);

new PluginCatalogBuilder()
    .Add(manifest, new GreetingPlugin(), typeof(GreetingTools))
    .BuildAndRegister(builder.Services);
```

These snippets require the `XrmAgent.Core.Abstractions`, `.Attributes`, `.Models`, `XrmAgent.Registry`, `Microsoft.Extensions.DependencyInjection`, and `System.Text.Json` namespaces. Replace the existing empty catalog registration; do not register two catalogs. Plugin `RegisterServices` must only register services, not connect to Dataverse. Constructor dependencies are checked by the API's service-provider validation. The manifest is a deployment approval, not a sandbox: in-process plugin code is trusted and must be reviewed, including credentials and side effects. A method labelled `Read` can still perform a write if its implementation is wrong.

Discovery accepts declared public attributed instance methods returning `Task<ToolResult>` or `ValueTask<ToolResult>`. Names are unique ignoring case at startup but lookup is exact and case-sensitive. Supported required arguments are strings, booleans, `int`, `long`, `decimal`, `double`, and nullable variants. Cancellation is injected separately; model arguments cannot bind `PluginExecutionContext`. Optional parameters, arbitrary objects, static or generic methods, and ambiguous overloads are rejected. Use scoped services to obtain trusted caller and environment context. Unknown or invalid input is rejected before invocation; tool errors become safe codes through the guarded pipeline. Dynamic DLL loading and file manifests are not implemented.

## 5. Try the local checks

```powershell
dotnet test Tests/XrmAgent.Registry.Tests/XrmAgent.Registry.Tests.csproj --verbosity minimal
dotnet test Tests/XrmAgent.AgentFramework.Tests/XrmAgent.AgentFramework.Tests.csproj --verbosity minimal
dotnet test Tests/XrmAgent.Infrastructure.Tests/XrmAgent.Infrastructure.Tests.csproj --verbosity minimal
dotnet test Tests/XrmAgent.Api.Tests/XrmAgent.Api.Tests.csproj --verbosity minimal
```

The registry tests exercise a scoped fake read through the real guarded pipeline, invalid manifests/signatures, exact lookup, cancellation, safe exceptions, startup DI validation, and a blocked write. Conversation tests include a killed local worker, SQLite reopen and fence recovery, retention, tokenizer changes, summaries, timeouts and stream ordering. HTTP tests use locally signed JWTs and fake assistants with fake storage or a local SQLite file. These normal test suites do not contact a real provider, identity server, Dataverse, or production distributed store; `/health/ready` remains `503`.
