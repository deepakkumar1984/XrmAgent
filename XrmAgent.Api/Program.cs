using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using XrmAgent.AgentFramework;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Api.Endpoints;
using XrmAgent.Api.Middleware;
using XrmAgent.Api.Security;
using XrmAgent.Api.Services;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Router;
using XrmAgent.Infrastructure.Security;
using XrmAgent.Registry;
using XrmAgent.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseDefaultServiceProvider(options => { options.ValidateScopes = true; options.ValidateOnBuild = true; });
var jwtOptions = JwtAuthenticationOptions.FromConfiguration(builder.Configuration);
if (builder.Configuration.GetValue("Api:MaxChatMessageLength", 256000) <= 0)
{
    throw new InvalidOperationException("Api:MaxChatMessageLength must be positive.");
}
if (builder.Configuration.GetValue<long>("Api:MaxRequestBodyBytes", 1_048_576) <= 0)
    throw new InvalidOperationException("Api:MaxRequestBodyBytes must be positive.");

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
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer ?? jwtOptions.Authority,
            IssuerValidator = (issuer, _, _) =>
                string.Equals(issuer, jwtOptions.Issuer ?? jwtOptions.Authority, StringComparison.Ordinal)
                    ? issuer : throw new SecurityTokenInvalidIssuerException("The token issuer is not trusted."),
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
        };
    });
builder.Services.AddAuthorization();
builder.Services.ConfigureHttpJsonOptions(options => XrmJson.Configure(options.SerializerOptions));
builder.Services.AddHttpContextAccessor();
builder.Services.AddXrmSecretResolution();
builder.Services.AddXrmAgentFramework(builder.Configuration);
builder.Services.AddXrmToolRouting(builder.Configuration);
// Only plugins explicitly added in this composition root are trusted. No production plugins
// have been approved yet, so the initial catalog is deliberately empty.
new PluginCatalogBuilder().BuildAndRegister(builder.Services);

// Both registrations resolve to the same scoped object, ensuring Core and endpoints observe the
// exact environment selection that was validated against the caller's claims.
builder.Services.AddScoped<HttpExecutionContextAccessor>();
builder.Services.AddScoped<IExecutionContextAccessor>(
    serviceProvider => serviceProvider.GetRequiredService<HttpExecutionContextAccessor>());

// Infrastructure and the provider runtime are not implemented yet. These registrations make their
// dependent routes fail closed with a clear 503 rather than silently accepting a partial setup.
builder.Services.AddSingleton<IConversationStore>(services =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var provider = configuration["ConversationStore:Provider"];
    if (string.IsNullOrWhiteSpace(provider)) throw ApiServiceUnavailableException.For<IConversationStore>();
    if (!string.Equals(provider, "Sqlite", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Unknown conversation store provider.");
    if (!services.GetRequiredService<IHostEnvironment>().IsDevelopment())
        throw new InvalidOperationException("SQLite conversation storage is only supported in Development.");
    var path = configuration["ConversationStore:SqlitePath"];
    if (string.IsNullOrWhiteSpace(path)) throw new InvalidOperationException("ConversationStore:SqlitePath is required.");
    return new SqliteConversationStore(path);
});
builder.Services.AddScoped<IToolAuthorizationService>(
    _ => throw ApiServiceUnavailableException.For<IToolAuthorizationService>());
builder.Services.AddScoped<IApprovalService>(_ => throw ApiServiceUnavailableException.For<IApprovalService>());
builder.Services.AddScoped<IAssistantRuntime>(_ => throw ApiServiceUnavailableException.For<IAssistantRuntime>());
builder.Services.AddScoped<ITextTokenCounter>(_ => throw ApiServiceUnavailableException.For<ITextTokenCounter>());
builder.Services.AddScoped<IAuditWriter>(_ => throw ApiServiceUnavailableException.For<IAuditWriter>());
builder.Services.AddScoped<IIdempotencyStore>(_ => throw ApiServiceUnavailableException.For<IIdempotencyStore>());

if (builder.Configuration.GetValue<bool>("Api:EnableDirectToolExecution"))
{
    throw new InvalidOperationException(
        "Direct tool execution is disabled until a guarded execution pipeline is registered.");
}

var app = builder.Build();
if (!string.IsNullOrWhiteSpace(app.Configuration["ConversationStore:Provider"]))
    _ = app.Services.GetRequiredService<IConversationStore>();

app.UseMiddleware<CorrelationMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<RequestBodyLimitMiddleware>();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();
// Required runtime, security and persistence services are placeholders today.
app.MapGet("/health/ready", () => Results.Json(new { status = "not_ready" }, statusCode: StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();
app.MapChatEndpoints();
app.MapConversationEndpoints();
app.MapPluginEndpoints();
app.MapToolEndpoints();
app.MapApprovalEndpoints();

app.Run();

/// <summary>Exposes the composition root to in-memory HTTP integration tests.</summary>
public partial class Program { }
