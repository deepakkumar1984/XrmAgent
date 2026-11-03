using System.Reflection;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class ToolSchemaTests
{
    [Theory]
    [InlineData("""{"type":"object","additionalProperties":false,"$ref":"#/$defs/x"}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"anyOf":[]}""")]
    [InlineData("""{"type":"object","additionalProperties":true}""")]
    [InlineData("""{"type":"object"}""")]
    [InlineData("""{"type":["object","null"],"additionalProperties":false}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"properties":{"x":{"type":"string","format":"uuid"}}}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"required":["missing"]}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"properties":{"x":{"type":["string","integer"]}}}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"properties":{"x":{"type":"array"}}}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"properties":{"x":{"type":"string","minLength":3,"maxLength":2}}}""")]
    [InlineData("""{"type":"object","additionalProperties":false,"properties":{"x":{"type":"number","enum":[1,1.0]}}}""")]
    public void DescriptorRejectsUnsupportedOrInvalidSchemas(string schema) =>
        Assert.Throws<ToolValidationException>(() => Descriptor(schema));

    [Theory]
    [InlineData("""{"limit":1}""", true)]
    [InlineData("""{"limit":null}""", true)]
    [InlineData("""{"limit":"1"}""", false)]
    [InlineData("""{"limit":1.5}""", false)]
    [InlineData("""{"limit":1,"extra":true}""", false)]
    public void NullableUnionValidatesValueAndUnknownProperties(string json, bool valid)
    {
        var schema = """{"type":"object","additionalProperties":false,"properties":{"limit":{"type":["integer","null"]}},"required":["limit"]}""";
        Validate(schema, json, valid);
    }

    [Fact]
    public void NestedAndEscapedDuplicateKeysAreRejectedBeforeCanonicalization()
    {
        var schema = """{"type":"object","additionalProperties":false,"properties":{"items":{"type":"array","items":{"type":"object","additionalProperties":false,"properties":{"id":{"type":"integer"}}}}}}""";
        Validate(schema, """{"items":[{"id":1,"\u0069d":2}]}""", false);
        using var duplicate = JsonDocument.Parse("""{"a":1,"a":2}""");
        Assert.Throws<ToolValidationException>(() => new ToolArgumentValidator(new AgentOptions()).Canonicalize(duplicate.RootElement));
    }

    [Theory]
    [InlineData("9007199254740992", true)]
    [InlineData("9007199254740993", false)]
    [InlineData("9007199254740992.0000000000000000001", false)]
    [InlineData("1e1001", false)]
    public void NumericBoundsUseExactBoundedPrecision(string value, bool valid)
    {
        var schema = """{"type":"object","additionalProperties":false,"properties":{"n":{"type":"number","maximum":9007199254740992}},"required":["n"]}""";
        Validate(schema, $"{{\"n\":{value}}}", valid);
    }

    [Fact]
    public void StringLengthCountsUnicodeScalars()
    {
        var schema = """{"type":"object","additionalProperties":false,"properties":{"name":{"type":"string","maxLength":1}},"required":["name"]}""";
        Validate(schema, """{"name":"😀"}""", true);
        Validate(schema, """{"name":"😀a"}""", false);
    }

    [Fact]
    public void CanonicalizationSortsNamesButPreservesNumericLexemes()
    {
        var validator = new ToolArgumentValidator(new AgentOptions());
        using var first = JsonDocument.Parse("""{"b":1.0,"a":"é"}""");
        using var second = JsonDocument.Parse("""{"a":"é","b":1}""");
        Assert.Equal("""{"a":"\u00E9","b":1.0}""", validator.Canonicalize(first.RootElement).GetRawText());
        Assert.NotEqual(validator.Canonicalize(first.RootElement).GetRawText(), validator.Canonicalize(second.RootElement).GetRawText());
    }

    [Fact]
    public void CanonicalizedUnicodeExpansionIsAlsoBounded()
    {
        var schema = """{"type":"object","additionalProperties":false,"properties":{"x":{"type":"string"}},"required":["x"]}""";
        using var document = JsonDocument.Parse("""{"x":"éé"}""");
        var validator = new ToolArgumentValidator(new AgentOptions { MaxToolArgumentBytes = 15 });
        Assert.Throws<ToolValidationException>(() => validator.ValidateAndCanonicalize(Descriptor(schema), document.RootElement));
    }

    private static void Validate(string schema, string json, bool valid)
    {
        var descriptor = Descriptor(schema);
        using var document = JsonDocument.Parse(json);
        var validator = new ToolArgumentValidator(new AgentOptions());
        if (valid) validator.ValidateAndCanonicalize(descriptor, document.RootElement);
        else Assert.Throws<ToolValidationException>(() => validator.ValidateAndCanonicalize(descriptor, document.RootElement));
    }

    private static ToolDescriptor Descriptor(string schema)
    {
        using var document = JsonDocument.Parse(schema);
        var method = typeof(ToolSchemaTests).GetMethod(nameof(Method), BindingFlags.NonPublic | BindingFlags.Static)!;
        return new ToolDescriptor("example", "plugin", "Example", document.RootElement,
            typeof(ToolSchemaTests), method, ToolOperationKind.Read, "Test.Read", false, 30);
    }

    private static void Method() { }
}
