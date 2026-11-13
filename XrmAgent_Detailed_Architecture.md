# XrmAgent: Detailed Architecture and Implementation Specification

**Status:** Proposed implementation blueprint  
**Scope:** .NET Web API, Microsoft Agent Framework, OpenAI-compatible providers, approximately 20 plugin assemblies and 100–200 callable functions  
**Audience:** Developers, technical leads, reviewers, and maintainers

## Contents

1. Architecture decisions and corrections
2. Runtime architecture
3. Complete solution structure
4. Project dependencies
5. Core contracts and models
6. API files and functions
7. Agent Framework files and functions
8. Router files and functions
9. Registry files and functions
10. Infrastructure files and functions
11. Plugin structure and implementation
12. Tool invocation pipeline
13. Startup and request execution flows
14. Configuration and dependency injection
15. Security, isolation, and operational controls
16. Testing strategy
17. Adding a new plugin
18. Implementation roadmap
19. Acceptance criteria
20. References

---

## 1. Architecture decisions and corrections

This design is for an XrmToolBox-style platform in which each plugin contributes several business functions. The platform exposes those functions as AI-callable tools through one primary conversational agent.

The initial design targets:

- One primary agent implementation, instantiated or configured for the appropriate request/session.
- One routing service, not necessarily another AI agent.
- One immutable metadata registry containing all approved plugin/tool definitions.
- Approximately 20 plugin assemblies, each contributing 5–10 functions.
- Request-scoped tool instances and caller/environment context.
- Persisted, owner-bound chat sessions with a 128K-token active prompt budget.
- Provider SDK construction in Infrastructure; agent orchestration in AgentFramework.

### 1.1 Important corrections to the earlier discussion

1. **A tool is a callable method, not inherently a class.** One class per tool is a maintainability convention in this design. A class with several independently registered methods is also valid. Microsoft documents converting C# methods into `AIFunction` instances using `AIFunctionFactory.Create`. [S1]
2. **`AgentToolAttribute`, `IPlugin`, and the registry/router contracts below are custom application components.** They are not Microsoft Agent Framework APIs.
3. **Use `IChatClient` from `Microsoft.Extensions.AI` rather than inventing a generic `IAIClient` wrapper.** The framework builds on this abstraction; provider-specific SDK construction remains in Infrastructure. [S2]
4. **The model requests a tool call; application code executes the business operation.** The tool is not uploaded as executable code to the model.
5. **Routing selects tools from already loaded assemblies.** Selecting a plugin does not normally load or unload its DLL during a conversation.
6. **Do not promise arbitrary DLL hot-loading.** Version 1 loads approved assemblies at startup and restarts for plugin changes. Dependency injection registration happens before the application service provider is built.
7. **OpenAI-compatible does not mean feature-identical.** Validate tool calling, streaming, JSON schema handling, and error behavior against each selected endpoint.
8. **200 tools do not automatically exceed a context window.** Tool schemas consume tokens and may affect selection quality; measure the effect rather than assuming a fixed limit.
9. **Routing is not authorization.** Recheck permissions immediately before every tool invocation.
10. **An existing XrmToolBox UI plugin is not automatically reusable.** Extract reusable business logic from desktop/UI dependencies into services before exposing it through this API.
11. **A provider's advertised context window is not a host budget.** Configure a conservative 128K-token active prompt window, reserve output tokens, and validate both values against the selected model's actual supported context capacity. Do not assume every current or future provider supports 1M tokens.
12. **Message roles and response content types are separate contracts.** `Assistant` identifies the speaker; thinking summaries, answer text, refusals, and tool calls identify the content. Preserve typed content through runtime output, streaming, and persistence instead of adding each response type to `ConversationMessageRole`. See section 5.6.1.

All file names, signatures, interfaces, and policies below are proposed application design unless explicitly identified as framework APIs. Signatures are design contracts, not a complete compilable implementation. Pin and test SDK/package versions before implementing the adapters.

## 2. Runtime architecture

```text
Authenticated caller
    |
    v
XrmAgent.Api
    |
    v
XrmAssistantService
    |-- ConversationService: load caller-owned session
    |-- IToolRouter: select authorized, relevant tool metadata
    |-- AgentFactory: construct/configure the agent
    |       |
    |       +-- IChatClient from Infrastructure.AI
    |       +-- AIFunction adapters for selected tools
    |
    v
Microsoft Agent Framework execution loop
    |
    +-- model request through IChatClient
    |
    +-- model requests a selected function
            |
            v
        ToolExecutionPipeline
            |-- validate arguments
            |-- authorize caller and environment
            |-- enforce approval where required
            |-- enforce budgets and idempotency
            |-- resolve scoped tool instance
            |-- invoke plugin function
            |-- audit and bound result
            v
        Plugin service -> Dataverse gateway -> approved environment
```

**AI call ownership:** `XrmAgent.Infrastructure/AI` constructs the provider-backed `IChatClient`. `XrmAgent.AgentFramework` uses that client through the agent runtime. Plugins do not call an LLM directly.

**Routing ownership:** `XrmAgent.Router` chooses a subset of tool definitions. A deterministic router is the default. If a model-based classifier is introduced later, its model interaction belongs behind an AgentFramework adapter, not inside plugin projects.

## 3. Complete solution structure

Every named `XrmAgent.*` project below is a separate `.csproj`. Other directories are ordinary folders. Additional plugin projects follow the same template.

```text
XrmAgent/
|-- XrmAgent.slnx
|-- global.json
|-- Directory.Build.props
|-- Directory.Packages.props
|-- .editorconfig
|-- README.md
|-- src/
|   |-- XrmAgent.Api/
|   |   |-- Program.cs
|   |   |-- appsettings.json
|   |   |-- Endpoints/
|   |   |   |-- ChatEndpoints.cs
|   |   |   |-- ConversationEndpoints.cs
|   |   |   |-- PluginEndpoints.cs
|   |   |   |-- ToolEndpoints.cs
|   |   |   `-- ApprovalEndpoints.cs
|   |   |-- Contracts/
|   |   |   |-- ChatRequest.cs
|   |   |   |-- ChatResponse.cs
|   |   |   `-- ApiError.cs
|   |   |-- Middleware/
|   |   |   |-- ExceptionHandlingMiddleware.cs
|   |   |   `-- CorrelationMiddleware.cs
|   |   `-- Security/HttpExecutionContextAccessor.cs
|   |
|   |-- XrmAgent.Core/
|   |   |-- Abstractions/
|   |   |   |-- IPlugin.cs
|   |   |   |-- IToolRegistry.cs
|   |   |   |-- IToolRouter.cs
|   |   |   |-- IToolInvoker.cs
|   |   |   |-- IToolExecutionPipeline.cs
|   |   |   |-- IAssistantRuntime.cs
|   |   |   |-- IAssistantTool.cs
|   |   |   |-- ITextTokenCounter.cs
|   |   |   |-- IToolAuthorizationService.cs
|   |   |   |-- IApprovalService.cs
|   |   |   |-- IExecutionContextAccessor.cs
|   |   |   |-- IConversationStore.cs
|   |   |   |-- IConversationTurnLease.cs
|   |   |   |-- IAuditWriter.cs
|   |   |   |-- IIdempotencyStore.cs
|   |   |   `-- IDataverseGateway.cs
|   |   |-- Attributes/AgentToolAttribute.cs
|   |   |-- Models/
|   |   |   |-- PluginDescriptor.cs
|   |   |   |-- ToolDescriptor.cs
|   |   |   |-- ToolInvocation.cs
|   |   |   |-- ToolResult.cs
|   |   |   |-- ToolSelection.cs
|   |   |   |-- PluginExecutionContext.cs
|   |   |   |-- ConversationRecord.cs
|   |   |   |-- ConversationMessage.cs
|   |   |   |-- ConversationMessageRole.cs
|   |   |   |-- ConversationContentKind.cs
|   |   |   |-- ConversationContentPart.cs
|   |   |   |-- AssistantOutputMessage.cs
|   |   |   |-- AssistantRuntimeRequest.cs
|   |   |   |-- AssistantRuntimeResult.cs
|   |   |   |-- AssistantRuntimeEvent.cs
|   |   |   |-- ConversationSummary.cs
|   |   |   |-- ConversationPage.cs
|   |   |   |-- ConversationHistoryPage.cs
|   |   |   |-- ToolExecutionRecord.cs
|   |   |   `-- ApprovalRequest.cs
|   |   `-- Exceptions/
|   |       |-- ToolValidationException.cs
|   |       `-- ToolExecutionException.cs
|   |
|   |-- XrmAgent.AgentFramework/
|   |   |-- Agents/XrmAssistantService.cs
|   |   |-- Agents/AgentFactory.cs
|   |   |-- Runtime/AgentFrameworkAssistantRuntime.cs
|   |   |-- Tools/AgentToolAdapter.cs
|   |   |-- Tools/ToolExecutionPipeline.cs
|   |   |-- Tools/ToolExecutionBudget.cs
|   |   |-- Tools/ToolArgumentValidator.cs
|   |   |-- Tools/ToolResultSanitizer.cs
|   |   |-- Conversations/ConversationService.cs
|   |   |-- Conversations/ConversationContextWindowBuilder.cs
|   |   |-- Conversations/ConversationContextWindow.cs
|   |   |-- Conversations/ConversationTurnState.cs
|   |   |-- Conversations/SessionSerializer.cs
|   |   |-- Options/AgentOptions.cs
|   |   |-- Options/ConversationContextOptions.cs
|   |   |-- Prompts/XrmAssistantInstructions.md
|   |   `-- DependencyInjection.cs
|   |
|   |-- XrmAgent.Router/
|   |   |-- ToolRouter.cs
|   |   |-- PluginScorer.cs
|   |   |-- ToolSelectionPolicy.cs
|   |   |-- ToolRoutingCandidate.cs
|   |   |-- Options/ToolRoutingOptions.cs
|   |   `-- DependencyInjection.cs
|   |
|   |-- XrmAgent.Registry/
|   |   |-- PluginCatalogBuilder.cs
|   |   |-- ApprovedAssemblyLoader.cs
|   |   |-- PluginManifestReader.cs
|   |   |-- ToolDiscoveryService.cs
|   |   |-- ToolDescriptorValidator.cs
|   |   |-- ToolRegistry.cs
|   |   |-- ReflectionToolInvoker.cs
|   |   |-- Options/PluginCatalogOptions.cs
|   |   `-- DependencyInjection.cs
|   |
|   |-- XrmAgent.Infrastructure/
|   |   |-- AI/
|   |   |   |-- ChatClientFactory.cs
|   |   |   |-- OpenAICompatibleClientBuilder.cs
|   |   |   |-- AzureOpenAIClientBuilder.cs
|   |   |   |-- ModelCapabilityValidator.cs
|   |   |   `-- AiProviderOptions.cs
|   |   |-- Dataverse/
|   |   |   |-- DataverseGateway.cs
|   |   |   |-- DataverseConnectionFactory.cs
|   |   |   |-- EnvironmentResolver.cs
|   |   |   `-- DataverseOptions.cs
|   |   |-- Security/
|   |   |   |-- ToolAuthorizationService.cs
|   |   |   `-- ApprovalService.cs
|   |   |-- Persistence/
|   |   |   |-- ConversationStore.cs
|   |   |   |-- ApprovalStore.cs
|   |   |   `-- IdempotencyStore.cs
|   |   |-- Telemetry/
|   |   |   |-- AuditWriter.cs
|   |   |   `-- TelemetrySetup.cs
|   |   `-- DependencyInjection.cs
|   |
|   `-- Plugins/
|       |-- XrmAgent.Plugins.Metadata/
|       |-- XrmAgent.Plugins.Security/
|       |-- XrmAgent.Plugins.Solutions/
|       |-- XrmAgent.Plugins.FetchXml/
|       `-- ... additional approved plugin projects
|
|-- tests/
|   |-- XrmAgent.Core.Tests/
|   |-- XrmAgent.Registry.Tests/
|   |-- XrmAgent.Router.Tests/
|   |-- XrmAgent.AgentFramework.Tests/
|   |-- XrmAgent.Infrastructure.IntegrationTests/
|   |-- XrmAgent.Api.IntegrationTests/
|   |-- XrmAgent.Plugins.Security.Tests/
|   `-- XrmAgent.Evaluations/
`-- docs/
    |-- architecture.md
    |-- plugin-authoring.md
    `-- decisions/
```

