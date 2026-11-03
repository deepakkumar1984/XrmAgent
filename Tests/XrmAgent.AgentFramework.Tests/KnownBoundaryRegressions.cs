using System.Reflection;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

/// <summary>Regression cases recorded during the phase 0 architecture review.</summary>
public sealed class KnownBoundaryRegressions
{
    [Fact]
    public void NullableSchemaRejectsAnInvalidValue()
    {
        var descriptor = Descriptor("""{"type":"object","properties":{"limit":{"type":["integer","null"]}},"required":["limit"],"additionalProperties":false}""");
        using var arguments = JsonDocument.Parse("""{"limit":"invalid"}""");

        Assert.Throws<ToolValidationException>(() =>
            new ToolArgumentValidator(new AgentOptions()).ValidateAndCanonicalize(descriptor, arguments.RootElement));
    }

    [Fact]
    public void DuplicateArgumentNamesAreRejected()
    {
        var descriptor = Descriptor("""{"type":"object","properties":{"limit":{"type":"integer"}},"required":["limit"],"additionalProperties":false}""");
        using var arguments = JsonDocument.Parse("""{"limit":1,"limit":2}""");

        Assert.Throws<ToolValidationException>(() =>
            new ToolArgumentValidator(new AgentOptions()).ValidateAndCanonicalize(descriptor, arguments.RootElement));
    }

    [Fact]
    public void ImpossibleResultLimitIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ToolResultSanitizer(new AgentOptions { MaxToolResultBytes = 10 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AgentOptions { MaxToolResultBytes = 10 }.Validate());
    }

    [Fact(Skip = "Phase 4: token-capacity arithmetic has not yet been widened.")]
    public void TokenCapacityCheckRejectsIntegerOverflow()
    {
        var options = new ConversationContextOptions
        {
            MaxPromptTokens = int.MaxValue,
            ReservedOutputTokens = 1,
            MaxPersistedConversationTokens = int.MaxValue
        };

        Assert.Throws<InvalidOperationException>(() => options.Validate(128_000));
    }

    private static ToolDescriptor Descriptor(string schema)
    {
        using var document = JsonDocument.Parse(schema);
        var method = typeof(KnownBoundaryRegressions).GetMethod(nameof(ExampleTool), BindingFlags.NonPublic | BindingFlags.Static)!;
        return new ToolDescriptor("test_tool", "test_plugin", "Test tool", document.RootElement,
            typeof(KnownBoundaryRegressions), method, ToolOperationKind.Read, "Test.Read", false, 30);
    }

    private static void ExampleTool() { }
}
