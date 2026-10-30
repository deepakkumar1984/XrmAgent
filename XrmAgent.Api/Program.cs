using Microsoft.AspNetCore.Authentication.JwtBearer;
using XrmAgent.AgentFramework;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Api.Endpoints;
using XrmAgent.Api.Middleware;
using XrmAgent.Api.Security;
using XrmAgent.Api.Services;
using XrmAgent.Core.Abstractions;

var builder = WebApplication.CreateBuilder(args);
var jwtOptions = JwtAuthenticationOptions.FromConfiguration(builder.Configuration);

// API callers must always authenticate. A missing or invalid bearer token is rejected before an
// endpoint can resolve an execution context or invoke an agent.
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = jwtOptions.Authority;
        options.Audience = jwtOptions.Audience;
        options.RequireHttpsMetadata = true;
        options.MapInboundClaims = false;
    });
builder.Services.AddAuthorization();
builder.Services.AddHttpContextAccessor();
builder.Services.AddXrmAgentFramework(builder.Configuration);

// Both registrations resolve to the same scoped object, ensuring Core and endpoints observe the
// exact environment selection that was validated against the caller's claims.
builder.Services.AddScoped<HttpExecutionContextAccessor>();
builder.Services.AddScoped<IExecutionContextAccessor>(
    serviceProvider => serviceProvider.GetRequiredService<HttpExecutionContextAccessor>());

// Registry, Router, and Infrastructure are not implemented yet. These registrations make their
// dependent routes fail closed with a clear 503 rather than silently accepting a partial setup.
builder.Services.AddScoped<IConversationStore>(_ => throw ApiServiceUnavailableException.For<IConversationStore>());
builder.Services.AddScoped<IToolRegistry>(_ => throw ApiServiceUnavailableException.For<IToolRegistry>());
builder.Services.AddScoped<IToolAuthorizationService>(
    _ => throw ApiServiceUnavailableException.For<IToolAuthorizationService>());
builder.Services.AddScoped<IApprovalService>(_ => throw ApiServiceUnavailableException.For<IApprovalService>());
builder.Services.AddScoped<IAssistantRuntime>(_ => throw ApiServiceUnavailableException.For<IAssistantRuntime>());
builder.Services.AddScoped<ITextTokenCounter>(_ => throw ApiServiceUnavailableException.For<ITextTokenCounter>());
builder.Services.AddScoped<IToolRouter>(_ => throw ApiServiceUnavailableException.For<IToolRouter>());
builder.Services.AddScoped<IToolInvoker>(_ => throw ApiServiceUnavailableException.For<IToolInvoker>());
builder.Services.AddScoped<IAuditWriter>(_ => throw ApiServiceUnavailableException.For<IAuditWriter>());
builder.Services.AddScoped<IIdempotencyStore>(_ => throw ApiServiceUnavailableException.For<IIdempotencyStore>());

if (builder.Configuration.GetValue<bool>("Api:EnableDirectToolExecution"))
{
    throw new InvalidOperationException(
        "Direct tool execution is disabled until a guarded execution pipeline is registered.");
}

var app = builder.Build();

app.UseMiddleware<CorrelationMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();
app.MapChatEndpoints();
app.MapConversationEndpoints();
app.MapPluginEndpoints();
app.MapToolEndpoints();
app.MapApprovalEndpoints();

app.Run();
