# XrmAgent

XrmAgent is a .NET 10 architecture prototype for an authenticated Dataverse assistant. The static approved-plugin registry is implemented, but its production catalog is empty. An opt-in SQLite conversation store supports local development; a production distributed store, provider runtime, authorization and Dataverse gateway remain unimplemented. `/health` is a process liveness check, not a readiness or end-to-end health check.

## Setup and checks

Install the .NET SDK version recorded in `global.json` (10.0.401, allowing later patches in the same feature band). From the repository root:

```powershell
dotnet restore XrmAgent.slnx
dotnet build XrmAgent.slnx --no-restore --verbosity minimal
dotnet test XrmAgent.slnx --no-build --no-restore --verbosity minimal
```

Package versions are currently pinned in each project. Shared package references use matching versions; central package management is deferred until there are enough independently maintained projects to justify migrating the existing references.

The token-capacity, schema, result-size and security regressions are active tests. The routing evaluation dataset and local latency smoke test are in `Tests/XrmAgent.Router.Tests`; detailed test output includes their measurements:

```powershell
dotnet test Tests/XrmAgent.Router.Tests/XrmAgent.Router.Tests.csproj --no-restore --filter FullyQualifiedName~RoutingEvaluationTests --logger "console;verbosity=detailed"
```

## Configuration and safety

`XrmAgent.Api/appsettings.json` contains placeholder identity and model-capacity settings, not working credentials or verified provider capabilities. Configure a trusted identity provider and secret references before any real integration; do not commit tokens, API keys, connection strings or secrets. The application remains read-only: routing and execution independently reject write tools, and there is no configuration switch to enable writes before the approval, idempotency, audit and recovery controls are implemented.

Azure OpenAI is the selected provider for the later runtime. Its deployed model/version and API version are still needed to verify token framing and output limits; no Azure credentials are needed for the local tests.

Messages and untrusted plugin hints are bounded by the `ToolRouting` settings. Routing preferences never grant authorization. The hard-coded read-only policy relies on tools being correctly classified and reviewed; a mislabelled read could still perform a write.

See [the review and development plan](XrmAgent_Review_and_Implementation_Plan.md), [the architecture](XrmAgent_Detailed_Architecture.md), the [phase 4–5 learning guide](docs/conversation-and-registry.md), the [HTTP/SSE contract](docs/api-contract.md), [tool schema boundaries](docs/tool-schema.md), and [legacy configuration migration](docs/legacy-configuration-migration.md).
