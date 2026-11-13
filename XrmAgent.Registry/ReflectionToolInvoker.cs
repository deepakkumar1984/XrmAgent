using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;

namespace XrmAgent.Registry;

/// <summary>Resolves a fresh scoped tool instance after the pipeline has authorized the call.</summary>
public sealed class ReflectionToolInvoker(IServiceProvider services, IToolRegistry registry) : IToolInvoker
{
    public async Task<ToolResult> InvokeAsync(ToolDescriptor tool, ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(registry.GetRequiredTool(invocation.ToolName), tool)) throw new ToolValidationException("Tool does not match the approved catalog.");
        ToolSchema.ValidateArguments(tool.ArgumentSchema, invocation.Arguments);
        var parameters = tool.ImplementationMethod.GetParameters();
        var arguments = new object?[parameters.Length];
        try
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter.ParameterType == typeof(CancellationToken)) { arguments[i] = cancellationToken; continue; }
                var value = invocation.Arguments.GetProperty(parameter.Name!);
                var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
                arguments[i] = value.ValueKind == JsonValueKind.Null ? null :
                    type == typeof(int) ? checked((int)ToolSchema.ReadInt64(value)) :
                    type == typeof(long) ? ToolSchema.ReadInt64(value) : value.Deserialize(parameter.ParameterType);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new ToolValidationException("Tool arguments cannot be bound.", ex);
        }

        try
        {
            var instance = services.GetRequiredService(tool.ImplementationType);
            var returned = tool.ImplementationMethod.Invoke(instance, arguments);
            var result = returned switch
            {
                Task<ToolResult> task => await task,
                ValueTask<ToolResult> task => await task,
                _ => throw new InvalidOperationException("Invalid tool return value.")
            };
            return result ?? throw new InvalidOperationException("Tool returned no result.");
        }
        catch (TargetInvocationException ex) when (ex.InnerException is OperationCanceledException && cancellationToken.IsCancellationRequested)
        { throw new OperationCanceledException(cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            throw new ToolExecutionException("tool_execution_failed", "The tool execution failed.",
                ex is TargetInvocationException { InnerException: not null } target ? target.InnerException! : ex);
        }
    }
}
