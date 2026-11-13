using System.Reflection;
using System.Text.Json;
using XrmAgent.Core.Attributes;
using XrmAgent.Core.Models;

namespace XrmAgent.Registry;

internal static class ToolDiscoveryService
{
    internal static IEnumerable<ToolDescriptor> Discover(PluginDescriptor plugin, Type type)
    {
        if (!type.IsPublic || type.IsAbstract || type.ContainsGenericParameters || !type.IsClass)
            throw new InvalidOperationException("Tool type must be a public, concrete, non-generic class.");
        var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<AgentToolAttribute>(inherit: false) is not null).ToArray();
        foreach (var method in methods)
        {
            var attr = method.GetCustomAttribute<AgentToolAttribute>()!;
            if (method.IsStatic || method.IsGenericMethod || method.IsSpecialName ||
                type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static).Count(m => m.Name == method.Name) != 1 ||
                (method.ReturnType != typeof(Task<ToolResult>) && method.ReturnType != typeof(ValueTask<ToolResult>)))
                throw new InvalidOperationException("Tool method has an unsupported or ambiguous signature.");
            if (string.IsNullOrWhiteSpace(attr.Name) || attr.Name.Length > 256 || !attr.Name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ||
                string.IsNullOrWhiteSpace(attr.Description) || string.IsNullOrWhiteSpace(attr.RequiredPolicy) ||
                string.IsNullOrWhiteSpace(attr.Category) || !plugin.Categories.Contains(attr.Category, StringComparer.Ordinal) ||
                attr.OperationKind is not (ToolOperationKind.Read or ToolOperationKind.Write) || attr.TimeoutSeconds <= 0 ||
                (attr.OperationKind == ToolOperationKind.Write && !attr.RequiresApproval))
                throw new InvalidOperationException("Tool metadata or operation policy is invalid.");

            var properties = new Dictionary<string, object>();
            var required = new List<string>();
            var cancellationCount = 0;
            foreach (var parameter in method.GetParameters())
            {
                if (parameter.ParameterType == typeof(CancellationToken))
                {
                    if (++cancellationCount > 1 || parameter.HasDefaultValue) throw new InvalidOperationException("Invalid cancellation parameter.");
                    continue;
                }
                if (parameter.Name is null || parameter.ParameterType.IsByRef || parameter.IsOut || parameter.IsOptional ||
                    parameter.GetCustomAttribute<ParamArrayAttribute>() is not null)
                    throw new InvalidOperationException("Tool parameters must be explicit required values.");
                var valueType = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
                var jsonType = valueType == typeof(string) ? "string" : valueType == typeof(bool) ? "boolean" :
                    valueType == typeof(int) || valueType == typeof(long) ? "integer" :
                    valueType == typeof(decimal) || valueType == typeof(double) ? "number" : null;
                if (jsonType is null) throw new InvalidOperationException("Unsupported tool parameter type.");
                var nullable = Nullable.GetUnderlyingType(parameter.ParameterType) is not null ||
                    (valueType == typeof(string) && new NullabilityInfoContext().Create(parameter).ReadState == NullabilityState.Nullable);
                var schema = new Dictionary<string, object> { ["type"] = nullable ? new[] { jsonType, "null" } : jsonType };
                if (valueType == typeof(int)) { schema["minimum"] = int.MinValue; schema["maximum"] = int.MaxValue; }
                if (valueType == typeof(long)) { schema["minimum"] = long.MinValue; schema["maximum"] = long.MaxValue; }
                if (valueType == typeof(decimal)) { schema["minimum"] = decimal.MinValue; schema["maximum"] = decimal.MaxValue; }
                if (valueType == typeof(double)) { schema["minimum"] = double.MinValue; schema["maximum"] = double.MaxValue; }
                properties.Add(parameter.Name, schema);
                required.Add(parameter.Name);
            }
            var schemaJson = JsonSerializer.SerializeToElement(new { type = "object", properties, required, additionalProperties = false });
            yield return new ToolDescriptor(attr.Name, plugin.Id, attr.Description, schemaJson, type, method,
                attr.OperationKind, attr.RequiredPolicy, attr.RequiresApproval, attr.TimeoutSeconds, attr.Category);
        }
    }
}
