using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace XrmAgent.Api.Tests;

public sealed class ApiContractIntegrationTests : IDisposable
{
    private readonly ApiTestFactory _factory = new();
    private readonly HttpClient _client;

    public ApiContractIntegrationTests() => _client = _factory.CreateClient();

    [Fact]
    public async Task LivenessAndReadinessHaveDifferentMeanings()
    {
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await _client.GetAsync("/health/ready")).StatusCode);
    }

    [Fact]
    public async Task JwtValidationRejectsUnauthenticatedExpiredWrongIssuerAndWrongAudience()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/conversations?environmentId=env-a")).StatusCode);
        foreach (var token in new[]
        {
            _factory.Token(expired: true),
            _factory.Token(issuer: "https://wrong.test.example/"),
            _factory.Token(audience: "other-api"),
            CorruptSignature(_factory.Token())
        })
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await _client.GetAsync("/api/conversations?environmentId=env-a")).StatusCode);
        }
    }

    [Fact]
    public async Task ValidTokenMustContainIdentityAndAuthorizedEnvironment()
    {
        Authorize(_factory.Token());
        var allowed = await _client.GetAsync("/api/conversations?environmentId=env-a");
        Assert.True(allowed.StatusCode == HttpStatusCode.OK, $"Unexpected status {allowed.StatusCode}; challenge: {string.Join(", ", allowed.Headers.WwwAuthenticate)}");
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/conversations?environmentId=env-other")).StatusCode);
        Authorize(_factory.Token(omitSubject: true));
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/conversations?environmentId=env-a")).StatusCode);
        Authorize(_factory.Token(tenant: " "));
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/conversations?environmentId=env-a")).StatusCode);
        Authorize(_factory.Token(subject: " "));
        Assert.Equal(HttpStatusCode.Forbidden, (await _client.GetAsync("/api/conversations?environmentId=env-a")).StatusCode);
    }

    [Fact]
    public async Task ConversationOwnershipEnvironmentAndConfiguredPageSizeAreEnforced()
    {
        Authorize(_factory.Token());
        var created = await _client.PostAsJsonAsync("/api/conversations", new { environmentId = "env-a", title = "Example" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var id = body.RootElement.GetProperty("conversationId").GetString();
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/conversations/{id}?environmentId=env-a")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/conversations/{id}?environmentId=env-b")).StatusCode);
        Authorize(_factory.Token(subject: "bob"));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/conversations/{id}?environmentId=env-a")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/conversations/{id}/history?environmentId=env-a")).StatusCode);
        _factory.Store.LeakRecords = true;
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/conversations/{id}?environmentId=env-a")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/conversations/{id}/history?environmentId=env-a")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.DeleteAsync($"/api/conversations/{id}?environmentId=env-a")).StatusCode);
        _factory.Store.LeakRecords = false;
        Authorize(_factory.Token(tenant: "tenant-b"));
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/conversations/{id}?environmentId=env-a")).StatusCode);
        Authorize(_factory.Token());
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/conversations?environmentId=env-a&pageSize=4")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/api/conversations?environmentId=env-a")).StatusCode);
        Assert.Equal(3, _factory.Store.LastPageSize);
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync($"/api/conversations/{id}/history?environmentId=env-a")).StatusCode);
        Assert.Equal(3, _factory.Store.LastPageSize);
    }

    [Fact]
    public async Task NormalChatUsesPublicApprovalAndNamedExecutionProjections()
    {
        Authorize(_factory.Token());
        var response = await _client.PostAsJsonAsync("/api/chat", new { message = "roles", environmentId = "env-a" });
        var json = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("MUST_NOT_LEAK", json);
        Assert.DoesNotContain("invocationHash", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ownerId", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tenantId", json, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("Pending", root.GetProperty("pendingApprovals")[0].GetProperty("decision").GetString());
        Assert.Equal("Completed", root.GetProperty("completionStatus").GetString());
        Assert.Equal("Refusal", root.GetProperty("messages")[0].GetProperty("parts")[0].GetProperty("kind").GetString());
        var execution = root.GetProperty("executionResults")[0];
        Assert.Equal("security_get_roles", execution.GetProperty("toolName").GetString());
        Assert.Equal("c04ce338-6a78-46de-9b5f-03dce276bdc4", execution.GetProperty("invocationId").GetString());
        Assert.Equal("c04ce338-6a78-46de-9b5f-03dce276bdc4", execution.GetProperty("callId").GetString());
        Assert.Equal("Success", execution.GetProperty("result").GetProperty("status").GetString());
    }

    [Fact]
    public async Task ChatRejectsInvalidHintsAndOversizedBodies()
    {
        Authorize(_factory.Token());
        var invalid = await _client.PostAsJsonAsync("/api/chat", new
        {
            message = "roles", environmentId = "env-a", pluginHints = Enumerable.Repeat("security", 21).ToArray()
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var large = await _client.PostAsync("/api/chat", new StringContent(new string('x', 1_048_577)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, large.StatusCode);
        Assert.DoesNotContain("xxxxx", await large.Content.ReadAsStringAsync());
        var streaming = await _client.PostAsync("/api/chat", new UnknownLengthContent());
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, streaming.StatusCode);
    }

    [Fact]
    public async Task ApprovalDecisionsUseStringEnumsAndPublicFields()
    {
        Authorize(_factory.Token());
        var id = Guid.NewGuid();
        var response = await _client.PostAsJsonAsync($"/api/approvals/{id}/decision?environmentId=env-a", new { decision = "Approved" });
        var json = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"decision\":\"Approved\"", json);
        Assert.DoesNotContain("HASH_MUST_NOT_LEAK", json);
        Assert.DoesNotContain("tenantId", json, StringComparison.OrdinalIgnoreCase);
        var numeric = await _client.PostAsJsonAsync($"/api/approvals/{id}/decision?environmentId=env-a", new { decision = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, numeric.StatusCode);
    }

    [Theory]
    [InlineData("missing", HttpStatusCode.NotFound)]
    [InlineData("busy", HttpStatusCode.Conflict)]
    [InlineData("timeout", HttpStatusCode.GatewayTimeout)]
    [InlineData("unexpected", HttpStatusCode.InternalServerError)]
    public async Task ChatErrorsHaveSafeStatusesAndBodies(string message, HttpStatusCode expected)
    {
        Authorize(_factory.Token());
        var response = await _client.PostAsJsonAsync("/api/chat", new { message, environmentId = "env-a" });
        Assert.Equal(expected, response.StatusCode);
        Assert.DoesNotContain("SENSITIVE_EXCEPTION_TEXT", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task SseUsesPublicJsonAndReportsErrorsAfterHeaders()
    {
        Authorize(_factory.Token());
        var response = await _client.PostAsJsonAsync("/api/chat/stream", new { message = "roles", environmentId = "env-a" });
        var stream = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("event: approvalRequired", stream);
        Assert.Contains("event: toolResult", stream);
        Assert.Contains("event: content", stream);
        Assert.Contains("\"kind\":\"ThinkingSummary\"", stream);
        Assert.Contains("\"messageId\":\"message-1\"", stream);
        Assert.Contains("event: completed", stream);
        Assert.Contains("\"decision\":\"Pending\"", stream);
        Assert.Contains("\"toolName\":\"security_get_roles\"", stream);
        Assert.DoesNotContain("MUST_NOT_LEAK", stream);
        Assert.DoesNotContain("invocationHash", stream, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ownerId", stream, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("tenantId", stream, StringComparison.OrdinalIgnoreCase);

        var failed = await _client.PostAsJsonAsync("/api/chat/stream", new { message = "fail-after", environmentId = "env-a" });
        var failedStream = await failed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        Assert.Contains("event: error", failedStream);
        Assert.Contains("\"code\":\"stream_failed\"", failedStream);
        Assert.DoesNotContain("SENSITIVE_EXCEPTION_TEXT", failedStream);

        var timeout = await _client.PostAsJsonAsync("/api/chat/stream", new { message = "timeout-after", environmentId = "env-a" });
        Assert.Contains("\"code\":\"turn_timeout\"", await timeout.Content.ReadAsStringAsync());

        var before = await _client.PostAsJsonAsync("/api/chat/stream", new { message = "fail-before", environmentId = "env-a" });
        Assert.Equal(HttpStatusCode.InternalServerError, before.StatusCode);
        Assert.Equal("application/json", before.Content.Headers.ContentType!.MediaType);
    }

    private void Authorize(string token) => _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    private static string CorruptSignature(string token)
    {
        var parts = token.Split('.');
        parts[2] = (parts[2][0] == 'A' ? "B" : "A") + parts[2][1..];
        return string.Join('.', parts);
    }

    private sealed class UnknownLengthContent : HttpContent
    {
        internal UnknownLengthContent() => Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("{\"message\":\"" + new string('x', 1_048_577) + "\",\"environmentId\":\"env-a\"}");
            await stream.WriteAsync(bytes);
        }
    }
    public void Dispose() { _client.Dispose(); _factory.Dispose(); }
}
