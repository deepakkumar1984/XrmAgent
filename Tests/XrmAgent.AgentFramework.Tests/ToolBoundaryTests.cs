using System.Reflection;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class ToolBoundaryTests
{
    [Fact]
    public void RuntimeAndPipelinePorts_AreOwnedByCore()
    {
        Assert.Equal(typeof(ToolDescriptor).Assembly, typeof(IToolExecutionPipeline).Assembly);
        Assert.Equal(typeof(ToolDescriptor).Assembly, typeof(IAssistantRuntime).Assembly);
        Assert.Equal(typeof(ToolDescriptor).Assembly, typeof(IAssistantTool).Assembly);
        Assert.NotEqual(typeof(ToolExecutionPipeline).Assembly, typeof(IToolExecutionPipeline).Assembly);
    }

    [Fact]
    public void ValidateAndCanonicalize_RejectsUnknownPropertiesAndSortsValidProperties()
    {
        var validator = new ToolArgumentValidator(new AgentOptions
        {
            MaxToolArgumentBytes = 1_000
        });
        var descriptor = CreateDescriptor(
            """{"type":"object","properties":{"a":{"type":"integer"},"b":{"type":"string"}},"required":["a"],"additionalProperties":false}""");

        using var validDocument = JsonDocument.Parse("""{"b":"value","a":1}""");
        var canonical = validator.ValidateAndCanonicalize(descriptor, validDocument.RootElement);

        Assert.Equal("""{"a":1,"b":"value"}""", canonical.GetRawText());

        using var invalidDocument = JsonDocument.Parse("""{"a":1,"extra":true}""");
        Assert.Throws<ToolValidationException>(
            () => validator.ValidateAndCanonicalize(descriptor, invalidDocument.RootElement));
    }

    [Fact]
    public void Sanitize_RemovesSensitiveFieldsRecursively()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions
        {
            MaxToolResultBytes = 1_000
        });
        using var document = JsonDocument.Parse(
            """{"name":"safe","apiKey":"hidden","nested":{"connectionString":"hidden","value":2}}""");

        var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Success, document.RootElement));

        Assert.Equal("""{"name":"safe","nested":{"value":2}}""", result.Data!.Value.GetRawText());
    }

    [Fact]
    public void Sanitize_ReplacesOversizedResultsWithABoundedEnvelope()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions
        {
            MaxToolResultBytes = AgentOptions.MinimumToolResultBytes
        });
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { value = new string('x', 1_000) }));

        var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Success, document.RootElement));

        Assert.True(result.IsTruncated);
        Assert.Null(result.Data);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(result, XrmJson.Options).Length <= AgentOptions.MinimumToolResultBytes);
    }

    [Fact]
    public void Sanitize_BoundsAnEnvelopeWithNoDataAndUntrustedMetadata()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions { MaxToolResultBytes = AgentOptions.MinimumToolResultBytes });
        var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Failed, errorCode: new string('s', 5_000), continuationToken: new string('t', 5_000)));

        Assert.Equal("tool_execution_failed", result.ErrorCode);
        Assert.Null(result.ContinuationToken);
        Assert.True(result.IsTruncated);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(result, XrmJson.Options).Length <= AgentOptions.MinimumToolResultBytes);
    }

    [Fact]
    public void Sanitize_FallbackFitsForEveryStatusAndRetainsApprovalId()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions { MaxToolResultBytes = AgentOptions.MinimumToolResultBytes });
        using var data = JsonDocument.Parse(JsonSerializer.Serialize(new { text = new string('x', 2_000) }));
        var approvalId = Guid.NewGuid();
        foreach (var status in Enum.GetValues<ToolResultStatus>())
        {
            var result = sanitizer.Sanitize(new ToolResult(status, data.RootElement, "tool_execution_failed",
                new string('t', 1_000), approvalId: approvalId));
            Assert.True(result.IsTruncated);
            Assert.Equal(approvalId, result.ApprovalId);
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(result, XrmJson.Options).Length <= AgentOptions.MinimumToolResultBytes);
        }
    }

    [Fact]
    public void Sanitize_OmitsDuplicateOrExcessivelyNestedResultData()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions { MaxToolResultBytes = 256 });
        using var duplicate = JsonDocument.Parse("""{"name":"first","name":"second"}""");
        var nestedJson = string.Concat(Enumerable.Repeat("[", 40)) + "1" + string.Concat(Enumerable.Repeat("]", 40));
        using var nested = JsonDocument.Parse(nestedJson, new JsonDocumentOptions { MaxDepth = 64 });
        foreach (var data in new[] { duplicate.RootElement, nested.RootElement })
        {
            var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Success, data));
            Assert.Null(result.Data);
            Assert.True(result.IsTruncated);
            Assert.True(JsonSerializer.SerializeToUtf8Bytes(result, XrmJson.Options).Length <= 256);
        }
    }

    [Fact]
    public void Sanitize_OmitsVeryLargeDataWithABoundedFallback()
    {
        var sanitizer = new ToolResultSanitizer(new AgentOptions { MaxToolResultBytes = 256 });
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(new { text = new string('x', 1_000_000) }));
        var result = sanitizer.Sanitize(new ToolResult(ToolResultStatus.Success, document.RootElement));

        Assert.Null(result.Data);
        Assert.True(result.IsTruncated);
        Assert.True(JsonSerializer.SerializeToUtf8Bytes(result, XrmJson.Options).Length <= 256);
    }

    private static ToolDescriptor CreateDescriptor(string schema)
    {
        using var document = JsonDocument.Parse(schema);
        var method = typeof(ToolBoundaryTests).GetMethod(
            nameof(ExampleTool),
            BindingFlags.Static | BindingFlags.NonPublic)!;

        return new ToolDescriptor(
            "test_tool",
            "test_plugin",
            "Test tool",
            document.RootElement,
            typeof(ToolBoundaryTests),
            method,
            ToolOperationKind.Read,
            "Test.Read",
            requiresApproval: false,
            timeoutSeconds: 30);
    }

    private static Task<ToolResult> ExampleTool(int a, string? b, CancellationToken cancellationToken) =>
        Task.FromResult(new ToolResult(ToolResultStatus.Success));
}
