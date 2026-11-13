# XrmAgent review and manual implementation plan

Review date: 3 November 2026. Scope: the architecture from the beginning through section 8, with a development path for the remaining sections. The findings and tables below describe the historical review snapshot. Phases 0–3 added read-only guards, schema/result limits, safer configuration and HTTP/SSE projections. Phase 4 adds typed turns, linked deadlines, a fenced local SQLite store with a recovery journal, bounded extractive summaries and a provider request-budget gate. Its production exit still depends on a real provider adapter/tokenizer and a production distributed store. Phase 5 adds an explicitly approved static registry and scoped invoker; the production catalog is empty. See [the phase 4–5 guide](docs/conversation-and-registry.md) for details and remaining work.

The examples below are small teaching slices, not a complete patch. Examples introducing new types or methods are labelled as design sketches; adapt them to the pinned package APIs and add the tests described with each phase.

## 1. What is implemented?

| Architecture area | State at review | What that established |
| --- | --- | --- |
| 1–4: boundaries and projects | Project references and the basic layer separation exist. The root layout intentionally differs from the proposed `src/` layout. | The solution compiles; it does not yet run a usable agent. SDK and central package pinning are still proposed. |
| 5: Core contracts | Most ports, descriptors and context models exist. Descriptors snapshot their schemas, and caller context is separate from model arguments. | The boundary is a useful starting point, but transcript content, call correlation and write recovery are incomplete. |
| 6: API | Authentication, environment checks, routes and safe-error scaffolding exist. Direct tool execution is disabled. | The routes have a security shape, but most services deliberately throw `503`, and the HTTP behavior has no integration tests. |
| 7: Agent framework | Routing coordination, a guarded tool callable, a pipeline skeleton, session serialization and partial history budgeting exist. | There is no concrete framework runtime or provider integration; the prompt, token limits, streaming and recovery are incomplete. |
| 8: Router | Deterministic scoring, authorization filtering, fallback, limits, companion groups and dependency injection are implemented. | Useful unit coverage exists, but important selection and scale cases remain, including exposure of write tools during read requests. |
| 9 onward | The registry and infrastructure implementations are mostly empty, and the plugin projects are placeholders. | Do not treat a green build or health response as proof of operational readiness. |

The dated review in architecture section 7.1 is historical. In the current checkout the Router and Registry project references are present, the solution builds, and both assistant paths forward plugin hints. The other material gaps described there remain relevant.

## 2. Findings at the time of review, ordered by impact

The first group matters before exposing the application or enabling any writes. Some are dormant today because the real runtime and stores are not yet wired.