### Repository-level files

This tree describes the target layout. The current checkout uses `XrmAgent.slnx`, keeps projects at the repository root, and uses `Tests/`; no move into `src/` is required for the architecture. `global.json` now pins SDK 10.0.401; `Directory.Build.props` and `Directory.Packages.props` remain proposed. Response-content models and the concrete runtime adapter added above are required additions, not existing implementations.

- `global.json`: pins the supported .NET SDK selected by the team.
- `Directory.Build.props`: common nullable, analyzer, and build settings.
- `Directory.Packages.props`: centrally pins compatible package versions.
- `README.md`: local setup, environment variables, and test commands.
- `docs/decisions/`: records provider, persistence, plugin loading, and approval decisions.

## 4. Project dependencies

```text
Core                 -> no other solution project
Router               -> Core
Registry             -> Core
Infrastructure       -> Core
AgentFramework       -> Core
Plugins.*            -> Core
Api                  -> Core, AgentFramework, Router, Registry, Infrastructure
Api                  -> Plugins.* for the initial static-reference deployment
Tests                -> projects under test
```

`Api` is the composition root. It wires concrete implementations to Core contracts. `AgentFramework` must not reference concrete Infrastructure, Router, Registry, or plugin projects.

External dependencies are intentionally different:

- `AgentFramework` references the selected Microsoft Agent Framework and `Microsoft.Extensions.AI` packages.
- `Infrastructure` references provider SDKs, the AI abstraction, Dataverse SDKs, and persistence libraries.
- `Registry` references dependency-injection abstractions to register discovered implementations.
- `Core` may reference lightweight DI abstractions for `IPlugin.RegisterServices`; it does not reference provider SDKs or Agent Framework.
- Plugin services use Core DTOs and `IDataverseGateway`, keeping Dataverse SDK types inside Infrastructure where practical.

## 5. Core contracts and models

### 5.1 Plugin contract

**File:** `Abstractions/IPlugin.cs`

```csharp
public interface IPlugin
{
    PluginDescriptor Describe();
    void RegisterServices(IServiceCollection services);
}
```

- `Describe()`: returns the plugin identity and declared capabilities. It must agree with the validated manifest.
- `RegisterServices(...)`: registers plugin services and tool classes before the host is built. It must not open connections or perform business operations.

### 5.2 Registry contract

**File:** `Abstractions/IToolRegistry.cs`

```csharp
public interface IToolRegistry
{
    IReadOnlyList<PluginDescriptor> GetPlugins();
    IReadOnlyList<ToolDescriptor> GetTools();
    ToolDescriptor GetRequiredTool(string toolName);
}
```

- `GetPlugins()`: returns immutable catalog metadata, not live plugin instances.
- `GetTools()`: returns immutable definitions. Caller filtering happens in routing/API services.
- `GetRequiredTool(...)`: resolves an exact globally unique name or returns a controlled unknown-tool error.

### 5.3 Routing contract

**File:** `Abstractions/IToolRouter.cs`

```csharp
public interface IToolRouter
{
    Task<ToolSelection> SelectAsync(
        string message,
        PluginExecutionContext context,
        IReadOnlyList<string> previousToolNames,
        CancellationToken cancellationToken);

    Task<ToolSelection> SelectAsync(
        string message,
        PluginExecutionContext context,
        IReadOnlyList<string> previousToolNames,
        IReadOnlyList<string> pluginHints,
        CancellationToken cancellationToken);
}
```

`SelectAsync` filters unauthorized definitions, ranks relevant tools, preserves necessary multi-turn context, and returns a bounded selection plus internal selection reasons. It does not execute tools. The original overload supplies no hints; the additional overload accepts explicit plugin IDs as untrusted preferences. Both standard and streaming assistant turns forward the request's hints.

### 5.4 Invocation contract

**File:** `Abstractions/IToolInvoker.cs`

```csharp
public interface IToolInvoker
{
    Task<ToolResult> InvokeAsync(
        ToolDescriptor tool,
        ToolInvocation invocation,
        CancellationToken cancellationToken);
}
```

`InvokeAsync` is the low-level dispatch boundary. Only the guarded execution pipeline should call it. It resolves a scoped instance and invokes the registered method; it does not decide whether a caller is authorized.

### 5.5 Supporting contracts

- `IToolExecutionPipeline.ExecuteAsync(invocation, context, cancellationToken)`: application-level guarded execution boundary. Its AgentFramework implementation validates, authorizes, checks approval, and reserves idempotency before invoking `IToolInvoker`; it sanitizes and audits the outcome afterward.
- `IAssistantRuntime.RunAsync(...)` / `RunStreamingAsync(...)`: provider-neutral assistant runtime port. Its request carries Core `IAssistantTool` callables—not raw descriptors—so every model-requested tool invocation remains bound to the guarded execution pipeline.
- `ITextTokenCounter.CountTokens(...)`: provider-verified tokenizer port used for active-context and persisted-transcript accounting.
- `IToolAuthorizationService.AuthorizeAsync(tool, context, cancellationToken)`: checks plugin entitlement, tool policy, caller, tenant, environment, and operation type. Deny by default.
- `IApprovalService.RequireApprovalAsync(invocation, context, cancellationToken)`: returns an approval decision or pending request. Bind approval to canonical arguments and environment.
- `IExecutionContextAccessor.GetRequiredContext()`: returns trusted server-created identity and environment context. Never derive identity from model arguments.
- `IConversationStore.LoadAsync(...)`: loads a conversation only within its tenant/user boundary.
- `IConversationStore.ListAsync(...)`: returns a paged list of owner-visible sessions without loading serialized framework state.
- `IConversationStore.LoadHistoryAsync(...)`: returns a bounded, paged transcript only within the conversation's tenant/user/environment boundary.
- `IConversationStore.TryAcquireTurnLeaseAsync(...)`: acquires an owner-bound exclusive turn lease before model/runtime execution; it prevents concurrent turns from performing side effects against the same session.
- `IConversationStore.SaveAsync(record, expectedVersion, cancellationToken)`: persists with optimistic concurrency.
- `IConversationStore.SaveTurnAsync(...)`: atomically appends ordered messages with typed content, persists provider session state and turn status, and enforces the configured transcript-retention limit. Sequence allocation must remain monotonic after retention removes older entries.
- `IAuditWriter.WriteAsync(event, cancellationToken)`: records redacted execution evidence.
- `IIdempotencyStore.TryBeginAsync(...)`: atomically reserves an operation key.
- `IIdempotencyStore.CompleteAsync(...)`: records the completed outcome for replay.
- `IDataverseGateway.QueryAsync(...)`: executes a bounded approved query using application DTOs.
- `IDataverseGateway.ExecuteAsync(...)`: executes an explicitly supported command, not arbitrary SDK requests supplied by the model.

### 5.6 Model responsibilities

