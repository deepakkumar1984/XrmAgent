using System.Net;
using System.Text;
using System.Text.Json;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.AI;

// Real-provider testing requires an explicit argument; the default probe is loopback-only.
if (args.Length == 1 && args[0] == "--live")
{
    Environment.ExitCode = await LiveAzureProbe.RunAsync();
    return;
}
if (args.Length != 1 || !Uri.TryCreate(args[0], UriKind.Absolute, out var endpoint) ||
    endpoint.Scheme != Uri.UriSchemeHttp || !endpoint.IsLoopback)
    throw new ArgumentException("Supply the local simulation's HTTP Responses URL.");
var options = new AzureResponsesModelOptions(endpoint, "gpt-6.1-terra", "simulation-only", 1_050_000, 922_000, 128_000);
var counter = new FakeCounter();
var keyCalls = 0;
using var adapter = new AzureResponsesModelAdapter(options, _ => { keyCalls++; return ValueTask.FromResult("simulation-key"); }, counter);
var client = new BudgetedModelClient(adapter, counter, 10_000, 100, enforceInputTokenBudget: true);

var response = await client.SendAsync(Prompt("hello"));
using (var json = JsonDocument.Parse(response))
    Check(json.RootElement.GetProperty("status").GetString() == "completed", "normal completion");
var streamed = new MemoryStream();
await foreach (var chunk in client.SendStreamingAsync(Prompt("hello"))) await streamed.WriteAsync(chunk);
Check(Encoding.UTF8.GetString(streamed.ToArray()).Contains("response.completed", StringComparison.Ordinal), "stream completion");
try { await client.SendAsync(Prompt("simulate-rate-limit")); throw new Exception("Expected 429."); }
catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.TooManyRequests) { }
try { await client.SendAsync(Prompt("simulate-redirect")); throw new Exception("Expected 302 rejection."); }
catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Redirect) { }
using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(150)))
{
    try { await client.SendAsync(Prompt("simulate-delay"), timeout.Token); throw new Exception("Expected cancellation."); }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
}
var priorKeyCalls = keyCalls;
counter.ExceedBudget = true;
try { await client.SendAsync(Prompt("hello")); throw new Exception("Expected budget rejection."); }
catch (InvalidOperationException) { }
Check(keyCalls == priorKeyCalls, "over-budget request stopped before transport");
counter.ExceedBudget = false;
using (var uncountedAdapter = new AzureResponsesModelAdapter(options, _ => ValueTask.FromResult("simulation-key")))
{
    var uncountedClient = new BudgetedModelClient(uncountedAdapter, null, 10_000, 100);
    await uncountedClient.SendAsync(Prompt("hello"));
    await foreach (var _ in uncountedClient.SendStreamingAsync(Prompt("hello"))) { }
}
using (var smallAdapter = new AzureResponsesModelAdapter(options with { MaximumResponseBytes = 32 },
    _ => ValueTask.FromResult("simulation-key"), counter))
{
    var smallClient = new BudgetedModelClient(smallAdapter, counter, 10_000, 100);
    try { await smallClient.SendAsync(Prompt("hello")); throw new Exception("Expected response size rejection."); }
    catch (InvalidOperationException) { }
    try
    {
        await foreach (var _ in smallClient.SendStreamingAsync(Prompt("hello"))) { }
        throw new Exception("Expected streaming size rejection.");
    }
    catch (InvalidOperationException) { }
}
Console.WriteLine("Simulation probe passed: normal, streaming, 429, redirect, cancellation, optional budget and response limits.");

static ModelPromptSnapshot Prompt(string message) => new("test instruction", [], null, [], message);
static void Check(bool condition, string label) { if (!condition) throw new Exception($"Failed: {label}"); }

sealed class FakeCounter : ITextTokenCounter, IAzureResponsesInputTokenCounter
{
    public bool ExceedBudget { get; set; }
    public string TokenizerId => "simulation-only";
    public int CountTokens(string text) => Encoding.UTF8.GetByteCount(text);
    public Task<int> CountAsync(PreparedModelRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(ExceedBudget ? 10_001 : request.ByteLength);
}
