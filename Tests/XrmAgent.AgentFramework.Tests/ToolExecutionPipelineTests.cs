using System.Reflection;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Attributes;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tests;

public sealed class ToolExecutionPipelineTests
{
    private static readonly PluginExecutionContext Context = new("tenant", "caller", "environment", "correlation");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisabledWriteIsAuditedWithoutAuthorizationApprovalReservationOrInvocation(bool requiresApproval)
    {
        var fixture = new Fixture(ToolOperationKind.Write, requiresApproval);

        var result = await fixture.Pipeline.ExecuteAsync(Invocation(), Context);

        Assert.Equal(ToolResultStatus.Forbidden, result.Status);
        Assert.Equal("writes_disabled", result.ErrorCode);
        Assert.Equal(0, fixture.Authorization.CheckCount);
        Assert.Equal(0, fixture.Invoker.CallCount);
        Assert.Single(fixture.Audit.Results);
        Assert.Equal(ToolResultStatus.Forbidden, fixture.Audit.Results[0].Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadStillRequiresExecutionAuthorization(bool denied)
    {
        var fixture = new Fixture(ToolOperationKind.Read, requiresApproval: false, denied);

        var result = await fixture.Pipeline.ExecuteAsync(Invocation(), Context);

        Assert.Equal(1, fixture.Authorization.CheckCount);
        Assert.Equal(denied ? ToolResultStatus.Forbidden : ToolResultStatus.Success, result.Status);
        Assert.Equal(denied ? 0 : 1, fixture.Invoker.CallCount);
        Assert.Single(fixture.Audit.Results);
    }

    [Fact]
    public async Task DisabledWritePropagatesAuditFailureWithoutRetryingOrInvoking()
    {
        var fixture = new Fixture(ToolOperationKind.Write, requiresApproval: false);
        fixture.Audit.Fail = true;

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Pipeline.ExecuteAsync(Invocation(), Context));

        Assert.Equal(1, fixture.Audit.Attempts);
        Assert.Equal(0, fixture.Invoker.CallCount);
    }

    [Fact]
    public async Task InvalidAttemptsConsumeThePerTurnCallBudget()
    {
        var fixture = new Fixture(ToolOperationKind.Read, requiresApproval: false, options: new AgentOptions { MaxToolCallsPerTurn = 1 });
        using var invalid = JsonDocument.Parse("""{"unknown":true}""");
        var first = await fixture.Pipeline.ExecuteAsync(new ToolInvocation(Guid.NewGuid(), "example", invalid.RootElement, "conversation"), Context);
        var second = await fixture.Pipeline.ExecuteAsync(Invocation(), Context);

        Assert.Equal(ToolResultStatus.ValidationFailed, first.Status);
        Assert.Equal("execution_budget_exhausted", second.ErrorCode);
        Assert.Equal(0, fixture.Authorization.CheckCount);
        Assert.Equal(0, fixture.Invoker.CallCount);
    }

    [Theory]
    [InlineData("{bad")]
    [InlineData("{\"value\":")]
    public async Task MalformedRawJsonConsumesBudgetWithoutReachingTheInvoker(string input)
    {
        var fixture = new Fixture(ToolOperationKind.Read, requiresApproval: false, options: new AgentOptions { MaxToolCallsPerTurn = 1 });
        var first = await fixture.Pipeline.ExecuteRawAsync(Guid.NewGuid(), "example", System.Text.Encoding.UTF8.GetBytes(input), "conversation", Context);
        var second = await fixture.Pipeline.ExecuteAsync(Invocation(), Context);

        Assert.Equal(ToolResultStatus.ValidationFailed, first.Status);
        Assert.Equal("execution_budget_exhausted", second.ErrorCode);
        Assert.Equal(0, fixture.Invoker.CallCount);
    }

    [Fact]
    public async Task OversizedRawJsonConsumesBudgetWithoutBeingParsed()
    {
        var fixture = new Fixture(ToolOperationKind.Read, requiresApproval: false,
            options: new AgentOptions { MaxToolCallsPerTurn = 1, MaxToolArgumentBytes = 2 });
        var first = await fixture.Pipeline.ExecuteRawAsync(Guid.NewGuid(), "example", "123"u8.ToArray(), "conversation", Context);
        var second = await fixture.Pipeline.ExecuteAsync(Invocation(), Context);

        Assert.Equal(ToolResultStatus.ValidationFailed, first.Status);
        Assert.Equal("execution_budget_exhausted", second.ErrorCode);
        Assert.Equal(0, fixture.Invoker.CallCount);
    }

    [Fact]
    public async Task PendingReadApprovalRetainsItsPublicReferenceWithoutInvoking()
    {
        var approvalId = Guid.NewGuid();
        var fixture = new Fixture(ToolOperationKind.Read, requiresApproval: true, approval: new PendingApproval(approvalId));
        var result = await fixture.Pipeline.ExecuteAsync(Invocation(), Context);

        Assert.Equal(ToolResultStatus.ApprovalRequired, result.Status);
        Assert.Equal(approvalId, result.ApprovalId);
        Assert.Equal(0, fixture.Invoker.CallCount);
    }

    [Fact]
    public void ToolClassificationMustBeExplicitAndHaveAValidValue()
    {
        Assert.Equal(ToolOperationKind.Unspecified, new AgentToolAttribute().OperationKind);
        Assert.Equal(0, (int)ToolOperationKind.Read);
        Assert.Equal(1, (int)ToolOperationKind.Write);
        Assert.Throws<ArgumentOutOfRangeException>(() => Descriptor(ToolOperationKind.Unspecified, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => Descriptor((ToolOperationKind)42, false));
        Assert.False(ToolOperationPolicy.IsAllowed(ToolOperationKind.Unspecified));
        Assert.False(ToolOperationPolicy.IsAllowed((ToolOperationKind)42));
    }

    private static ToolInvocation Invocation()
    {
        using var document = JsonDocument.Parse("{}");
        return new ToolInvocation(Guid.NewGuid(), "example", document.RootElement, "conversation");
    }

    private static ToolDescriptor Descriptor(ToolOperationKind kind, bool requiresApproval)
    {
        using var document = JsonDocument.Parse("""{"type":"object","properties":{},"additionalProperties":false}""");
        var method = typeof(ToolExecutionPipelineTests).GetMethod(nameof(ExampleTool), BindingFlags.NonPublic | BindingFlags.Static)!;
        return new ToolDescriptor("example", "plugin", "Example operation", document.RootElement,
            typeof(ToolExecutionPipelineTests), method, kind, "Test.Policy", requiresApproval, 30);
    }

    private static void ExampleTool() { }

    private sealed class Fixture
    {
        internal Fixture(ToolOperationKind kind, bool requiresApproval, bool denied = false, AgentOptions? options = null,
            IApprovalService? approval = null)
        {
            Authorization = new TestAuthorization { Denied = denied };
            Audit = new TestAudit();
            Invoker = new TestInvoker();
            options ??= new AgentOptions();
            Pipeline = new ToolExecutionPipeline(new TestRegistry(Descriptor(kind, requiresApproval)), Authorization,
                approval ?? new UnusedApproval(), new UnusedIdempotency(), Invoker, Audit,
                new ToolArgumentValidator(options), new ToolResultSanitizer(options), new ToolExecutionBudget(options), options);
        }

        internal ToolExecutionPipeline Pipeline { get; }
        internal TestAuthorization Authorization { get; }
        internal TestAudit Audit { get; }
        internal TestInvoker Invoker { get; }
    }

    private sealed class TestRegistry(ToolDescriptor descriptor) : IToolRegistry
    {
        public IReadOnlyList<PluginDescriptor> GetPlugins() => [];
        public IReadOnlyList<ToolDescriptor> GetTools() => [descriptor];
        public ToolDescriptor GetRequiredTool(string name) => name == descriptor.Name ? descriptor : throw new KeyNotFoundException();
    }

    private sealed class TestAuthorization : IToolAuthorizationService
    {
        internal bool Denied { get; init; }
        internal int CheckCount { get; private set; }
        public Task<bool> IsAuthorizedAsync(ToolDescriptor tool, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The pipeline must use execution authorization.");
        public Task AuthorizeAsync(ToolDescriptor tool, PluginExecutionContext context, CancellationToken cancellationToken = default)
        {
            CheckCount++;
            if (Denied) throw new UnauthorizedAccessException();
            return Task.CompletedTask;
        }
    }

    private sealed class TestInvoker : IToolInvoker
    {
        internal int CallCount { get; private set; }
        public Task<ToolResult> InvokeAsync(ToolDescriptor tool, ToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new ToolResult(ToolResultStatus.Success));
        }
    }

    private sealed class TestAudit : IAuditWriter
    {
        internal List<ToolResult> Results { get; } = [];
        internal bool Fail { get; set; }
        internal int Attempts { get; private set; }
        public Task WriteAsync(ToolInvocation invocation, ToolResult result, PluginExecutionContext context, CancellationToken cancellationToken = default)
        {
            Attempts++;
            if (Fail) throw new UnauthorizedAccessException("Audit unavailable.");
            Results.Add(result);
            return Task.CompletedTask;
        }
    }

    private sealed class UnusedApproval : IApprovalService
    {
        public Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<ApprovalRequest> DecideAsync(Guid id, ApprovalDecision decision, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<ApprovalRequest> RequireApprovalAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Disabled writes must not create approvals.");
    }

    private sealed class UnusedIdempotency : IIdempotencyStore
    {
        public Task<bool> TryBeginAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new InvalidOperationException("Disabled writes must not reserve operations.");
        public Task CompleteAsync(ToolInvocation invocation, ToolResult result, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }

    private sealed class PendingApproval(Guid id) : IApprovalService
    {
        public Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ApprovalRequest> DecideAsync(Guid approvalId, ApprovalDecision decision, PluginExecutionContext context, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ApprovalRequest> RequireApprovalAsync(ToolInvocation invocation, PluginExecutionContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ApprovalRequest(id, "hash", context.TenantId, context.CallerId, context.EnvironmentId,
                DateTimeOffset.UtcNow.AddMinutes(1), ApprovalDecision.Pending, false));
    }
}