| File | Important fields | Purpose |
|---|---|---|
| `PluginDescriptor.cs` | Id, version, description, categories, tags | Plugin catalog identity and routing metadata. |
| `ToolDescriptor.cs` | Name, plugin ID, category, description, argument schema, implementation type/method, policy, timeout, operation kind | Separates model-visible schema from internal execution metadata. The original constructor remains available; the additional constructor accepts an optional category value. |
| `ToolInvocation.cs` | Invocation ID, tool name, arguments, conversation ID, idempotency key | Represents a requested execution. Trusted context is supplied separately. |
| `ToolResult.cs` | Status, data, safe error code, continuation token, truncated flag | Bounded structured result; no raw exceptions or credentials. |
| `ToolSelection.cs` | Selected tool names, reasons, fallback flag | Captures routing output and diagnostics. |
| `PluginExecutionContext.cs` | Tenant ID, caller ID, environment ID, correlation ID, effective policies | Immutable server-derived execution boundary. |
| `ConversationRecord.cs` | Owner, environment, serialized session, rolling summary, metadata, next message sequence, turn status, schema/concurrency versions | Persists conversation state without sharing mutable sessions across users; separates retained counts from sequence allocation. |
| `ConversationMessage.cs` | Sequence, turn ID, role, ordered content parts, timestamp, tokenizer-specific token count | Immutable persisted transcript entry; preserves response types and turn boundaries. |
| `ConversationMessageRole.cs` | User, Assistant, Tool; internal System and Developer where supported | Identifies the speaker independently of content type. |
| `ConversationContentKind.cs` / `ConversationContentPart.cs` | Kind, text or typed payload, tool call ID/name, authorized attachment reference, annotations | Represents thinking summaries, text, tool calls/results, refusals, and supported structured or media content. |
| `AssistantOutputMessage.cs` | Role, ordered content parts, optional provider message ID and response phase | Carries runtime output before persistence assigns transcript sequences. |
| `ConversationPage.cs` / `ConversationHistoryPage.cs` | Bounded items, opaque continuation token | Supports loading older sessions and lengthy transcripts without unbounded API responses. |
| `AssistantRuntimeRequest.cs` / `AssistantRuntimeResult.cs` | Guarded tools, context/output/time budgets, bounded history, opaque session state, ordered output messages, answer projection, completion status | Keeps the assistant runtime port in Core without referencing AI SDK types or losing response semantics. |
| `AssistantRuntimeEvent.cs` | Event kind, message/part identity, safe typed payload, terminal result | Preserves typed response updates and stream ordering. |
| `ToolExecutionRecord.cs` | Tool name, call ID, sanitized result, optional approval ID | Correlates multiple calls and exposes a usable approval reference. |
| `ApprovalRequest.cs` | Invocation hash, owner, expiry, decision, consumed state | Prevents approvals from being reused for different operations. |

Use the implemented name `PluginExecutionContext` to avoid a collision with `System.Threading.ExecutionContext`. Other references to execution context in this blueprint mean this trusted Core type.

### 5.6.1 Message roles, thinking, and other AI response content

`ConversationMessageRole` answers **who produced the message**. The response model also needs `ConversationContentKind` to answer **what the message contains**. A thinking summary is assistant content; a function request is assistant content; the function's returned result has the tool role. A message may contain several ordered parts.

Proposed contracts preserve the existing numeric role values:

```csharp
public enum ConversationMessageRole
{
    User = 0,
    Assistant = 1,
    Tool = 2,
    System = 3,
    Developer = 4
}

public enum ConversationContentKind
{
    Text = 0,
    ThinkingSummary = 1,
    ToolCall = 2,
    ToolResult = 3,
    Refusal = 4,
    StructuredData = 5,
    Image = 6,
    Audio = 7,
    File = 8
}
```

| Role | Content kind | Example and handling |
|---|---|---|
| `User` | `Text`, supported attachments | The caller's request and authorized attachment references. |
| `Assistant` | `ThinkingSummary` | A provider-supplied, displayable reasoning summary, shown separately from the answer. |
| `Assistant` | `Text` | Answer or progress text. Optional progress/final phase belongs in message metadata. |
| `Assistant` | `ToolCall` | A named function request with a stable call ID and validated, safely projected arguments. |
| `Tool` | `ToolResult` | A sanitized outcome linked to that function request by call ID. |
| `Assistant` | `Refusal` | A provider-declared refusal, preserved explicitly instead of inferred from answer wording. |
| `Assistant` | `StructuredData`, supported media | Typed JSON, annotations, or authorized image/audio/file references when the adapter supports them. |
| `System`, `Developer` | `Text` | Internal trusted instructions only; excluded from public history and streaming. |

`ConversationContentPart` uses a discriminator and a validated payload for its kind: text for text/summary/refusal, structured data for function calls/results or JSON, and an authorized attachment reference for media. Do not put a binary asset or arbitrary provider object into the answer string. Capability checks determine which kinds an adapter can accept or emit; enumerating a kind does not implement support for it.

