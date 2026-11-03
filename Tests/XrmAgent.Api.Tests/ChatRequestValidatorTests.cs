using XrmAgent.Api.Contracts;
using XrmAgent.Router.Options;

namespace XrmAgent.Api.Tests;

public sealed class ChatRequestValidatorTests
{
    private static readonly ToolRoutingOptions Options = new()
    {
        MaxMessageLength = 10,
        MaxPluginHints = 2,
        MaxPluginHintLength = 8
    };

    [Fact]
    public void AcceptsValuesAtTheConfiguredBoundaries()
    {
        var request = Request("1234567890", ["12345678", "two"]);
        Assert.Null(ChatRequestValidator.Validate(request, 20, Options));
    }

    [Fact]
    public void UsesTheStricterOfTheApiAndRouterMessageLimits()
    {
        Assert.NotNull(ChatRequestValidator.Validate(Request("12345678901", []), 20, Options));
        Assert.NotNull(ChatRequestValidator.Validate(Request("123456", []), 5, Options));
    }

    [Fact]
    public void RejectsTooManyLongEmptyOrNullHints()
    {
        Assert.NotNull(ChatRequestValidator.Validate(Request("roles", ["one", "two", "three"]), 20, Options));
        Assert.NotNull(ChatRequestValidator.Validate(Request("roles", ["123456789"]), 20, Options));
        Assert.NotNull(ChatRequestValidator.Validate(Request("roles", [" "]), 20, Options));
        Assert.NotNull(ChatRequestValidator.Validate(Request("roles", [null!]), 20, Options));
        Assert.NotNull(ChatRequestValidator.Validate(Request("roles", null!), 20, Options));
    }

    [Fact]
    public void RequiresMessageAndEnvironment()
    {
        Assert.NotNull(ChatRequestValidator.Validate(Request(" ", []), 20, Options));
        Assert.NotNull(ChatRequestValidator.Validate(new ChatRequest { Message = "roles" }, 20, Options));
    }

    private static ChatRequest Request(string message, IReadOnlyList<string> hints) =>
        new() { Message = message, EnvironmentId = "environment", PluginHints = hints };
}
