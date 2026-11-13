using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Attributes;
using XrmAgent.Core.Exceptions;
using XrmAgent.Core.Models;
using XrmAgent.Registry;

namespace XrmAgent.Registry.Tests;

public sealed class RegistryTests
{
    private static ApprovedPluginManifest Manifest(string id = "demo") => new(1, 1, id, "1.0", "Demo plugin",
        typeof(DemoPlugin).Assembly.GetName().Name!, typeof(DemoPlugin).FullName!, ["Demo"], ["example"]);

    [Fact]
    public async Task ApprovedToolRunsThroughPipelineWithScopedInstancesAndInjectedCancellation()
    {
        var services = new ServiceCollection();
        var registry = new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(services);
        Assert.Single(registry.GetTools());
        Assert.Throws<ToolValidationException>(() => registry.GetRequiredTool("DEMO_READ"));
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var firstScope = provider.CreateAsyncScope();
        await using var secondScope = provider.CreateAsyncScope();
        var first = firstScope.ServiceProvider.GetRequiredService<IToolInvoker>();
        var second = secondScope.ServiceProvider.GetRequiredService<IToolInvoker>();
        var tool = registry.GetRequiredTool("demo_read");
        var context = new PluginExecutionContext("tenant", "caller", "env", "correlation");
        var options = new AgentOptions();
        var pipeline = new ToolExecutionPipeline(registry, new Allow(), new UnusedApproval(), new UnusedIdempotency(), first,
            new Audit(), new ToolArgumentValidator(options), new ToolResultSanitizer(options), new ToolExecutionBudget(options), options);
        var invocation = Invocation("demo_read", "{\"count\":3,\"label\":null}");
        var result = await pipeline.ExecuteAsync(invocation, context);
        Assert.Equal(ToolResultStatus.Success, result.Status);
        Assert.Equal(3, result.Data!.Value.GetProperty("count").GetInt32());
        var exponentResult = await pipeline.ExecuteAsync(Invocation("demo_read", "{\"count\":3e0,\"label\":null}"), context);
        Assert.Equal(3, exponentResult.Data!.Value.GetProperty("count").GetInt32());
        var function = new AgentToolAdapter(pipeline).CreateFunction(tool, context, "conversation");
        var correlated = await function.InvokeRawAsync(System.Text.Encoding.UTF8.GetBytes("{\"count\":3,\"label\":null}"), "provider-call-1");
        Assert.Equal("provider-call-1", correlated.ProviderCallId);
        await Assert.ThrowsAsync<ArgumentException>(() => function.InvokeRawAsync(System.Text.Encoding.UTF8.GetBytes("{}"), "invalid id"));
        var secondResult = await second.InvokeAsync(tool, invocation);
        Assert.NotEqual(result.Data.Value.GetProperty("instance").GetString(), secondResult.Data!.Value.GetProperty("instance").GetString());
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.InvokeAsync(tool, invocation, cancelled.Token));
    }

    [Fact]
    public async Task InvalidArgumentsAndPluginExceptionsStayInsideSafeBoundaries()
    {
        var services = new ServiceCollection();
        var registry = new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var invoker = scope.ServiceProvider.GetRequiredService<IToolInvoker>();
        var tool = registry.GetRequiredTool("demo_read");
        await Assert.ThrowsAsync<ToolValidationException>(() => invoker.InvokeAsync(tool, Invocation("demo_read", "{\"count\":2147483648,\"label\":null}")));
        var error = await Assert.ThrowsAsync<ToolExecutionException>(() => invoker.InvokeAsync(tool, Invocation("demo_read", "{\"count\":-1,\"label\":null}")));
        Assert.DoesNotContain("private exception", error.Message);
    }

    [Fact]
    public void BadManifestsDuplicatesSignaturesAndRegistrationsFailStartup()
    {
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest() with { HostContractVersion = 2 }, new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(new ServiceCollection()));
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest("other"), new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(new ServiceCollection()));
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), typeof(DemoTools)).Add(Manifest(), new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(new ServiceCollection()));
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), typeof(BadTools)).BuildAndRegister(new ServiceCollection()));
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), typeof(MissingTools)).BuildAndRegister(new ServiceCollection()));
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest() with { AssemblyName = "other" }, new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(new ServiceCollection()));
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), typeof(DemoTools)).Add(Manifest("DEMO"), new DemoPlugin(), typeof(DemoTools)).BuildAndRegister(new ServiceCollection()));
    }

    [Theory]
    [InlineData(typeof(DuplicateNames))]
    [InlineData(typeof(OverloadedTools))]
    [InlineData(typeof(UntrustedContextTools))]
    [InlineData(typeof(SynchronousTools))]
    public void UnsafeMethodDefinitionsFailDiscovery(Type toolType)
    {
        Assert.Throws<InvalidOperationException>(() => new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(), toolType).BuildAndRegister(new ServiceCollection()));
    }

    [Fact]
    public void MissingConstructorDependencyFailsServiceProviderValidation()
    {
        var services = new ServiceCollection();
        new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(registerExtras: true), typeof(BadDependencyTool)).BuildAndRegister(services);
        Assert.Throws<AggregateException>(() => services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }));
    }

    [Fact]
    public async Task DiscoveredWriteStillCannotPassTheReadOnlyPipeline()
    {
        var services = new ServiceCollection();
        var registry = new PluginCatalogBuilder().Add(Manifest(), new DemoPlugin(registerWrites: true), typeof(WriteTools)).BuildAndRegister(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var options = new AgentOptions();
        var pipeline = new ToolExecutionPipeline(registry, new Allow(), new UnusedApproval(), new UnusedIdempotency(),
            scope.ServiceProvider.GetRequiredService<IToolInvoker>(), new Audit(), new ToolArgumentValidator(options),
            new ToolResultSanitizer(options), new ToolExecutionBudget(options), options);
        var result = await pipeline.ExecuteAsync(Invocation("demo_write", "{}"), new PluginExecutionContext("tenant", "caller", "env", "correlation"));
        Assert.Equal(ToolResultStatus.Forbidden, result.Status);
        Assert.Equal("writes_disabled", result.ErrorCode);
    }

    private static ToolInvocation Invocation(string name, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new ToolInvocation(Guid.NewGuid(), name, doc.RootElement, "conversation");
    }
    private sealed class Allow : IToolAuthorizationService { public Task AuthorizeAsync(ToolDescriptor d, PluginExecutionContext c, CancellationToken t = default) => Task.CompletedTask; public Task<bool> IsAuthorizedAsync(ToolDescriptor d, PluginExecutionContext c, CancellationToken t = default) => Task.FromResult(true); }
    private sealed class UnusedApproval : IApprovalService
    {
        public Task<ApprovalRequest> RequireApprovalAsync(ToolInvocation i, PluginExecutionContext c, CancellationToken t = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(PluginExecutionContext c, CancellationToken t = default) => throw new NotSupportedException();
        public Task<ApprovalRequest> DecideAsync(Guid id, ApprovalDecision d, PluginExecutionContext c, CancellationToken t = default) => throw new NotSupportedException();
    }
    private sealed class UnusedIdempotency : IIdempotencyStore
    {
        public Task<bool> TryBeginAsync(ToolInvocation i, PluginExecutionContext c, CancellationToken t = default) => throw new NotSupportedException();
        public Task CompleteAsync(ToolInvocation i, ToolResult r, PluginExecutionContext c, CancellationToken t = default) => throw new NotSupportedException();
    }
    private sealed class Audit : IAuditWriter { public Task WriteAsync(ToolInvocation i, ToolResult r, PluginExecutionContext c, CancellationToken t = default) => Task.CompletedTask; }
}

public sealed class DemoPlugin(bool registerExtras = false, bool registerWrites = false) : IPlugin
{
    public PluginDescriptor Describe() => new("demo", "1.0", "Demo plugin", ["Demo"], ["example"]);
    public void RegisterServices(IServiceCollection services)
    {
        services.AddScoped<DemoTools>();
        if (registerExtras) services.AddScoped<BadDependencyTool>();
        if (registerWrites) services.AddScoped<WriteTools>();
    }
}

public sealed class DemoTools
{
    private readonly string _instance = Guid.NewGuid().ToString();
    [AgentTool(Name = "demo_read", Description = "Read demo", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> Read(int count, string? label, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (count < 0) throw new InvalidOperationException("private exception");
        return Task.FromResult(new ToolResult(ToolResultStatus.Success, JsonSerializer.SerializeToElement(new { count, label, instance = _instance })));
    }
    public Task<ToolResult> NotATool() => throw new NotSupportedException();
}

public sealed class BadTools
{
    [AgentTool(Name = "bad", Description = "Bad", Category = "Demo", RequiredPolicy = "Demo.Read")]
    public Task<ToolResult> Invalid(PluginExecutionContext identity) => throw new NotSupportedException();
}

public sealed class MissingTools
{
    [AgentTool(Name = "missing", Description = "Missing", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> Read() => throw new NotSupportedException();
}

public sealed class DuplicateNames
{
    [AgentTool(Name = "same", Description = "One", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> First() => throw new NotSupportedException();
    [AgentTool(Name = "SAME", Description = "Two", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> Second() => throw new NotSupportedException();
}
public sealed class OverloadedTools
{
    [AgentTool(Name = "overload", Description = "One", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> Read(int x) => throw new NotSupportedException();
    public Task<ToolResult> Read(string x) => throw new NotSupportedException();
}
public sealed class UntrustedContextTools
{
    [AgentTool(Name = "identity", Description = "One", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> Read(PluginExecutionContext identity) => throw new NotSupportedException();
}
public sealed class SynchronousTools
{
    [AgentTool(Name = "sync", Description = "One", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public ToolResult Read() => throw new NotSupportedException();
}
public sealed class UnregisteredDependency { public Task<ToolResult> Read() => throw new NotSupportedException(); }
public sealed class BadDependencyTool(UnregisteredDependency dependency)
{
    [AgentTool(Name = "dependency", Description = "One", Category = "Demo", RequiredPolicy = "Demo.Read", OperationKind = ToolOperationKind.Read)]
    public Task<ToolResult> Read() => dependency.Read();
}
public sealed class WriteTools
{
    [AgentTool(Name = "demo_write", Description = "Write", Category = "Demo", RequiredPolicy = "Demo.Write", OperationKind = ToolOperationKind.Write, RequiresApproval = true)]
    public Task<ToolResult> Write() => throw new InvalidOperationException("Write must never execute.");
}