**Thinking boundary:** `ThinkingSummary` represents only reasoning that the provider explicitly makes available for display. It does not authorize exposing raw hidden reasoning or reconstructing it from private session state. OpenAI returns opted-in reasoning summaries separately from assistant message text and does not expose raw reasoning tokens. See [official OpenAI documentation: reasoning summaries](https://developers.openai.com/api/docs/guides/reasoning#reasoning-summaries). Keep opaque provider continuation state behind the session serializer and out of API output.

`AssistantRuntimeResult` carries ordered typed output messages. `Answer` remains a convenience projection of final answer text and may be empty for an approval-only, refusal-only, or media-only result. Do not invent text to make such a result persistable. Completion, interruption, timeout, and failure are turn statuses or terminal events, independent of speaker roles and content kinds.

The same content model must survive runtime results, streaming events, `ConversationService.AppendTurnAsync`, and history DTOs. Adding enum members alone would still discard thinking and other response types. Introduce typed content additively, retain the legacy answer/content projections where needed, and define persistence migration and API compatibility before storing the new shape.

### 5.7 Custom tool attribute

**File:** `Attributes/AgentToolAttribute.cs`

Apply this custom attribute to a public tool method. Suggested properties:

- `Name`: globally unique, stable function name, such as `security_get_roles`.
- `Description`: what the function does and when to use it.
- `Category`: routing category.
- `OperationKind`: read or write.
- `RequiredPolicy`: application authorization policy.
- `RequiresApproval`: explicit approval requirement.
- `TimeoutSeconds`: upper bound subject to host policy.

Do not duplicate argument schema manually in the attribute. Derive it from typed parameters and validate the generated schema.

The current attribute defaults to `Unspecified`, and `ToolDescriptor` rejects unspecified or invalid operation kinds. Authors must explicitly classify methods. The phase 1 host policy allows only classified reads; this metadata does not prove that an implementation is actually read-only, so plugin code and credentials still require review.

## 6. API files and functions

### `Program.cs`

- `Main` / top-level startup: load configuration, register authentication, discover approved plugins, register services, build the host, map endpoints, and start serving.
- Startup must fail if plugin IDs or tool names collide, required configuration is invalid, or enabled plugins cannot be registered.

### `Endpoints/ChatEndpoints.cs`

- `MapChatEndpoints(app)`: registers authenticated chat routes.
- `SendAsync(ChatRequest, XrmAssistantService, cancellationToken)`: validates message size and caller context, then delegates to the assistant.
- `StreamAsync(...)`: streams application-defined events with cancellation and backpressure. Never expose internal prompts, credentials, or hidden reasoning.

The stream preserves safe typed content with stable message/part IDs and ordered deltas. Proposed event names extend the existing categories:

| Event | Payload contract |
|---|---|
| `Message` | Answer/progress text delta and message/part identity. |
| `ThinkingSummary` | Displayable provider reasoning-summary delta and part identity. |
| `ToolCall` / `ToolResult` | Call ID, tool name, and sanitized request summary or outcome. |
| `Refusal` / `Content` | Typed refusal or supported structured/media content. |
| `ApprovalRequired` | Public approval DTO containing the approval ID, decision, and expiry. |
| `Completed` | Conversation ID, canonical final response, completion status, and correlation ID after persistence succeeds. |
| `Error` / `Interrupted` | Stable safe code and correlation ID; emitted when the connection permits a terminal event. |

Use the same JSON naming and enum representation as normal API responses. Project approvals into public DTOs before serialization; `ApprovalRequest` contains internal owner, tenant, environment, and invocation-hash fields. Handle failures after SSE headers start inside the streaming path, because JSON exception middleware cannot replace a response already in progress.

Suggested routes: `POST /api/chat` and `POST /api/chat/stream`.

### `Endpoints/ConversationEndpoints.cs`

- `CreateAsync(...)`: creates a clean, owner-bound conversation for an authorized environment. It never inherits history from a previous session.
- `ListAsync(...)`: returns a paged list of the caller's older sessions in the selected authorized environment.
- `GetAsync(id, ...)`: returns permitted session metadata without exposing serialized framework state.
- `GetHistoryAsync(id, ...)`: returns a bounded, paged transcript for one caller-owned session.
- `DeleteAsync(id, ...)`: applies the configured deletion and retention policy.

Suggested routes: `POST /api/conversations`, `GET /api/conversations`, `GET /api/conversations/{id}`, and `GET /api/conversations/{id}/history`. Session-list and history requests include an authorized environment ID and use opaque continuation tokens.

History entries include role and ordered typed content parts, with safe legacy text projection where required. Apply `MaxHistoryPageSize` to validation and defaults instead of hard-coding 100. Internal instruction messages and opaque provider state are excluded from public history.

### `Endpoints/PluginEndpoints.cs`

- `ListAsync(...)`: returns only plugins visible to the caller.
- `GetAsync(pluginId, ...)`: returns sanitized plugin details and visible tool names.

### `Endpoints/ToolEndpoints.cs`

- `ListAsync(...)`: returns authorized tool summaries without CLR types or internal policies.
- `GetSchemaAsync(name, ...)`: returns the permitted public argument schema.
- Optional `ExecuteAsync(...)`: direct execution route for administrative clients. Disabled by default; if enabled, it must call the same guarded pipeline as agent-originated calls.

### `Endpoints/ApprovalEndpoints.cs`

- `GetPendingAsync(...)`: lists approvals owned by the caller.
- `DecideAsync(id, decision, ...)`: records approve/reject after checking ownership, expiry, and policy.
- Approval is a structured application action, not inferred from arbitrary chat text.

### Supporting files

- `Contracts/ChatRequest.cs`: message, conversation ID, environment ID, optional explicit plugin hints. Hints are untrusted preferences, not permissions.
- `Contracts/ChatResponse.cs`: answer projection, ordered typed response messages, completion status, conversation ID, named/correlated safe execution summaries, pending approvals, correlation ID.
- `Contracts/ConversationContracts.cs`: safe session metadata and paged transcript DTOs that preserve roles, content kinds, ordering, and call IDs.
- `Contracts/ApiError.cs`: stable error code, safe message, correlation ID.
- `ExceptionHandlingMiddleware.InvokeAsync(...)`: maps errors to safe HTTP responses.
- `CorrelationMiddleware.InvokeAsync(...)`: creates/validates correlation IDs and propagates them.
- `HttpExecutionContextAccessor.GetRequiredContext()`: maps validated claims and authorized environment selection into the Core context.

## 7. Agent Framework files and functions

### `Agents/XrmAssistantService.cs`

**Purpose:** Coordinates one chat turn without embedding provider SDK code.

- `RunAsync(request, context, cancellationToken)`: loads the conversation, routes tools, creates/configures the agent, executes the turn, persists state, and returns a response.
- `RunStreamingAsync(...)`: equivalent streaming flow; preserves typed events, persists the canonical completed result, and records interruptions and known tool outcomes for recovery.
- `ValidateConversationBoundary(...)`: rejects mismatched owner, tenant, or environment.
- `BuildResponse(...)`: maps framework output into application response contracts.

The service does not implement a second model/tool loop around the framework. It delegates normal function-calling orchestration to the selected framework agent implementation.

Enforce one linked turn deadline across preparation and runtime execution. The runtime also receives the remaining duration and explicit prompt/output budgets. Passing a duration field alone does not cancel execution. A disconnect cannot roll back completed plugin writes; retain durable execution evidence and interruption status even when the final assistant answer cannot be saved.

### `Agents/AgentFactory.cs`

- `CreateAsync(selection, context, cancellationToken)`: loads instructions, resolves selected descriptors, and builds request-bound schema-preserving tool adapters.
- `BuildInstructions(context)`: combines static instructions with minimal trusted environment metadata.
- `ApplyRunLimits(...)`: applies supported framework options and application-level time/call budgets.

Do not cache a caller-bound agent or tool delegate globally. The exact agent/session API must match the pinned SDK version.

Load the maintained `Prompts/XrmAssistantInstructions.md` through a supported resource/content mechanism so edits to that file affect runtime instructions. Avoid maintaining a separate hard-coded prompt that silently omits its requirements.

### Core runtime ports

`IAssistantRuntime`, `IAssistantTool`, `ITextTokenCounter`, `AssistantRuntimeRequest`, and their result/event DTOs reside in **Core** so all layers share contracts without Core referencing an AI SDK. AgentFramework implements `IAssistantRuntime` with the selected Agent Framework and its injected `IChatClient`; Infrastructure constructs the provider-backed `IChatClient` and tokenizer. The runtime receives guarded `IAssistantTool` callables and must not bypass `IToolExecutionPipeline`.

### `Runtime/AgentFrameworkAssistantRuntime.cs`

- Implements Core's runtime port using the pinned Microsoft Agent Framework agent/session APIs and injected `IChatClient`.
- Converts guarded `IAssistantTool` instances into schema-preserving framework `AIFunction` instances; the framework owns the function-calling loop.
- Maps supported SDK content into Core content parts and stream events, including displayable thinking summaries, refusals, call IDs, annotations, and completion status.
- Applies provider-supported output limits and verifies the final prompt budget before each model request, including tool results added during the turn.
- Restores opaque continuation state without silently replaying an additional unbounded history alongside the selected Core context window.

The current `AgentFactory` and `AgentToolFunction` produce application configurations/callables; they do not yet construct a Microsoft Agent Framework agent or an `AIFunction`. This adapter is necessary to complete section 7 after provider construction is available. Its implementation belongs in AgentFramework; provider SDK construction remains in section 10's Infrastructure work.

### `Tools/AgentToolAdapter.cs`

- `CreateFunction(descriptor, context, conversationId)`: produces a caller- and conversation-bound callable that exposes the original typed argument schema while invoking the guarded pipeline.
- `CreateFunctions(selection, context, conversationId)`: creates the selected function collection.
- `MapResult(result)`: converts the application result into model-visible structured output.

Microsoft documents `AIFunctionFactory.Create` for wrapping methods and `DescriptionAttribute` for function/parameter descriptions. [S1]

**Implementation constraint:** Do not wrap every tool in a generic `Invoke(string toolName, string json)` delegate and accidentally expose only that generic schema. Preserve each tool's name, description, and parameter schema. Use a supported function wrapper/custom `AIFunction` implementation for the pinned package version when necessary. Ensure every invocation reaches the pipeline, not an unguarded delegate.

### `Tools/ToolExecutionPipeline.cs`

- Implements Core's `IToolExecutionPipeline` and owns the guarded invocation sequence described in section 12.
- `CreateLinkedTimeout(...)`: combines request cancellation with the tool/host timeout.
- `CheckBudget(...)`: enforces maximum calls, elapsed time, and output limits.
- `RecordOutcomeAsync(...)`: records safe audit details for success, failure, denial, timeout, and pending approval.

Approval-required outcomes must retain a usable approval ID. Define atomic approval consumption and completed idempotency-outcome lookup in the Core contracts before enabling writes. A logical operation ID distinguishes a retry from a later intentional repeat of the same tool arguments; hashing the arguments and conversation alone cannot make that distinction.

### `Tools/ToolArgumentValidator.cs`

- `Validate(descriptor, arguments)`: validates required fields, types, ranges, unknown properties, and input size.
- `Canonicalize(arguments)`: creates deterministic argument representation for approval/idempotency hashing.
- Semantic business validation still belongs in plugin services.

Reject duplicate JSON property names. Support the generated schema forms, including nullable unions and references, or fail closed on unsupported forms during catalog validation; silently ignoring a schema keyword does not establish argument validity.

### `Tools/ToolResultSanitizer.cs`

- `Sanitize(result, context)`: removes prohibited fields and unsafe exception details.
- `ApplySizeLimit(result)`: truncates safely or returns a continuation token.
- `MarkUntrustedContent(...)`: keeps external data clearly separated from trusted instructions.

Measure the entire serialized result envelope, including error code, continuation token, and any truncation notice. The fallback must also fit the configured limit. Redaction by property-name fragments alone cannot remove secrets embedded in arbitrary text; plugin contracts must return deliberately safe fields.

### `Conversations/ConversationService.cs`

- `LoadOrCreateAsync(...)`: checks ownership and retrieves session state.
- `SaveAsync(...)`: saves with optimistic concurrency and a schema version.
- `TryAcquireTurnLeaseAsync(...)`: acquires a distributed lease before loading an existing conversation version, preventing concurrent turns from executing side effects against stale session state.
- `LoadHistoryPageAsync(...)`: returns older persisted transcript entries only after the conversation ownership boundary is checked.
- `AppendTurnAsync(...)`: persists the user message and ordered typed runtime output atomically with the updated framework session. It accepts completed turns with no answer text when they contain other supported content or structured approval outcomes.
- `CompactHistoryAsync(...)`: creates or refreshes a bounded rolling summary when older messages no longer fit in the active prompt budget. It does not discard the full transcript before the configured retention policy permits it.

Allocate sequence numbers from a monotonic `NextMessageSequence`, independently of retained `MessageCount`. Persist a turn ID so context selection can keep each user request and its associated tool/assistant output together. Interrupted turns retain recoverable execution evidence without being presented as completed assistant answers.

### `Conversations/ConversationContextWindowBuilder.cs`

- `Build(...)`: includes the bounded rolling summary and a contiguous suffix of complete recent turns that fits the prompt budget after reserving instructions, selected tool schemas, and provider message-format overhead.
- Counts the current user message even before it is persisted. Reject a single message that alone exceeds the active prompt budget.
- Never sends the full persisted transcript merely because a provider advertises a very large context window. Preserve the full transcript for later user-authorized loading and only send the selected context window to the model.

The complete input budget includes instructions, selected function schemas, summary, history, current user content, and protocol overhead. Rebound the history after routing establishes the selected schemas. A contiguous suffix of individual messages can still start with an orphan tool result or assistant answer; retain complete turn/call groups. Summary text remains untrusted conversation data.

### `Conversations/SessionSerializer.cs`

- `Serialize(session)`: persists framework session state through supported serialization facilities.
- `Deserialize(payload, schemaVersion)`: restores compatible state or rejects unsupported versions.
- `ValidateSize(payload)`: enforces storage limits.

### `Options/AgentOptions.cs`

Defines host policy: maximum tool calls, maximum turn duration, maximum output bytes, and conversation retention settings. Values are configuration defaults, not framework guarantees.

### `Options/ConversationContextOptions.cs`

Defines a `MaxPromptTokens` default of **128000**, `ReservedOutputTokens`, persisted-transcript retention limit, and maximum history API page size. Startup validates that `MaxPromptTokens + ReservedOutputTokens` fits within the capability declared and verified for the selected provider/model.

Use checked or widened arithmetic for capacity validation. Send the reserved output limit through the runtime to the provider, accounting for provider-specific reasoning/output token semantics. Configuration values override C# defaults; changing `AgentOptions` alone does not change values explicitly set in `appsettings.json`.

### Tokenizer integration

Core's `ITextTokenCounter` is implemented with the tokenizer verified for the configured model. AgentFramework does not estimate token counts from characters. The same counter is used for active-context selection and persisted message metadata.

### `Prompts/XrmAssistantInstructions.md`

Defines scope, safe tool usage, handling of ambiguity, explicit environment boundaries, and how to explain pending approval or incomplete results. Instructions complement server-side controls; they do not replace them.

### `DependencyInjection.cs`

- `AddXrmAgentFramework(services, configuration)`: registers orchestration, adapters, validators, and conversation services.

### 7.1 Implementation review through section 7 — 30 October 2026

**Current status note, 3 November 2026:** The dated table and findings below describe the earlier snapshot. The router and a static approved-plugin registry are implemented; the production catalog is empty. Typed conversation contracts, a shared deadline, extractive summaries, a per-request budget gate and a development-only SQLite store with fenced crash recovery have local tests. The concrete runtime and tokenizer, real provider budget enforcement, production distributed storage and other section 7 gaps remain unfinished. See `XrmAgent_Review_and_Implementation_Plan.md`, `docs/conversation-and-registry.md`, `docs/tool-schema.md` and `docs/api-contract.md` for current behavior and limitations.

**Assessment at review:** The Core boundaries and orchestration scaffolding are established, but sections 1–7 are not a completed runnable vertical slice. This snapshot precedes the section 8 implementation recorded below. The response-content contracts above are proposed corrections from this review; the current code still has the three-role, text-only transcript model.

| Sections | Status at review |
|---|---|
| 1–2 | Ownership and project separation follow the proposed direction; the real agent execution path is pending. |
| 3–4 | Projects exist, but Router and Registry lack Core project references. Shared SDK/build/package files are pending. |
| 5 | Most ports and DTOs exist. Typed response content, call correlation, durable turn status, and write-recovery contracts need completion. |
| 6 | Authenticated endpoint scaffolding exists. `Program.cs` deliberately substitutes unavailable services with throwing 503 registrations while later layers are unfinished. |
| 7 | Routing coordination, guarded application callables, serializer, and context-window selection exist. The concrete Agent Framework runtime, `AIFunction` conversion, maintained prompt loading, and history compaction are pending. |

Prioritized findings and required follow-up:

| Priority | Finding and evidence | Required correction |
|---|---|---|
| High | **Missing response-content model.** `ConversationMessageRole.cs`, `AssistantRuntimeResult.cs`, and `AssistantRuntimeEvent.cs` cannot represent thinking summaries, refusals, or typed/media output. `ConversationService.cs:111` rejects empty answer text, so an otherwise valid approval-only or media-only completion cannot be saved. | Implement section 5.6.1 throughout runtime, streaming, persistence, and API projections; allow completed non-text outcomes. |
| High | **API build fails.** `XrmAgent.Router.csproj` and `XrmAgent.Registry.csproj` contain no Core reference although their classes implement Core interfaces. | Add the dependency edges required by section 4, then rebuild the API. This is a composition/build prerequisite even while sections 8–9 remain stubs. |
| High | **Legacy configuration can serialize credentials.** `XrmAgent.Core/Models/EnvConfig.cs:45` serializes the complete object, including `SecretKey` and the public decrypted `AIConfig`/`CRMConfig` getters. | Use a dedicated persisted configuration DTO and external secret references. Exclude decrypted configuration and key material from serialization; isolate legacy file/crypto helpers from provider-neutral Core contracts. |
| High | **128K budget does not cover the actual prompt.** `ConversationContextWindowBuilder.cs` counts only summary/history/current-message content; instructions, function schemas, framing, and subsequent tool output are omitted. The runtime request has no prompt/output token-limit fields. | Bound complete provider requests and propagate output limits as specified above; ensure opaque session restoration does not reintroduce omitted history. |
| High | **Turn duration is advisory.** `XrmAssistantService.cs` passes `MaximumTurnDuration` to an unimplemented runtime without enforcing a linked turn deadline. The pipeline starts a fresh tool timeout rather than bounding it by the remaining turn duration. | Enforce a shared deadline and propagate remaining time to model calls, tools, preparation, and bounded cleanup. |
| High | **Streaming completion and recovery are incomplete.** `XrmAssistantService.cs:121` saves accumulated deltas in preference to the canonical completed answer, which may lose a final correction. Interrupted streams have no persisted turn status despite tools possibly having executed. `ExceptionHandlingMiddleware.cs:29` cannot handle failures after headers start. | Persist the canonical typed final result, provide terminal SSE errors where possible, and retain interrupted-turn status and durable execution evidence. |
| High | **Streaming approval output exposes internal fields.** `ChatEndpoints.cs:79` serializes `AssistantStreamEvent.Approval` as a raw Core `ApprovalRequest`; normal chat correctly projects a public approval DTO. Pipeline approval outcomes also discard the returned approval ID. | Use one public approval projection for both paths and retain the approval reference in tool/runtime outcomes. |
| High | **Unsupported JSON Schema can bypass validation.** `ToolArgumentValidator.cs:59` checks `type` only when it is a string, so a nullable type array is ignored; `anyOf`/references are also unhandled. Duplicate property names are not rejected before canonical hashing. | Support the declared schema subset explicitly or reject unsupported schemas, and reject duplicate argument keys before approval/idempotency decisions. |
| Medium | **Result byte limit is not strict.** `ToolResultSanitizer.cs:42` measures only `Data`, returns an unchecked fixed-size truncation notice, and skips size checks entirely for results without data. The existing 10-byte-limit test accepts a notice larger than the limit. | Bound the entire serialized envelope and its fallback; replace that test's expectation with a real size guarantee. |
| Medium | **Write replay and approval consumption contracts are incomplete.** The pipeline checks an approval snapshot without an explicit atomic consumption contract. `IIdempotencyStore` offers no completed-outcome lookup; identical arguments in the same conversation always generate the same key and yield `idempotency_conflict`. | Specify atomic owner/environment/hash/expiry-bound approval consumption and stable logical operation IDs with completed-result replay before enabling writes. |
| Medium | **Retention and context grouping need completion.** `ConversationService.cs` derives sequences from `MessageCount`, copies the old rolling summary unchanged, and has no compaction method. The window builder can retain a suffix beginning with a tool or assistant entry without its initiating user turn. | Separate monotonic sequence allocation from retained counts, refresh summaries with provenance, and select complete turn/call groups. |
| Medium | **Configuration and prompt files are not fully connected.** History endpoints hard-code page limits; `PluginHints` never reach routing; `AgentFactory` uses a hard-coded prompt instead of the maintained Markdown instructions. Explicit settings still override the edited `AgentOptions` defaults. | Wire the documented settings and prompt source into execution; either consume hints as untrusted preferences or document their absence before exposing them to callers. |
| Medium | **Legacy AES key validation is inconsistent.** `XrmAgent.Core/Utils.cs:22,50` validates Base64 character length as if it were decoded byte length. A Base64-encoded 32-byte AES key has 44 characters and is rejected. | Decode and validate the actual key bytes; prefer an established authenticated secret-storage mechanism rather than extending these helpers. |

**Verification performed:** `dotnet build XrmAgent.Api/XrmAgent.Api.csproj --no-restore --verbosity minimal` failed with 11 Router/Registry reference errors and 6 existing nullable configuration warnings. `dotnet test Tests/XrmAgent.AgentFramework.Tests/XrmAgent.AgentFramework.Tests.csproj --no-restore --verbosity minimal` passed all 7 existing tests. Those tests cover basic context selection, a simple argument schema, and property-name redaction; they do not establish runtime execution, typed response round-tripping, streaming recovery, approval consumption, or idempotent replay. The remaining findings are based on source inspection; no provider or Dataverse calls were run.

## 8. Router files and functions

### `ToolRouter.cs`

- `SelectAsync(...)`: obtains metadata, applies enabled categories, rechecks caller/environment authorization for every eligible tool, scores candidates, applies selection limits, and returns the selection. Authorization service failures propagate instead of creating a fallback.
- `BuildFallbackSelection(...)`: selects a small authorized read-only set when confidence is low. Approval-requiring reads are also excluded. An empty fallback causes `AgentFactory` to request clarification before an operation.
- `IncludeConversationDependencies(...)`: retains relevant tools for follow-up requests without preserving tools the caller can no longer use.

### `PluginScorer.cs`

- `Score(message, plugin, previousToolNames, pluginHints)`: uses descriptions, categories, tags, exact plugin-ID hints, and authorized prior context belonging to that plugin.
- `NormalizeTerms(message)`: handles synonyms such as table/entity and column/attribute.
- `ScoreTool(...)` / `ScoreActions(...)`: use public tool names/descriptions to choose relevant functions within matched plugins. Actions affect ordering separately; an action without a subject or explicit hint cannot establish normal routing confidence.
- `IsFollowUpMessage(...)`: recognizes explicit conversation references and subject-free continuation commands. Previous tools do not carry into an unrelated new topic, and weak follow-up context never re-enables a write function.
- Initial scoring is deterministic. Semantic retrieval is an optional later enhancement evaluated against a labeled dataset.

### `ToolSelectionPolicy.cs`

- `ApplyLimits(candidates, options, eligibleTools, maximumTools)`: bounds total tool count, estimated public function-definition bytes, plugin count, and per-plugin quotas. Multi-plugin selections give each matched plugin a chance before filling remaining capacity.
- `IncludeRequiredCompanions(...)`: resolves configured transitive read-only lookup dependencies from the authorized catalog. The parent and all missing companions form one atomic selection group; omit the parent if a lookup is missing, disabled, denied, or cannot fit the limits.
- `ExcludeUnsafeFallbacks(...)`: avoids enabling write tools merely because routing confidence is low.
- `EstimateSchemaBytes(...)`: measures UTF-8 bytes of the public function name, description, and argument schema. Selection accounting includes array brackets and commas. This is a schema-size estimate; the runtime still verifies provider framing and complete prompt token budgets.

### `Options/ToolRoutingOptions.cs`

Defines maximum selected tools, confidence thresholds, enabled categories, and optional per-plugin caps. Start with a measured configurable target, such as 15 tools, rather than treating that number as a provider limit.

### `DependencyInjection.cs`

- `AddXrmToolRouting(...)`: registers routing services and validates routing options.

### 8.1 Implemented routing behavior and configuration

**Status:** Section 8 is implemented. The API registers the real scoped `IToolRouter`; scorer and policy services are stateless singletons. Router and Registry now reference Core, resolving the project-reference build failure recorded in section 7.1. Registry, Infrastructure, and the provider runtime still require their respective implementations before complete chat execution is available.

Scoring normalizes casing, compound names, common plurals, and Dataverse synonyms. Distinct subject matches contribute 3 for plugin/tool-name terms, 2 for plugin tags/categories, and 1 for descriptions; each term contributes only its strongest match. Confidence is `evidence / (evidence + 2)`. An authorized exact plugin hint supplies a 0.9 preference; relevant authorized follow-up context supplies 0.6. Normal selection also requires tool-specific subject evidence or relevant follow-up context: a hint alone leads to a safe fallback. Tool-specific subject/action relevance breaks ties, followed by ordinal tool name. The shared phase 1 policy excludes writes from routing and rejects them again in the execution pipeline. These are initial deterministic heuristics, not authorization or provider guarantees.

| Setting | Default | Behavior |
|---|---|---|
| `MaxSelectedTools` | `15` | Global cap including all companion functions. |
| `MaxMessageLength` | `256000` | Maximum number of characters accepted for routing. |
| `MaxPluginHints` | `20` | Maximum number of untrusted plugin preferences. |
| `MaxPluginHintLength` | `100` | Maximum length of one plugin preference. |
| `MaxSelectedSchemaBytes` | `65536` | Maximum estimated UTF-8 bytes of the selected public definitions and enclosing array. |
| `MinimumConfidence` | `0.5` | Normal routing threshold; must be finite, greater than zero, and at most one. |
| `AllowMultiplePlugins` | `true` | Allows mixed-plugin groups and reserves representation before filling capacity. |
| `MaxToolsPerPlugin` | `null` | Optional additional cap for each plugin. |
| `PerPluginToolCaps` | `{}` | Additional caps keyed by case-insensitive plugin ID; the smallest applicable cap wins. |
| `EnabledCategories` | `[]` | Empty enables all. A declared tool category is authoritative; without one, all plugin categories must be enabled when filtering is active. Unclassified tools are excluded under a category restriction. |
| `MaxFallbackTools` | `3` | Fallback cap, also bounded by the global cap and all other limits. |
| `FallbackToolNames` | `[]` | Optional exact-name fallback allowlist, including any required companions. Empty permits all otherwise eligible safe reads. |
| `RequiredCompanions` | `{}` | Exact parent-tool-name mappings to read-only lookup names. Duplicate names and cycles fail configuration validation. |

`ToolRoutingCandidate` carries the authorized descriptor, confidence, within-plugin relevance, and safe internal reason. The router does not retain raw caller messages in diagnostics, cache caller permissions between turns, load DLLs, execute tools, or make model calls. Execution-time authorization remains mandatory in the guarded pipeline.

Companion mappings can be configured when the corresponding tools are present in the approved catalog, for example:

```json
{
  "ToolRouting": {
    "MaxSelectedTools": 15,
    "MaxSelectedSchemaBytes": 65536,
    "MinimumConfidence": 0.5,
    "AllowMultiplePlugins": true,
    "MaxFallbackTools": 3,
    "RequiredCompanions": {
      "security_compare_roles": ["security_get_roles"]
    }
  }
}
```

The production defaults are in `XrmAgent.Api/appsettings.json`. `Tests/XrmAgent.Router.Tests` exercises representative requests, multi-plugin coverage, tool/category permissions, hints, follow-ups, safe fallback, dependency groups, size/count quotas, deterministic ordering, cancellation, and DI configuration. These are local unit checks using test catalog/authorization implementations; provider and Dataverse interactions belong to later integration verification.

**Verification on 30 October 2026:** `dotnet build XrmAgent.slnx --no-restore --verbosity minimal` succeeded, including the API. `dotnet test XrmAgent.slnx --no-build --no-restore --verbosity minimal` passed **53 tests**: 45 Router tests and 8 AgentFramework tests, including the empty-fallback clarification case. Git whitespace checks, Markdown code fences, and JSON configuration/examples also passed validation.

## 9. Registry files and functions

### `PluginCatalogBuilder.cs`

- `Build(options)`: reads approved plugin locations, loads manifests, discovers methods, validates definitions, and creates an immutable catalog.
- `RegisterPluginServices(services, catalog)`: invokes plugin service registration before `builder.Build()`.
- `ValidateDependencies(catalog)`: checks required host/plugin contract compatibility.

### `ApprovedAssemblyLoader.cs`

- `LoadApprovedAssemblies(options)`: loads only configured assemblies from controlled deployment paths.
- `ValidateArtifact(path)`: validates path, configured identity/hash, and deployment policy before loading.
- Do not recursively load every DLL from an arbitrary writable folder.

### `PluginManifestReader.cs`

- `Read(path)`: deserializes the manifest.
- `Validate(manifest)`: checks required fields, supported contract version, identity, and entry point.

### `ToolDiscoveryService.cs`

- `Discover(assembly, plugin)`: finds explicitly attributed public methods on approved tool classes.
- `BuildDescriptor(method, plugin)`: derives argument metadata, implementation binding, and operation policy.
- `ValidateSignature(method)`: rejects unsupported parameter types, open generics, ambiguous overloads, and missing descriptions.

### `ToolDescriptorValidator.cs`

- `ValidateAll(descriptors)`: rejects duplicate names, invalid schemas, missing policies, and invalid timeout limits.
- `ValidateOperationPolicy(descriptor)`: checks write/approval requirements against host policy.

### `ToolRegistry.cs`

- `GetPlugins()`, `GetTools()`, `GetRequiredTool(name)`: immutable, thread-safe metadata lookup.
- Store descriptors and cached binding metadata, not request-scoped tool instances.

### `ReflectionToolInvoker.cs`

- `InvokeAsync(...)`: resolves the tool from the current DI scope, binds validated arguments, invokes the method, and normalizes supported return types.
- `BindArguments(...)`: injects cancellation separately and never accepts identity/environment context from model arguments.
- `UnwrapInvocationError(...)`: converts reflection exceptions into safe application errors while preserving internal diagnostics.
- Cache method bindings or compiled delegates at startup where useful; do not repeatedly scan assemblies per call.

### `Options/PluginCatalogOptions.cs`

Defines approved plugin IDs, assembly paths, manifest paths, expected hashes if used, and supported contract versions.

### `DependencyInjection.cs`

- `AddXrmPluginCatalog(services, catalog)`: registers immutable catalog/registry services and the scoped invoker.

## 10. Infrastructure files and functions

### 10.1 AI integration

**`AI/ChatClientFactory.cs`**

- `Create(options)`: selects the configured provider builder and returns `IChatClient`.
- `ValidateConfiguration(options)`: validates endpoint, model/deployment, credential mode, and allowed provider settings.

**`AI/OpenAICompatibleClientBuilder.cs`**

- `Build(options)`: constructs the chosen OpenAI SDK client with an approved custom endpoint and adapts it to `IChatClient`.
- `ConfigureTransport(...)`: applies supported transport settings and bounded network timeouts.
- Do not let callers supply arbitrary provider URLs or credentials.

**`AI/AzureOpenAIClientBuilder.cs`**

- `Build(options)`: constructs the Azure OpenAI-backed client with the configured deployment and credential.
- Keep provider-specific SDK types out of Core and plugins.

**`AI/ModelCapabilityValidator.cs`**

- `ValidateConfiguredCapabilities(options)`: checks that required features are declared.
- `ProbeAsync(cancellationToken)`: optional controlled smoke test for tool calling/streaming against a test-safe function. Avoid a billable probe on every health request.

**`AI/AiProviderOptions.cs`**

Fields: provider, endpoint, model/deployment, credential reference, request timeout, required capabilities. Store secret references, not secrets, in committed configuration.

The framework's documented model-client abstraction supports separating provider construction from agent behavior. [S2]

### 10.2 Dataverse integration

**`Dataverse/EnvironmentResolver.cs`**

- `ResolveAsync(environmentId, context, cancellationToken)`: maps an authorized logical environment ID to trusted connection settings.
- `EnsureAllowed(...)`: rejects environments outside the caller's boundary.

**`Dataverse/DataverseConnectionFactory.cs`**

- `CreateAsync(environment, context, cancellationToken)`: obtains a correctly authenticated connection.
- `GetCredentialAsync(...)`: resolves the approved delegated/application credential strategy.
- Connection reuse must respect tenant, environment, identity, and SDK thread-safety behavior.

**`Dataverse/DataverseGateway.cs`**

- `QueryAsync(...)`: translates approved query DTOs into SDK operations with bounded paging.
- `ExecuteAsync(...)`: maps supported command DTOs to SDK requests.
- `MapResponse(...)`: returns Core DTOs rather than leaking SDK objects.
- Use an explicit supported-operation map, not arbitrary reflection over SDK request types.

**`Dataverse/DataverseOptions.cs`**

Defines environment mappings, credential references, paging limits, and connection policy.

### 10.3 Security and persistence

- `Security/ToolAuthorizationService.AuthorizeAsync(...)`: enforces application policy and environment access. Application-level entitlement does not replace Dataverse privilege enforcement.
- `Security/ApprovalService.RequireApprovalAsync(...)`: creates or verifies a bound approval; consumes approved operations atomically.
- `Persistence/ConversationStore.LoadAsync/SaveAsync(...)`: persists encrypted, owner-scoped session state with concurrency checks.
- `Persistence/ApprovalStore.CreateAsync/DecideAsync/TryConsumeAsync(...)`: stores decisions with expiry and one-time consumption.
- `Persistence/IdempotencyStore.TryBeginAsync/CompleteAsync/GetAsync(...)`: coordinates write replay across multiple API instances.
- `Telemetry/AuditWriter.WriteAsync(...)`: records tool, plugin version, caller/environment identifiers, duration, approval reference, outcome, and correlation ID without logging raw sensitive arguments.
- `Telemetry/TelemetrySetup.AddXrmTelemetry(...)`: registers traces, metrics, and safe logging.
- `DependencyInjection.AddXrmInfrastructure(...)`: registers provider clients, gateway, stores, authorization, and telemetry.

## 11. Plugin structure and implementation

### 11.1 Example Security plugin

```text
XrmAgent.Plugins.Security/
|-- XrmAgent.Plugins.Security.csproj
|-- SecurityPlugin.cs
|-- Manifest/plugin.json
|-- Tools/
|   |-- GetUsersTool.cs
|   |-- GetRolesTool.cs
|   |-- GetTeamsTool.cs
|   |-- GetBusinessUnitsTool.cs
|   |-- CompareRolesTool.cs
|   `-- AnalyzePrivilegesTool.cs
|-- Services/
|   |-- SecurityQueryService.cs
|   `-- RoleComparisonService.cs
|-- Models/
|   |-- UserSummary.cs
|   |-- RoleSummary.cs
|   |-- TeamSummary.cs
|   |-- BusinessUnitSummary.cs
|   |-- RoleComparisonResult.cs
|   `-- PrivilegeAnalysisResult.cs
`-- Validation/SecurityInputValidator.cs
```

### 11.2 Plugin registration

**`SecurityPlugin.cs`**

- `Describe()`: returns ID `security`, version, category, description, and tags.
- `RegisterServices(services)`: registers query/comparison services and all six tool classes with appropriate scoped/transient lifetimes.
- Do not register a mutable authenticated Dataverse connection as a global singleton.

### 11.3 Manifest example

```json
{
  "id": "security",
  "name": "Security Tools",
  "version": "1.0.0",
  "contractVersion": "1",
  "assembly": "XrmAgent.Plugins.Security.dll",
  "entryPoint": "XrmAgent.Plugins.Security.SecurityPlugin",
  "description": "Read and compare Dataverse users, roles, teams and privileges.",
  "categories": ["Security"],
  "tags": ["roles", "users", "teams", "privileges"]
}
```

The manifest is an application deployment contract. It is not a Microsoft Agent Framework manifest. Discover tool names from attributed methods and verify them during startup rather than maintaining a second manual tool list.

### 11.4 Tool functions

**`Tools/GetUsersTool.cs`**

```csharp
Task<ToolResult> ExecuteAsync(
    string? search,
    int pageSize,
    string? continuationToken,
    CancellationToken cancellationToken);
```

Returns a bounded page of user summaries. Validates search length/page size and calls `SecurityQueryService.GetUsersAsync`. Does not return credentials or unrestricted user attributes.

**`Tools/GetRolesTool.cs`**

```csharp
Task<ToolResult> ExecuteAsync(
    string? nameFilter,
    Guid? businessUnitId,
    int pageSize,
    string? continuationToken,
    CancellationToken cancellationToken);
```

Returns matching role summaries. The business unit is a query filter, not a substitute for authorization.

**`Tools/GetTeamsTool.cs`**

- `ExecuteAsync(nameFilter, pageSize, continuationToken, cancellationToken)`: returns bounded team summaries through the query service.

**`Tools/GetBusinessUnitsTool.cs`**

- `ExecuteAsync(nameFilter, pageSize, continuationToken, cancellationToken)`: returns business unit summaries needed for follow-up role queries.

**`Tools/CompareRolesTool.cs`**

- `ExecuteAsync(leftRoleId, rightRoleId, cancellationToken)`: retrieves both privilege sets and returns added, removed, and depth-changed privileges.
- Does not change either role.

**`Tools/AnalyzePrivilegesTool.cs`**

- `ExecuteAsync(roleId, cancellationToken)`: returns descriptive privilege coverage and configured findings, with evidence.
- Must distinguish a rule-based observation from a definitive security conclusion.

### 11.5 Plugin service functions

**`Services/SecurityQueryService.cs`**

- `GetUsersAsync(...)`: builds a supported user query and maps results to `UserSummary`.
- `GetRolesAsync(...)`: builds a role query with optional business-unit filter.
- `GetTeamsAsync(...)`: returns team summaries.
- `GetBusinessUnitsAsync(...)`: returns business unit summaries.
- `GetRolePrivilegesAsync(roleId, cancellationToken)`: retrieves the privilege data required for comparison.

**`Services/RoleComparisonService.cs`**

- `Compare(left, right)`: deterministic set/depth comparison without model involvement.
- `Analyze(privileges, rules)`: applies configured, versioned analysis rules.

**`Validation/SecurityInputValidator.cs`**

- `ValidatePageSize(value)`: enforces the plugin/host maximum.
- `ValidateSearch(value)`: checks length and supported filter semantics.
- `ValidateRolePair(leftId, rightId)`: rejects empty IDs and invalid comparisons.

### 11.6 Example method metadata

The following illustrates custom metadata and the supported standard description pattern, not a complete tool implementation:

```csharp
[AgentTool(
    Name = "security_get_roles",
    Category = "Security",
    Description = "List Dataverse security roles by name or business unit.",
    RequiredPolicy = "Security.Read",
    OperationKind = ToolOperationKind.Read,
    RequiresApproval = false)]
[Description("List security role summaries. Does not modify roles.")]
public Task<ToolResult> ExecuteAsync(
    [Description("Optional role-name filter.")] string? nameFilter,
    Guid? businessUnitId,
    int pageSize,
    string? continuationToken,
    CancellationToken cancellationToken)
{
    // Validate input, call the plugin service, return a bounded result.
    throw new NotImplementedException();
}
```

`AgentTool` is custom. `DescriptionAttribute` and `AIFunctionFactory.Create` are the documented method-to-tool metadata approach. [S1]

### 11.7 Other initial plugins

| Plugin | Initial files/functions | Responsibility |
|---|---|---|
| Metadata | `GetTablesTool.ExecuteAsync`, `GetColumnsTool.ExecuteAsync`, `CompareMetadataTool.ExecuteAsync` | Read bounded metadata and compare authorized environments. |
| Solutions | `GetSolutionsTool.ExecuteAsync`, `GetSolutionComponentsTool.ExecuteAsync`, `CompareSolutionsTool.ExecuteAsync` | Inspect solution summaries and component differences. |
| FetchXml | `ValidateFetchXmlTool.ExecuteAsync`, `ExecuteFetchXmlTool.ExecuteAsync` | Validate supported XML and run bounded, authorized read queries. |

Start read-only. Add write operations only after approval, idempotency, auditing, and recovery behavior are implemented and tested.

## 12. Tool invocation pipeline

Every entry point, including optional direct API execution, must follow this sequence:

1. Resolve the exact tool name from the immutable registry.
2. Verify the tool was exposed for this run, unless an explicitly authorized direct-execution policy applies.
3. Validate and canonicalize arguments against the tool schema.
4. Load trusted caller, tenant, and environment context.
5. Recheck authorization immediately before execution.
6. Check run budget, concurrency limits, and cancellation.
7. Obtain or validate approval if required.
8. Atomically reserve idempotency state for write operations.
9. Resolve the tool in the current dependency-injection scope.
10. Invoke through `IToolInvoker` with a linked timeout token.
11. Sanitize and bound the result.
12. Persist the operation outcome and write the audit event.
13. Return structured output to the framework for the next model step.

Suggested result statuses: `Success`, `ValidationFailed`, `Forbidden`, `ApprovalRequired`, `TimedOut`, `Failed`, and `OutcomeUnknown`.

A timeout does not prove that a remote write did not happen. Mark uncertain writes as `OutcomeUnknown` and reconcile before retrying. Do not automatically replay non-idempotent operations.

## 13. Startup and request execution flows

### 13.1 Startup

```text
Load configuration
 -> Validate host/provider options
 -> Read approved plugin deployment catalog
 -> Load and validate approved assemblies/manifests
 -> Discover attributed methods
 -> Reject duplicate IDs/names and unsupported schemas
 -> Register plugin services
 -> Register immutable catalog, router, invoker and pipeline
 -> Register provider-backed IChatClient and stores
 -> Build host
 -> Validate service resolution and readiness
 -> Accept requests
```

For version 1, use project/package references and a controlled deployment catalog. A later external plugin loader can use the same contracts, but requires dependency-resolution and compatibility testing.

### 13.2 Read-only request

Example: “Compare the privileges of these two security roles.”

1. API authenticates the caller and resolves the approved environment.
2. Conversation service loads the caller-owned session.
3. Router selects authorized Security tools, including role lookup and comparison.
4. Agent factory creates function adapters and the agent.
5. The framework sends instructions, conversation context, and selected schemas through `IChatClient`.
6. The model requests role lookup if IDs are missing.
7. The pipeline validates, authorizes, invokes, and audits each call.
8. The model requests role comparison using resolved IDs.
9. The plugin computes the comparison deterministically.
10. The agent explains the returned differences; the service persists session state.

### 13.3 Approval-required request

1. The model requests an operation marked as requiring approval.
2. The pipeline creates a pending request bound to caller, environment, tool, and canonical arguments.
3. No write is executed while approval is pending.
4. The UI displays the operation summary and obtains a structured decision.
5. A later execution validates expiry, ownership, unchanged arguments, and current authorization.
6. The pipeline atomically consumes approval and reserves idempotency state before invoking.
7. Audit records connect the decision and execution.

### 13.4 Multi-category request

For “Compare solution components and inspect their table metadata,” routing may select Solutions and Metadata together. Avoid forcing every request into exactly one plugin. If the request changes category on a later turn, reroute before that turn.

Version 1 selects a bounded tool set at turn start. Mid-turn discovery/reconfiguration is a separate feature, not an assumed framework capability.

## 14. Configuration and dependency injection

### 14.1 Example non-secret configuration

```json
{
  "AI": {
    "Provider": "OpenAICompatible",
    "Endpoint": "https://your-approved-model-endpoint.example/v1",
    "Model": "your-tool-capable-model",
    "ModelContextWindowTokens": 1000000,
    "CredentialReference": "configured-secret-reference",
    "RequestTimeoutSeconds": 60,
    "RequireToolCalling": true,
    "RequireStreaming": false
  },
  "Agent": {
    "MaxToolCallsPerTurn": 12,
    "MaxTurnDurationSeconds": 120,
    "MaxToolResultBytes": 32768,
    "MaxPromptTokens": 128000,
    "ReservedOutputTokens": 16000,
    "MaxPersistedConversationTokens": 1000000,
    "MaxHistoryPageSize": 100
  },
  "ToolRouting": {
    "MaxSelectedTools": 15,
    "AllowMultiplePlugins": true
  },
  "Plugins": {
    "Enabled": ["security", "metadata", "solutions", "fetchxml"],
    "LoadMode": "ApprovedStartupCatalog"
  }
}
```

These are proposed application settings and illustrative defaults. Tune them using evaluation results, model limits, and operational requirements. They are not built-in Agent Framework option names.

### 14.2 Registration order

```csharp
// Application-level pseudocode, not framework API examples.
var catalog = PluginCatalogBuilder.Build(pluginOptions);

catalog.RegisterPluginServices(builder.Services);
builder.Services.AddXrmPluginCatalog(catalog);
builder.Services.AddXrmToolRouting(builder.Configuration);
builder.Services.AddXrmInfrastructure(builder.Configuration);
builder.Services.AddXrmAgentFramework(builder.Configuration);

var app = builder.Build();
```

The concrete builder/extension signatures should be finalized during implementation. The important constraint is that plugin services are registered before the host service provider is built.

### 14.3 Suggested lifetimes

| Component | Lifetime | Reason |
|---|---|---|
| Immutable registry/catalog | Singleton | Shared metadata, no caller state. |
| Stateless scorer/policy | Singleton | Pure selection logic. |
| Router | Scoped by default | May use caller-scoped authorization. |
| Assistant service and execution pipeline | Scoped | Per-request context and budgets. |
| Tool invoker and plugin tools | Scoped/transient | Avoid shared mutable caller state. |
| Provider client | According to SDK guidance | Reuse only when credentials/configuration and SDK thread safety permit. |
| Conversation/session | Per conversation turn | Never one global mutable chat session. |
| Store clients | According to library guidance | Must support multi-instance concurrency safely. |

## 15. Security, isolation, and operational controls

### Identity and environment boundaries

- Never accept a model-provided tenant ID, caller identity, credential, or connection string as trusted execution context.
- Resolve environment IDs against server-side authorization and configuration.
- Bind conversations, approvals, caches, and idempotency keys to tenant/caller/environment boundaries.
- Persist the full transcript separately from the active model context. Do not expose a session list, transcript page, rolling summary, or continuation token across caller, tenant, or environment boundaries.
- Treat token counts as tokenizer-specific metadata. Recalculate stored counts and summaries when changing models/tokenizers; do not reuse an old count as proof that a new provider context limit is respected.
- If application credentials are used, explicitly enforce caller entitlements; do not assume the connection automatically represents the caller's privileges.

### Plugin trust

- In-process plugins are trusted executable code with the host's privileges. A manifest, attribute, or assembly load context is not a security sandbox.
- Use controlled artifacts, code review, dependency scanning, and approved deployment paths.
- Run untrusted or third-party plugins out of process with a constrained protocol and separate credentials.

### Tool and model safety

- Validate all arguments server-side, including those produced by the model.
- Treat Dataverse text, documents, and tool results as untrusted data, not new instructions.
- Restrict fields, page sizes, query complexity, and result size.
- Keep approval checks in executable code, not only in the prompt.
- Do not expose generic unrestricted SQL, arbitrary HTTP, shell execution, or unrestricted Dataverse command dispatch as convenience tools.

### Reliability

- Propagate cancellation, but do not assume every downstream operation can be cancelled after submission.
- Retry transient reads only within bounded policies. Writes require explicit idempotency/reconciliation design.
- Use optimistic concurrency for conversations and atomic state transitions for approvals/idempotency.
- Apply retention, archival, and deletion policies to full transcripts independently of context-window compaction. A rolling summary reduces model input; it is not permission to silently delete history.
- Define audit persistence failure behavior before enabling writes. A deployment that requires durable audit evidence should fail closed before a write when that evidence cannot be secured.

### Observability

Measure routing selection, model latency, tool latency, failures, denials, pending approvals, output truncation, token usage where available, and per-plugin reliability. Do not log raw prompts/results by default. Apply retention and access controls to diagnostic data.

## 16. Testing strategy

### `XrmAgent.Core.Tests`

- Validate descriptor invariants and result contracts.
- Verify canonicalization and boundary identifiers.

### `XrmAgent.Registry.Tests`

- Discover only explicitly attributed methods.
- Reject duplicate plugin IDs/tool names.
- Reject unsupported signatures and malformed manifests.
- Confirm tool classes resolve from a scope.
- Verify metadata does not retain scoped instances.

### `XrmAgent.Router.Tests`

- Select correct plugins for representative requests.
- Support multi-plugin requests and follow-up turns.
- Exclude unauthorized tools and respect schema/count budgets.
- Avoid unsafe write-tool fallback on ambiguous input.

### `XrmAgent.AgentFramework.Tests`

- Verify adapters preserve each function's original schema.
- Verify all model-requested invocations enter the guarded pipeline.
- Use a fake `IChatClient` to request deterministic function calls without paid model requests.
- Test cancellation, call limits, pending approvals, result sanitization, and session ownership.
- Test that a 128K prompt budget selects a contiguous recent transcript suffix, counts the current message, excludes oversized messages, and validates provider capacity after output reservation.
- Test long transcript compaction, tokenizer changes, and concurrent append/save behavior without losing the full persisted history.

### `XrmAgent.Infrastructure.IntegrationTests`

- Validate each configured provider's tool-calling behavior against a safe test function.
- Verify streaming if enabled.
- Exercise Dataverse reads in a dedicated test environment.
- Test store concurrency, approval consumption, and idempotency across simulated host instances.

### `XrmAgent.Api.IntegrationTests`

- Reject unauthenticated access and cross-user conversation access.
- Enforce environment restrictions and input limits.
- Verify direct execution cannot bypass pipeline controls.
- Verify safe error responses and correlation IDs.

### Plugin tests

Test each plugin service independently of AI. Role comparison should have deterministic tests for equal sets, missing privileges, changed depth, and empty inputs.

### `XrmAgent.Evaluations`

Maintain a labeled request dataset with expected plugin/tool selections and expected behavior. Measure routing recall, incorrect tool calls, task completion, latency, token use, and permission leakage. Compare all-tools versus routed-tools configurations before claiming cost or accuracy improvements.

## 17. Adding a new plugin

1. Create `XrmAgent.Plugins.<Name>` and reference Core.
2. Add an `IPlugin` implementation and a versioned manifest.
3. Add business services with no agent/model dependency.
4. Add one class per function where that convention helps maintainability.
5. Attribute only the intended public execution method on each class.
6. Use typed parameters, descriptions, bounded results, and cancellation.
7. Declare read/write classification, policy, timeout, and approval requirements.
8. Register tool classes and services through `RegisterServices`.
9. Add the assembly to the approved deployment catalog.
10. Add unit tests, discovery tests, authorization tests, and routing evaluation cases.
11. Deploy and restart; verify startup validation and readiness.

Adding a plugin should not require modifying `XrmAssistantService`, `AgentFactory`, or provider builders. Routing metadata/configuration may need updating, and deployment must explicitly approve the new artifact.

## 18. Implementation roadmap

### Phase 1: Minimal vertical slice

- Implement Core descriptors and contracts.
- Create one approved Security plugin with `GetRolesTool`.
- Build startup discovery, immutable registry, and scoped invocation.
- Configure one tool-capable provider through `IChatClient`.
- Implement one authenticated chat endpoint and a read-only guarded pipeline.
- Prove the model can request the tool and receive a bounded result.

### Phase 2: Plugin scale and routing

- Add Metadata, Solutions, and FetchXml plugins.
- Add deterministic routing, schema/count budgets, and multi-turn context handling.
- Add registry validation, evaluation datasets, and provider compatibility tests.

### Phase 3: Production read-only platform

- Add durable conversation storage, distributed concurrency controls, audit storage, telemetry, and deployment artifact validation.
- Load-test representative plugin counts and tool schemas.
- Review identity/environment boundaries and prompt-injection handling.

### Phase 4: Controlled writes

- Add structured approvals, idempotency, uncertain-outcome reconciliation, and operational recovery procedures.
- Enable individual write tools only after their controls pass integration tests.

### Phase 5: Optional extensions

- Semantic tool retrieval if deterministic routing underperforms.
- Out-of-process plugin execution for stronger isolation.
- External plugin packaging/version management.
- Mid-turn tool discovery if justified by measured task requirements.

## 19. Acceptance criteria

The architecture is ready for initial production use when:

- All enabled plugins are approved and validated at startup.
- Duplicate tool names and unsupported schemas fail startup.
- Provider-specific SDK construction exists only in Infrastructure.AI.
- Agent orchestration uses `IChatClient` and framework function tools without a duplicate custom execution loop.
- Every tool invocation passes validation, authorization, budgeting, and auditing.
- Caller identity and environment cannot be overridden by model arguments.
- Conversation state and scoped tools are never shared across callers.
- Users can create a clean session, page through their own older sessions, and page through their own persisted transcript history.
- The active prompt is bounded to the configured 128K-token budget, reserves output capacity, and is validated against the selected model's verified context limit.
- Router decisions cannot bypass execution-time authorization.
- Tool results are bounded, paginated where appropriate, and sanitized.
- Provider tool-calling behavior is verified against the actual endpoint.
- Write operations remain disabled until approval, idempotency, and recovery controls are proven.
- A new approved plugin can be added without modifying agent orchestration code.

## 20. References

Framework-specific statements are grounded in the following Microsoft sources. The project decomposition, custom contracts, file names, policies, and rollout plan are architectural recommendations for this application, not a Microsoft-prescribed project template.

- **[S1] Microsoft Learn: Using function tools with an agent.** Documents C# method-to-tool conversion with `AIFunctionFactory.Create`, descriptions, and the fact that function-tool support depends on agent type. https://learn.microsoft.com/en-us/agent-framework/agents/tools/function-tools
- **[S2] Microsoft .NET Blog: Microsoft Agent Framework – Building Blocks for AI Part 3.** Describes the framework's relationship to `IChatClient` and agent execution. https://devblogs.microsoft.com/dotnet/microsoft-agent-framework-building-blocks-for-ai-part-3/

---

**Design summary:** One primary agent implementation, one routing service, one immutable registry, many approved plugin assemblies, typed function tools, and one guarded execution path. Infrastructure constructs the model client; AgentFramework orchestrates the conversation; plugins implement deterministic business operations.
