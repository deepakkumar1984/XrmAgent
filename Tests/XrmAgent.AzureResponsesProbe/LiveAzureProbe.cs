using System.Net;
using System.Text.Json;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.AI;

// A single harmless request, run only when --live is explicitly supplied.
internal static class LiveAzureProbe
{
    public static async Task<int> RunAsync()
    {
        var endpointValue = Environment.GetEnvironmentVariable("AZURE_OPENAI_RESPONSES_ENDPOINT");
        var key = Environment.GetEnvironmentVariable("AZURE_OPENAI_API_KEY");
        if (!Uri.TryCreate(endpointValue, UriKind.Absolute, out var endpoint) || string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("Azure endpoint and API key must be set in the current process environment.");
            return 1;
        }

        try
        {
            var options = new AzureResponsesModelOptions(endpoint, "gpt-6.1-terra",
                "azure-gpt-6.1-terra-2026-10-26", 1_050_000, 922_000, 128_000);
            using var adapter = new AzureResponsesModelAdapter(options, _ => ValueTask.FromResult(key));
            var client = new BudgetedModelClient(adapter, null, 128_000, 1024);
            var prompt = new ModelPromptSnapshot("Give a short answer.", [], null, [], "Reply with OK.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var response = await client.SendAsync(prompt, timeout.Token);
            using var json = JsonDocument.Parse(response);
            var root = json.RootElement;
            if (!root.TryGetProperty("status", out var status) || status.GetString() != "completed" ||
                !root.TryGetProperty("output", out var output) || output.ValueKind != JsonValueKind.Array ||
                !output.EnumerateArray().Any(item => item.TryGetProperty("type", out var kind) &&
                    kind.GetString() == "message" && item.TryGetProperty("content", out var content) &&
                    content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(part =>
                        part.TryGetProperty("type", out var partKind) && partKind.GetString() == "output_text" &&
                        part.TryGetProperty("text", out var text) && !string.IsNullOrWhiteSpace(text.GetString()))))
            {
                Console.Error.WriteLine("Azure returned a response without a completed text message.");
                return 1;
            }
            Console.WriteLine("Azure Responses live probe passed: a completed text message was returned.");
            return 0;
        }
        catch (HttpRequestException error)
        {
            Console.Error.WriteLine(error.StatusCode is HttpStatusCode status
                ? $"Azure Responses request returned HTTP {(int)status}."
                : "Azure Responses request could not reach the service.");
            return 1;
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("Azure Responses request timed out or was canceled.");
            return 1;
        }
        catch (Exception)
        {
            Console.Error.WriteLine("Azure Responses probe failed to process the response or configuration.");
            return 1;
        }
    }
}
