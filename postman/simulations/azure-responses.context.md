# Azure Responses local simulation

The structured evidence and unresolved assumptions are in [azure-responses.context.yaml](azure-responses.context.yaml). The mock was authored locally because the Postman CLI was signed out; the provider's published mock was not searched. This test uses no real endpoint, credentials or tokenizer.

From the repository root, start the simulation in a terminal:

```powershell
postman simulation run postman/simulations/azure-responses.sim.yaml --port 4017 --no-history --output ndjson
```

In another terminal, run the C# caller against it:

```powershell
dotnet run --project Tests/XrmAgent.AzureResponsesProbe -- http://localhost:4017/azure/openai/v1/responses
```

Check the simulation's request events and stop it with Ctrl+C. The probe checks a normal response, SSE bytes, HTTP 429 and redirect handling, cancellation, a request rejected by the budget gate and response byte limits. A passing run proves only those local scenarios; it does not verify Azure's token counting, runtime, model output or tool behavior.
