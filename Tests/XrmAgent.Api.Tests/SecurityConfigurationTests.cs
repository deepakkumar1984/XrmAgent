using System.Security.Cryptography;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using PowerAgentBox;
using PowerAgentBox.Models;
using XrmAgent.Api.Security;
using XrmAgent.Core.Models;
using XrmAgent.Infrastructure.Security;

namespace XrmAgent.Api.Tests;

public sealed class SecurityConfigurationTests
{
    [Fact]
    public void LegacyObjectsDoNotSerializeKeysOrDecryptedSecrets()
    {
        var legacy = new EnvConfig { SecretKey = "DUMMY_KEY_NOT_SERIALIZED", EncryptedAIConfig = "invalid-ciphertext" };
        var json = JsonSerializer.Serialize(legacy);
        Assert.DoesNotContain("DUMMY_KEY_NOT_SERIALIZED", json);
        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.TryGetProperty("SecretKey", out _));
        Assert.False(document.RootElement.TryGetProperty("AIConfig", out _));
        Assert.False(document.RootElement.TryGetProperty("CRMConfig", out _));
        Assert.DoesNotContain("DUMMY_API_SECRET", JsonSerializer.Serialize(new AIConfig { ApiKey = "DUMMY_API_SECRET" }));
        Assert.DoesNotContain("DUMMY_CRM_SECRET", JsonSerializer.Serialize(new CRMConfig { ClientSecret = "DUMMY_CRM_SECRET" }));
    }

    [Fact]
    public void LegacyFileCanBeReadForMigrationButCannotBeOverwrittenByLegacySave()
    {
        var path = Path.Combine(Path.GetTempPath(), $"xrm-legacy-test-{Guid.NewGuid():N}.json");
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
#pragma warning disable CS0618 // Construct a legacy fixture only; production must not create CBC ciphertext.
        var cipher = Utils.Encrypt("""{"ApiKey":"dummy-api-value","EndPoint":"https://example.invalid","Model":"example"}""", key);
        Assert.Throws<ArgumentException>(() => Utils.Decrypt(cipher, Convert.ToBase64String(new byte[16])));
        Assert.Throws<ArgumentException>(() => Utils.Encrypt("dummy", "not-base64"));
#pragma warning restore CS0618
        var original = JsonSerializer.Serialize(new { SecretKey = key, EncryptedAIConfig = cipher });
        try
        {
            File.WriteAllText(path, original);
            var loaded = EnvConfig.LoadFromFile(path)!;
            Assert.Equal("dummy-api-value", loaded.AIConfig!.ApiKey);
            Assert.Throws<NotSupportedException>(() => loaded.SaveToFile(path));
            Assert.Equal(original, File.ReadAllText(path));
            Assert.DoesNotContain("dummy-api-value", JsonSerializer.Serialize(loaded));
            Assert.DoesNotContain(key, JsonSerializer.Serialize(loaded));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void EnvironmentSettingsAcceptOnlyReferencesAndCredentialFreeHttpsEndpoints()
    {
        var settings = new EnvironmentSettings
        {
            EnvironmentId = "example",
            ModelEndpoint = "https://model.example.invalid/v1",
            ModelCredentialReference = "env:XRM_AGENT_SECRET_MODEL"
        };
        var json = JsonSerializer.Serialize(settings, XrmJson.Options);
        Assert.Contains("env:XRM_AGENT_SECRET_MODEL", json);
        Assert.Equal("env:XRM_AGENT_SECRET_MODEL", JsonSerializer.Deserialize<EnvironmentSettings>(json, XrmJson.Options)!.ModelCredentialReference);
        Assert.Throws<ArgumentException>(() => new EnvironmentSettings { ModelCredentialReference = "plaintext-secret" });
        Assert.Throws<ArgumentException>(() => new EnvironmentSettings { ModelEndpoint = "https://user:password@example.invalid" });
        Assert.Throws<ArgumentException>(() => new EnvironmentSettings { ModelEndpoint = "https://example.invalid/?key=secret" });
        Assert.Throws<ArgumentException>(() => new EnvironmentSettings { DataverseEndpoint = "http://example.invalid" });
    }

    [Fact]
    public void ResolverUsesOnlyApprovedEnvironmentVariableReferences()
    {
        var variable = "XRM_AGENT_SECRET_TEST_" + Guid.NewGuid().ToString("N").ToUpperInvariant();
        try
        {
            Environment.SetEnvironmentVariable(variable, "dummy-value");
            var resolver = new EnvironmentSecretResolver();
            Assert.Equal("dummy-value", resolver.GetRequiredSecret("env:" + variable));
            Assert.Throws<ArgumentException>(() => resolver.GetRequiredSecret("env:PATH"));
            Assert.Throws<ArgumentException>(() => resolver.GetRequiredSecret("env:XRM_AGENT_SECRET_bad-name"));
            Assert.Throws<InvalidOperationException>(() => resolver.GetRequiredSecret("env:XRM_AGENT_SECRET_MISSING_" + Guid.NewGuid().ToString("N").ToUpperInvariant()));
        }
        finally { Environment.SetEnvironmentVariable(variable, null); }
    }

    [Fact]
    public void EffectivePoliciesAreBoundToTheSelectedEnvironment()
    {
        var claims = new[]
        {
            new Claim("tid", "tenant"), new Claim("sub", "caller"),
            new Claim("xrm_environment", "env-a"), new Claim("xrm_environment", "env-b"),
            new Claim("xrm_policy", "env-a|Security.Read"), new Claim("xrm_policy", "env-a|Security.Read"),
            new Claim("xrm_policy", "env-b|Security.Write"), new Claim("xrm_policy", "Security.Admin"),
            new Claim("xrm_policy", "env-a|invalid|policy")
        };
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        var accessor = new HttpExecutionContextAccessor(new HttpContextAccessor { HttpContext = http });
        accessor.SetAuthorizedEnvironment("env-a");
        Assert.Equal(["Security.Read"], accessor.GetRequiredContext().EffectivePolicies);
        accessor.SetAuthorizedEnvironment("env-b");
        Assert.Equal(["Security.Write"], accessor.GetRequiredContext().EffectivePolicies);
        Assert.Throws<UnauthorizedAccessException>(() => accessor.SetAuthorizedEnvironment("env-a|Security.Read"));
    }

    [Theory]
    [InlineData("http://identity.example/")]
    [InlineData("https://user:password@identity.example/")]
    [InlineData("https://identity.example/?key=secret")]
    public void JwtOptionsRejectUntrustedAuthorityForms(string authority)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Authentication:Jwt:Authority"] = authority,
            ["Authentication:Jwt:Audience"] = "audience"
        }).Build();
        Assert.Throws<InvalidOperationException>(() => JwtAuthenticationOptions.FromConfiguration(configuration));
    }
}