1. **There is no working vertical slice, and `/health` can be misleading.** [Program.cs](XrmAgent.Api/Program.cs#L36) registers throwing replacements for the registry, authorization, conversation store, runtime, tokenizer, invoker, audit and idempotency store. Its anonymous `/health` still returns healthy. The configured identity authority is also an example URL. Separate liveness from readiness and validate actual configuration and dependencies before serving traffic.
2. **Write tools can be selected for a read or weak follow-up.** [ToolRouter.cs](XrmAgent.Router/ToolRouter.cs#L75) gives every tool in a matched plugin the plugin's score; action relevance only breaks ties. A local probe with authorized `security_get_roles`, `security_compare_roles` and `security_assign_role` selected the write for both `List roles` and `Compare those roles`. This does not itself execute a write or bypass execution authorization, but it exposes an unnecessary function to the model and contradicts the weak-follow-up guarantee. The existing follow-up test covers only a subject-free phrase.
3. **A forgotten tool classification silently becomes a read.** [AgentToolAttribute.cs](XrmAgent.Core/Attributes/AgentToolAttribute.cs#L25) defaults to `Read` and does not require approval. A plugin author who omits classification on a mutating method could bypass a write gate that relies on this metadata. Require an explicit valid classification at discovery and review plugin code and credentials; metadata alone cannot prove a method has no side effects.
4. **Argument validation can accept invalid or ambiguous input.** [ToolArgumentValidator.cs](XrmAgent.AgentFramework/Tools/ToolArgumentValidator.cs#L59) skips a `type` array and ignores other unsupported schema keywords. A probe accepted `{"limit":"bad"}` against `{"type":["integer","null"]}` and accepted duplicate `limit` keys. Different consumers may interpret duplicate keys differently, undermining approval and idempotency binding. Unsupported `anyOf`, `$ref`, schema-valued `additionalProperties`, precision, and other schema forms also need an explicit policy.
5. **The result-size guarantee is false.** [ToolResultSanitizer.cs](XrmAgent.AgentFramework/Tools/ToolResultSanitizer.cs#L33) counts only `Data`, skips size checks when data is absent, and does not check its fallback. A probe with a 10-byte limit produced a 182-byte serialized result. Property-name filtering also cannot guarantee that free text contains no secrets.
6. **Actual prompt and time limits are not enforced end to end.** [ConversationContextWindowBuilder.cs](XrmAgent.AgentFramework/Conversations/ConversationContextWindowBuilder.cs#L47) excludes instructions, tool schemas, framing and subsequent tool results. [XrmAssistantService.cs](XrmAgent.AgentFramework/Agents/XrmAssistantService.cs#L38) forwards a duration but does not apply one shared deadline. [ConversationContextOptions.cs](XrmAgent.AgentFramework/Options/ConversationContextOptions.cs#L35) adds two `int` values unchecked; a probe showed that `int.MaxValue + 1` can make an impossible capacity pass validation.
7. **Streaming can leak internal approval metadata and lose the canonical final answer.** [ChatEndpoints.cs](XrmAgent.Api/Endpoints/ChatEndpoints.cs#L79) serializes the internal event including its raw `ApprovalRequest`. [XrmAssistantService.cs](XrmAgent.AgentFramework/Agents/XrmAssistantService.cs#L121) prefers accumulated fragments over the runtime's completed answer. After SSE headers have started, the general JSON exception middleware cannot supply a terminal SSE error. Events currently also lack call/message identities and use serialization defaults different from normal web responses.
8. **Write approval, replay and recovery are incomplete.** [ToolExecutionPipeline.cs](XrmAgent.AgentFramework/Tools/ToolExecutionPipeline.cs#L94) checks an approval snapshot without atomic consumption and drops the approval ID from its result. Its idempotency contract cannot replay a completed result; its generated key conflates intentional repetitions with retries. The pipeline catches `ToolExecutionException` as `Failed` even for a write whose downstream outcome could be unknown. It does not explicitly enforce the current turn's selected-tool allowlist. Keep all writes disabled until the complete phase 9 gate is met.
9. **Legacy configuration can expose secrets.** [EnvConfig.cs](XrmAgent.Core/Models/EnvConfig.cs#L43) serializes the key and public decrypted configuration getters. [Utils.cs](XrmAgent.Core/Utils.cs#L19) checks the Base64 text length as though it were the decoded AES key length. These are legacy helpers; do not build the provider credential design on them. Inspect existing generated files securely and rotate any credential known to have been exposed.
10. **Transcript state is not sufficient for reliable continuation.** [ConversationService.cs](XrmAgent.AgentFramework/Conversations/ConversationService.cs#L111) rejects an empty answer even when an approval or other typed result is valid. It derives sequences from retained message count, stores tool results without call IDs, has no persisted interruption status and does not compact a rolling summary. The context builder can select an orphaned assistant/tool message. Session state could also reintroduce omitted history unless the adapter establishes one source of history.
11. **Several API and operational details need explicit contracts.** History page limits are hard-coded at [ConversationEndpoints.cs](XrmAgent.Api/Endpoints/ConversationEndpoints.cs#L127); chat results lose tool names at [ChatResponse.cs](XrmAgent.Api/Contracts/ChatResponse.cs#L15). Missing/busy conversations currently map through generic exceptions rather than a specified `404`/`409`. Validate JWT issuer, audience, signing keys, required claims and HTTPS behavior for the chosen identity provider. Bound request bodies, hint counts and lengths, and continuation tokens. Treat the identity provider's environment and policy claims as trusted only when its issuance policy supports that assumption.

Other useful observations: authorization is rechecked during routing and again in the pipeline; companion groups are checked against authorized metadata and limits; the router does not execute tools; immutable snapshots and scoped services are a sound direction. These positives do not establish behavior of the unimplemented services.

## 3. Evidence and limits

Executed at the original review snapshot:

```text
dotnet build XrmAgent.slnx --no-restore --verbosity minimal
  Build succeeded; 6 nullable warnings in legacy AIConfig/CRMConfig.

dotnet test XrmAgent.slnx --no-build --no-restore --verbosity minimal
  45 router tests passed; 8 agent-framework tests passed.
```

A local console probe using the built assemblies reproduced the routing, nullable-schema, duplicate-key, result-size and overflow cases in findings 2 and 4–6. It used a fake all-authorized catalog and did not contact any provider or Dataverse. The existing suite has no registry, API, provider, Dataverse, persistence, or end-to-end test project. Source inspection identifies the remaining issues; neither the unit tests nor the probes prove production security or behavior under real network and storage failures.

## 4. Development order and checkpoints

Work in small commits. Each phase lists a deliverable, suggested files, and a testable exit condition. Phases 0–4 repair or complete sections 1–8; phase 5 starts section 9; later phases provide a usable read-only slice and then controlled writes. A temporary in-memory store or fake gateway is useful in tests, but must not be presented as production persistence.

### Phase 0 — Establish a reproducible baseline

**Goal:** make it easy to tell which behavior is implemented and reproduce regressions.

**Implementation status:** SDK 10.0.401 is recorded in `global.json`; `README.md` documents setup and package-version policy; `docs/api-contract.md` records the HTTP/SSE contract. All four previously identified boundary regressions are active, including the phase 4 token-capacity case. The routing regression is active and passing. A Registry test project now covers discovery and invocation.

1. Record the SDK version in `global.json` after selecting the team's installed/supported version. Pin related packages consistently; review whether central package management is useful. Add a short `README` with setup, configuration and commands.
2. Create focused Core, Registry and API test projects as needed. Keep the existing Router and AgentFramework tests. Preserve the architecture's dated review as historical, but add a current status note for the fixed references and hint forwarding.
3. Capture the five reproduced cases as failing regression tests before fixing them. Do not commit secrets, test tokens, provider keys, or a writable production endpoint.
4. Define the public HTTP/SSE contract before changing it: payload casing, status and event names, approval projection, pagination, errors and backwards compatibility. An OpenAPI document is useful for HTTP shapes; a local runnable collection is useful if it adds reusable endpoint assertions. Include the SSE event contract in prose/examples because an OpenAPI schema alone does not fully specify a stream.

Baseline commands:

```powershell
dotnet build XrmAgent.slnx --no-restore --verbosity minimal
dotnet test XrmAgent.slnx --no-build --no-restore --verbosity minimal
```

**Exit:** a clean build and the existing tests pass; new regression tests demonstrate the known defects until their respective fixes land. Keep liveness and readiness separate in the contract.

### Phase 1 — Make routing safe and measurable

**Files:** `ToolRouter`, `PluginScorer`, `ToolRoutingOptions`, `ToolSelectionPolicy`, `ToolExecutionPipeline`, Router tests.

**Implementation status:** the shared `ToolOperationPolicy` permits only reads; neither configuration nor catalog metadata can enable writes. The attribute defaults to `Unspecified`, and descriptors reject unspecified or unknown operation kinds. Normal routing needs tool-level evidence or relevant follow-up context; a hint alone uses a safe fallback. The labelled dataset, local latency measurement, bounds and independent pipeline tests are implemented. As always, reviewed plugin code and correctly scoped credentials are still required because metadata cannot prove that a method is read-only.

**Verification at phase 1:** the solution built and 83 tests passed, with four later-phase regressions skipped. The local 15-case routing dataset produced 14/14 labelled expected-tool matches, zero wrong-plugin selections on labelled cases, and zero write selections. In one local run with 20 synthetic plugins and 200 tools, 30 samples after five warmups measured p50 2.95 ms and p95 5.57 ms. The measurements use in-memory authorization and are not production latency guarantees. Later in-memory HTTP tests cover authentication and public projections with fake services; they do not contact external services.

1. Add a host-wide, default-off write feature gate enforced independently by the pipeline. Mirror the same policy in routing so disabled writes are not exposed at all. Apply it to direct administrative paths too if those are introduced. Configuration and the registry must not be able to opt out of the pipeline gate.
2. Separate plugin relevance from tool-level evidence. For reads, use matching subjects and actions to order a small relevant set; for future writes, require explicit write intent and tool-specific relevance. A hint is a preference, not evidence of permission or intent. Follow-up context must not revive an unrelated write. These heuristics improve selection; they are not a security boundary or a substitute for approval.
3. Keep authorization filtering before ranking and execution-time authorization afterward. For ambiguous requests, retain only the bounded, authorized, non-approval read fallback; clarify when none fits. Keep companion groups atomic under count, category and schema limits.
4. Add a labelled dataset with ordinary, ambiguous, negative, multi-plugin, synonym, follow-up and revoked-permission cases. Measure relevant-tool recall, unnecessary write exposure and wrong-plugin selection; tune with actual examples rather than one test sentence. Bound message and hint sizes and measure routing latency with 20 plugins and 200 tools.

The implemented gate runs after resolving the descriptor. It uses the same non-configurable policy as the router; enabling writes requires future code changes and the phase 9 safeguards:

```csharp
// In ToolExecutionPipeline.ExecuteAsync, after GetRequiredTool(...).
if (!ToolOperationPolicy.IsAllowed(tool.OperationKind))
{
    return await RecordOutcomeAsync(
        invocation,
        new ToolResult(ToolResultStatus.Forbidden, errorCode: "writes_disabled"),
        context,
        cancellationToken);
}
```

Add regressions for `List roles`, `Compare those roles`, an explicit hint with an ambiguous message, `Assign a role` while writes are disabled, and revoked authorization. Include parent/companion missing, denied, cross-plugin, oversized and quota-constrained cases. Verify the pipeline gate with a direct invocation so routing cannot accidentally become the enforcement point.

**Exit:** no write is selected or invoked under the default policy; documented relevance cases are evaluated; authorized reads and all existing routing limits still work.

### Phase 2 — Validate arguments and bound results

**Files:** `ToolArgumentValidator`, future `ToolDescriptorValidator`, `ToolResultSanitizer`, `AgentOptions`, AgentFramework and Registry tests.

**Implementation status:** `ToolSchema` validates a closed, documented subset at descriptor creation and execution; raw malformed calls are budgeted and rejected. Results are bounded as complete public JSON envelopes. See `docs/tool-schema.md` for supported keywords, limits and canonicalization semantics. Discovery and the concrete provider adapter do not exist yet and must use this contract when implemented.

1. Choose a pinned JSON Schema validator or define and enforce a deliberately small supported schema dialect. The same dialect must be generated at discovery, validated at startup and applied to each call. Either support nullable unions and references correctly, or reject them at catalog build; never silently ignore validation keywords. Specify unknown-property behavior explicitly.
2. Reject duplicate object keys recursively before validation and before any canonical hash is made. Check depth and input size; test arrays, nested duplicates, escaping, Unicode and large numeric boundaries. Canonicalization must use a documented, consistent representation; do not assume sorting properties alone resolves numeric or Unicode equivalence.
3. Validate host limits at startup. Serialize the **public result envelope** with the same JSON settings used on the wire, and enforce the limit on that entire output. Set a minimum allowed limit large enough for a minimal valid fallback, or fail startup. Constrain error codes and continuation-token length too. Use explicitly safe plugin result DTOs; property-name redaction is only defense in depth.
4. Reserve the per-turn budget for attempted calls, including invalid argument attempts, so malformed calls cannot evade the limit. Define how malformed raw JSON is rejected before constructing a `JsonElement`.

Example duplicate detection using existing `ToolValidationException`:

```csharp
private static void RejectDuplicateNames(JsonElement value)
{
    if (value.ValueKind == JsonValueKind.Object)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name))
                throw new ToolValidationException("Duplicate JSON property.");
            RejectDuplicateNames(property.Value);
        }
    }
    else if (value.ValueKind == JsonValueKind.Array)
    {
        foreach (var item in value.EnumerateArray())
            RejectDuplicateNames(item);
    }
}
```

Call this before `ValidateValue` and canonicalization. It does not itself implement JSON Schema validation. Test nullable valid/null/invalid values, unsupported keywords, duplicate nested keys, unknown fields, argument-size boundaries, huge continuation/error fields and a serialized fallback at the exact configured byte limit.

**Exit:** every accepted schema is actually enforced, all malformed/ambiguous inputs fail safely, and every returned serialized envelope fits the stated byte limit.

### Phase 3 — Repair security and HTTP contracts

**Files:** `EnvConfig`, legacy `Utils`, `HttpExecutionContextAccessor`, `JwtAuthenticationOptions`, API endpoints/middleware, API integration tests.

**Implementation status:** legacy saves are disabled, serialization excludes secrets, and an environment-variable reference resolver is available; see `docs/legacy-configuration-migration.md`. JWT issuer/audience/signature/lifetime and claims are checked, public HTTP/SSE projections use the same string-enum conventions, page/body limits and 404/409 mappings are in place, and readiness remains 503 while services are placeholders. In-memory HTTP tests use locally signed tokens and fake services; they do not prove a real identity provider or durable persistence. The phase 4 store contract now describes interruption status, but no durable implementation exists.

**Verification at the phase 3 checkpoint:** 141 tests passed with one phase 4 regression skipped. HTTP tests cover locally signed valid and invalid JWTs, environment-scoped policy claims, owner isolation, public approvals, bounded request bodies and SSE failures. No live identity provider, Dataverse environment or durable store was used.

1. Replace legacy persistence with a dedicated non-secret DTO containing configuration and secret *references*. Resolve secrets in Infrastructure through the chosen secret store. Do not serialize the old key or decrypted getters. Plan a safe migration of existing files; use authenticated encryption and a separately managed key if local encrypted data is required. Fix or retire the Base64 helper rather than silently breaking existing files.
2. Choose an identity provider and document how tenant, caller, environment and policies are issued and verified. Reject missing/empty claims and unauthorized environments. Integration-test authenticated, unauthenticated, expired, wrong-audience, wrong-issuer and cross-owner/environment calls.
3. Use public DTOs for both normal chat and SSE. Never serialize Core `ApprovalRequest` directly. Include named/correlated tool executions, stable error codes, and one documented JSON naming/enum convention. Catch stream errors inside the stream after headers start; on disconnect, persist interruption evidence where possible.
4. Honor `MaxHistoryPageSize` and bound the default to it. Define `404` for inaccessible/missing owner-bound records, `409` for a busy conversation or version conflict, and safe `503` for unavailable dependencies. Avoid disclosing whether another owner's record exists.
5. Split liveness (`process alive`) from readiness (`configuration and required dependencies ready`). Production startup/readiness must not claim readiness while required services are throwing placeholders.

Example public approval projection, shared by normal and streaming responses:

```csharp
private static ApprovalResponse ToApprovalResponse(ApprovalRequest approval) => new()
{
    ApprovalId = approval.ApprovalId,
    Decision = approval.Decision,
    ExpiresAt = approval.ExpiresAt,
    IsConsumed = approval.IsConsumed
};
```

In SSE, serialize an explicitly constructed API event DTO containing this projection, not the `AssistantStreamEvent` object. Use configured web JSON options and verify actual wire bytes with an HTTP integration test. Check headers-started errors and cancellation separately.

**Exit:** no secret or internal approval fields appear in file/HTTP serialization; HTTP and SSE contract tests cover authorization, owner isolation, invalid input and stream failures.

### Phase 4 — Complete conversation, timing and content contracts

**Files:** Core conversation/runtime DTOs, `ConversationService`, `ConversationContextWindowBuilder`, `SessionSerializer`, `XrmAssistantService`, options and tests.

**Implementation status:** Typed text, displayable summaries, tool calls/results and refusals round-trip with turn/message/part IDs. Completed and interrupted/failed/timed-out statuses, monotonic sequence allocation, tokenizer identity, complete-turn selection, a linked deadline, bounded extractive summaries, a local SQLite store and a renewable fenced lease have local tests. The store journals started turns and minimal tool evidence, and recovers an abandoned journal after a worker is killed. The overflow regression is active. The Azure Responses transport prepares immutable normal/streaming payloads and applies output and byte limits. At the user's request, full-request input token checks are temporarily disabled by default; re-enable them after verifying a complete-request counter. A local HTTP simulation exercises the transport. No real runtime or verified provider tokenizer uses it yet; SQLite is development-only and not a distributed production store. See [the phase 4–5 guide](docs/conversation-and-registry.md) for migration and remaining obligations. The full production exit condition below is not yet met.

1. Add ordered content parts and output messages as in architecture section 5.6.1: text, tool call/result with stable call ID, refusal and provider-displayable reasoning summary. Add other media only when the selected adapter actually supports them. Keep legacy answer/text projections where required and version the persistence/API shape. Never expose hidden reasoning or opaque provider state.
2. Add a turn ID, completion/interruption status and a monotonic `NextMessageSequence` separate from retained message count. Append the user entry, ordered runtime output and session update atomically. Permit valid approval-only or refusal-only output. Persist interrupted turn status and known tool evidence without presenting it as a completed answer.
3. Hold a distributed owner-bound lease before loading an existing version. Define expiry, renewal, fencing and crash recovery; a lease that expires while a slow worker continues must not allow that worker to commit or execute new side effects. Check optimistic version and lease fence in the same storage transaction.
4. Select complete recent turns/call groups, not arbitrary messages. Summarize omitted history with explicit provenance and treat summaries as untrusted data. Retention and compaction are different: do not delete history merely to shrink the model prompt. Store tokenizer identity and recalculate when it changes.
5. Route first, then count selected schemas, instructions, summary, complete history, current message and provider framing. Recheck the full input before **each** model request, including tool results, and apply output reservation through the adapter. Define whether opaque session state or the selected transcript is authoritative; do not send both histories unknowingly.
6. Start one linked deadline at the beginning of the turn, propagate it through preparation, runtime and tool calls, and bound each tool by remaining time. Distinguish user disconnect from host timeout. Use separately bounded cleanup to record known outcomes; cancellation cannot roll back a submitted write.

The immediate overflow fix is small:

```csharp
if ((long)MaxPromptTokens + ReservedOutputTokens > providerContextWindowTokens)
    throw new InvalidOperationException("Prompt and output exceed model capacity.");
```

For the shared deadline, the orchestration shape is:

```csharp
using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
deadline.CancelAfter(TimeSpan.FromSeconds(_agentOptions.MaxTurnDurationSeconds));
var turnToken = deadline.Token;
// Pass turnToken to load/lease, routing, factory, runtime and save.
```

Streaming requires the token to remain alive for the entire async enumeration; persist the runtime's canonical completed result, not a concatenation of deltas. Test partial/final mismatch, approval-only output, duplicate/out-of-order events, crash after a tool call, lease expiry and fencing, concurrent turns, retention followed by append, tokenizer changes and the exact prompt boundary including schemas.

**Exit:** normal and streaming paths round-trip the same typed completion, preserve safe interruption evidence and enforce the full budget/deadline.

### Phase 5 — Implement the section 9 registry

**Files:** `XrmAgent.Registry/*`, Core descriptor/attribute contracts, a new `Tests/XrmAgent.Registry.Tests`, API composition root.

**Implementation status:** A code-owned, versioned manifest approves statically referenced plugin instances and types. Startup validates metadata, methods, schemas, duplicate names and scoped registrations; the API validates DI on build. Exact-name immutable lookup and a scoped invoker are wired, with no approved production plugins. Tests run one approved read through the guarded pipeline and check that writes remain blocked. File-based discovery/loading is deliberately not implemented. See [the phase 4–5 guide](docs/conversation-and-registry.md).

1. Start with static project references and an explicit approved catalog, as recommended in section 13.1. Define a versioned manifest and check plugin ID, version, assembly identity, entry point, categories, tags and host contract version. If file paths/hashes are used, resolve canonical paths under controlled deployment directories and verify the loaded artifact, including dependency resolution. In-process plugins are trusted code; a manifest is not a sandbox.
2. Discover only public, explicitly attributed methods from approved plugin types. Reject duplicate plugin IDs/tool names, inconsistent manifest/`Describe()` metadata, unsupported signatures or return types, open generics, ambiguous overloads, missing descriptions/policies and incompatible schema. Require explicit read/write classification and fail startup for invalid policy. One migration option is an `Unspecified = -1` enum value, retaining existing `Read = 0` and `Write = 1` numeric values, and making the attribute default `Unspecified`; reject it at discovery. Review methods and credentials too: an incorrectly declared read can still perform a write.
3. Build immutable `PluginDescriptor`/`ToolDescriptor` snapshots and exact-name lookup once at startup. Register each plugin's services before `builder.Build()`, but never connect to Dataverse during registration. Cache binding metadata, not scoped tool objects.
4. Implement a scoped invoker: resolve the registered tool instance from the current scope, bind only validated declared arguments, inject cancellation separately, invoke supported asynchronous signatures, unwrap reflection errors internally, and return safe application results. A model cannot supply caller identity or environment as trusted context.
5. Replace the API's registry/invoker throwing registrations only after validation and DI resolution tests pass. Keep all writes gated.

Illustrative immutable lookup using the existing interface and descriptor types:

```csharp
public sealed class ToolRegistry : IToolRegistry
{
    private readonly IReadOnlyList<PluginDescriptor> _plugins;
    private readonly IReadOnlyList<ToolDescriptor> _tools;
    private readonly IReadOnlyDictionary<string, ToolDescriptor> _byName;

    public ToolRegistry(IEnumerable<PluginDescriptor> plugins, IEnumerable<ToolDescriptor> tools)
    {
        _plugins = Array.AsReadOnly(plugins.ToArray());
        _tools = Array.AsReadOnly(tools.ToArray());
        // ToDictionary throws for duplicate names; validate with a clear startup error first.
        _byName = _tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
    }

    public IReadOnlyList<PluginDescriptor> GetPlugins() => _plugins;
    public IReadOnlyList<ToolDescriptor> GetTools() => _tools;
    public ToolDescriptor GetRequiredTool(string name) =>
        _byName.TryGetValue(name, out var tool)
            ? tool
            : throw new KeyNotFoundException("Unknown tool.");
}
```

This sketch relies on catalog validation for duplicate plugin IDs, descriptor/schema validity and safe error mapping. Test duplicate and case-policy behavior, rejected signatures, unannotated methods, malformed manifests, a missing registration, scoped-instance isolation, cancellation and safe exception handling.

**Exit:** one approved test plugin can be discovered and invoked through the pipeline with a scoped instance; malformed or unsafe catalogs fail before readiness.

### Phase 6 — Provider and real agent runtime

**Files:** Infrastructure `AI/*`, new AgentFramework `Runtime/AgentFrameworkAssistantRuntime.cs`, framework/provider packages and runtime tests.

**Provider selection:** Azure OpenAI Responses v1, deployment `gpt-6.1-terra`, model version `2026-10-26`, with API-key authentication. A single harmless live text request succeeded with the temporary input-budget bypass. Microsoft documents the model limits, but exact Azure input counting and real tool/streaming behavior still need verification. The real tokenizer, tool continuation and runtime are not connected. Local tests and the Postman simulation do not use Azure credentials.

1. Choose and pin compatible .NET, Microsoft Agent Framework, `Microsoft.Extensions.AI` and provider SDK versions. Check the official documentation and package APIs for those exact versions. Declare supported endpoint, model/deployment, authentication, streaming, tool-calling and context/output capabilities. Keep secrets outside committed config; callers cannot choose arbitrary endpoints.
2. In Infrastructure construct the approved provider-backed `IChatClient` and an appropriate verified tokenizer. Verify configured capacity with widened arithmetic. Do not claim that configuration alone proves actual provider support; run a controlled capability test for each endpoint.
3. In AgentFramework build an adapter from each request-bound `IAssistantTool` to the pinned framework's function type, preserving name, description and JSON schema. Pass the provider call ID to the guarded `IAssistantTool` overload so it is journaled before returning; never call the reflection invoker directly. Let the framework own the function-calling loop.
4. Load `Prompts/XrmAssistantInstructions.md` as a maintained resource, combine it with minimal trusted environment metadata, and count the resulting instructions. Map supported SDK content to typed Core results/events; preserve call IDs and canonical completion. Apply model output limits and per-request prompt checks.
5. First use a deterministic fake `IChatClient`: assert schema preservation, one model-requested call reaching the pipeline, cancellation, a denied invocation, tool output, typed output and stream completion. Then run a separately configured, test-safe provider smoke test. For executing code against an unavailable, billable or side-effecting upstream, use a suitable local service simulation and report that evidence separately from a live test.

The adapter should conceptually follow this direction; `CreateFrameworkFunction` is a placeholder to be implemented with the actual pinned SDK, not an existing method:

```csharp
// Design sketch: bind only an already guarded callable.
var function = CreateFrameworkFunction(
    name: tool.Descriptor.Name,
    description: tool.Descriptor.Description,
    schema: tool.Descriptor.ArgumentSchema,
    invoke: (json, providerCallId, ct) => tool.InvokeRawAsync(json, providerCallId, ct));
```

**Exit:** fake-client tests prove the framework calls the guarded function with its real schema; a controlled provider smoke test establishes the configured endpoint's actual supported behavior. No custom duplicate model/tool loop is introduced.

### Phase 7 — Read-only Dataverse vertical slice

**Files:** Infrastructure `Dataverse/*`, Security plugin and tests, API composition root.

1. Decide the identity strategy (delegated identity or application credential plus explicit caller entitlement). Map a logical environment ID to trusted, preconfigured tenant/environment/connection settings. Recheck caller/environment access; never derive credentials or the connection URL from model arguments.
2. Implement one bounded read gateway operation and `security_get_roles`. Use typed application DTOs, a maximum page size, a safe continuation token bound to the query and ownership boundary, and a restricted field allowlist. Support cancellation/timeouts, bounded retries for safe transient reads and safe errors. Check token expiry/tampering and never allow a token from one environment to be replayed in another.
3. Wire a single approved Security plugin through the registry, router, framework, guarded pipeline and gateway. Add an authenticated chat endpoint test with a deterministic fake client and fake gateway. Only then run a read in a dedicated Dataverse test environment, if access is available.
4. Add further plugins only after the slice works. For FetchXML, explicitly constrain the supported read-only subset, entity/field permissions, query complexity, paging and XML parser behavior; reject external entities and arbitrary commands. Review cross-environment comparison authorization separately.

Example plugin method shape based on the existing custom attribute (service and DTO are to be implemented):

```csharp
[AgentTool(Name = "security_get_roles", Category = "Security",
    Description = "List bounded security role summaries.",
    RequiredPolicy = "Security.Read", OperationKind = ToolOperationKind.Read)]
public Task<ToolResult> ExecuteAsync(
    string? nameFilter, int pageSize, string? continuationToken,
    CancellationToken cancellationToken)
    => _service.GetRolesAsync(nameFilter, pageSize, continuationToken, cancellationToken);
```

Discovery must derive and validate parameter schema and descriptions for the supported SDK/dialect; the method must validate business semantics too. Test oversized pages, invalid names/tokens, forbidden entities, empty results, revoked permission, slow/downstream failures and cancellation. Distinguish fake/simulated evidence from the live Dataverse read.

**Exit:** one authenticated request can safely produce a real, bounded role result in a dedicated test environment; all writes remain disabled.

### Phase 8 — Durable read-only operations

**Files:** Infrastructure persistence/security/telemetry, API readiness, integration tests, deployment documentation.

1. Choose a transactional store and define tables/indices for owner-bound conversations, messages, turn status, leases and audit evidence. Encrypt sensitive session content at rest according to the deployment policy. Use server-side authorization in every list/load/delete query, and integrity-protect and scope pagination tokens.
2. Implement lease renewal/fencing, expected-version writes and atomic message/session append. Define deletion, retention, backup and recovery behavior, including summary provenance and tokenizer migrations. Test two independent service instances, process death, stale lease holders and conflicting turns.
3. Implement fail-closed application authorization using the authenticated principal and approved environment; Dataverse still enforces its own privileges. Add safe audit fields, metrics and traces without logging raw prompts, arguments, secrets or provider state. Define how audit failure affects a read and, separately, a future write.
4. Readiness must check the services and configuration actually required by the deployed mode. Add bounded load tests for representative catalogs, transcripts and streaming. Measure routing recall, latency, token usage and errors; do not infer cost/accuracy benefits from tool count alone.

An atomic save should conceptually check both the version and current lease fence. This is database-neutral pseudocode; use the chosen store's database clock and transaction syntax:

```sql
BEGIN TRANSACTION;
UPDATE Conversations SET SessionState = @state, Version = Version + 1
WHERE Id = @id AND TenantId = @tenant AND OwnerId = @owner
  AND EnvironmentId = @environment AND Version = @expectedVersion
  AND current_unexpired_lease_has_fence(@id, @fence);
-- Require exactly one updated row, then append this turn's messages in this transaction.
COMMIT;
```

A database fence protects this commit, but it cannot by itself prevent an already-paused worker from later sending an external write. Phase 9 must also address downstream fencing/idempotency or uncertain-outcome reconciliation.

**Exit:** multi-instance store, ownership, lease/fencing, retention, readiness and failure tests pass, and operational runbooks explain backup, recovery and audit behavior.

### Phase 9 — Controlled writes, only after the read-only platform is proven

**Files:** Core approval/idempotency contracts, Infrastructure stores/security/audit, pipeline and integration tests; add one write tool at a time.

1. Define a stable server-issued logical operation ID: a retry keeps the same ID, while a later intentional repeat gets a new one. Bind its canonical operation fingerprint to tenant, caller, environment, tool and arguments. Reject reuse with different inputs.
2. Persist an approval request with a safe operation summary, exact fingerprint, owner, environment and expiry. A structured decision rechecks ownership and policy. On execution, recheck current authorization; atomically transition the approved operation and reserve its idempotency record in one transaction, or design an explicitly recoverable state machine if they cannot share a transaction. Never rely on a non-atomic `IsConsumed` snapshot.
3. Keep durable states such as `PendingApproval`, `Approved`, `Reserved`, `Completed`, `Rejected`, `Expired` and `OutcomeUnknown`; define legal transitions and recovery. Return a stored completed result for the same operation ID. A timeout, cancellation, crash or transport error after dispatch may mean the remote write happened: do not automatically replay it. Reconcile against Dataverse or an operation-specific external idempotency mechanism before retrying.
4. Secure required audit evidence **before** a write if policy requires it, then durably record the outcome. Define what happens if storage fails between reservation, dispatch and completion; a local transaction cannot make an external Dataverse write exactly once. Add bounded recovery and manual reconciliation procedures.
5. Require the current turn's server-owned selected-tool allowlist in the pipeline, with a separately authorized policy for any future direct execution endpoint. Enable a particular write only when its approval, policy, audit, idempotency and reconciliation tests pass. A natural-language routing classifier is never the authorization or approval control.

Example state transitions, expressed as storage-independent pseudocode:

```text
decision: PendingApproval -> Approved | Rejected | Expired
execute:  Approved --[atomic claim + reserve]--> Reserved
result:   Reserved -> Completed(result) | OutcomeUnknown(evidence)
retry:    Completed -> return stored result
          Reserved/OutcomeUnknown -> report pending or reconcile; do not replay blindly
```

Test two workers racing for the same approval, changed arguments/environment/caller, expired/revoked approvals, same versus new logical IDs, crash at every transition, a remote success followed by local failure, cancellation, replay, retention and audit-store outage.

**Exit:** a single explicitly enabled write passes multi-instance and failure-injection tests, with documented reconciliation and no unsafe automatic replay.

## 5. Suggested first learning exercise

Start with the overflow fix and a regression in `ConversationContextWindowBuilderTests`: set `MaxPromptTokens` and `MaxPersistedConversationTokens` to `int.MaxValue`, `ReservedOutputTokens` to `1`, and call `Validate(128_000)`. It currently accepts the invalid combination. After widening the addition, assert `InvalidOperationException`, then run:

```powershell
dotnet test Tests/XrmAgent.AgentFramework.Tests/XrmAgent.AgentFramework.Tests.csproj --no-restore
```

Next add the routing regression for `Compare those roles` with an authorized `security_assign_role`; implement the default-off write gate and verify the router **and** pipeline independently. This order introduces a small arithmetic fix, then shows why ranking and authorization are different responsibilities.
