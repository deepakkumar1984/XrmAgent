using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.Persistence;

namespace XrmAgent.Api.Tests;

public sealed class SqliteApiTests
{
    [Fact]
    public async Task DevelopmentOptInPersistsOwnerBoundConversationsAndReadinessRemainsClosed()
    {
        var directory = Path.Combine(Path.GetTempPath(), "XrmAgentApiSQLite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "chat.db");
        try
        {
            string id;
            using (var factory = new ApiTestFactory(path))
            using (var client = factory.CreateClient())
            {
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token());
                var created = await client.PostAsJsonAsync("/api/conversations", new { environmentId = "env-a", title = "Example" });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                using var json = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
                id = json.RootElement.GetProperty("conversationId").GetString()!;
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/conversations/{id}/history?environmentId=env-a")).StatusCode);
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.Token(subject: "bob"));
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/conversations/{id}?environmentId=env-a")).StatusCode);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/health/ready")).StatusCode);
            }
            var reopened = new SqliteConversationStore(path);
            var context = new PluginExecutionContext("tenant-a", "alice", "env-a", "correlation");
            Assert.Equal("Example", (await reopened.LoadAsync(id, context))!.Title);
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(path + suffix)) File.Delete(path + suffix);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void LocalSqliteCannotBeEnabledInProduction()
    {
        var directory = Path.Combine(Path.GetTempPath(), "XrmAgentApiSQLite-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "chat.db");
        try
        {
            using var factory = new ApiTestFactory(path, production: true);
            Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.False(File.Exists(path));
        }
        finally
        {
            foreach (var suffix in new[] { "", "-wal", "-shm" }) if (File.Exists(path + suffix)) File.Delete(path + suffix);
            Directory.Delete(directory);
        }
    }
}
