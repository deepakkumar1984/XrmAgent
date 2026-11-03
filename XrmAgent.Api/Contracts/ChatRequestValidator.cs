using XrmAgent.Router.Options;

namespace XrmAgent.Api.Contracts;

/// <summary>Validates untrusted chat inputs before routing or runtime execution.</summary>
internal static class ChatRequestValidator
{
    internal static string? Validate(ChatRequest request, int apiMaxMessageLength, ToolRoutingOptions routingOptions)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(routingOptions);
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return "A chat message is required.";
        }

        var maximumLength = Math.Min(apiMaxMessageLength, routingOptions.MaxMessageLength);
        if (request.Message.Length > maximumLength)
        {
            return $"A chat message cannot exceed {maximumLength} characters.";
        }

        if (string.IsNullOrWhiteSpace(request.EnvironmentId))
        {
            return "An environment ID is required.";
        }

        if (request.PluginHints is null || request.PluginHints.Count > routingOptions.MaxPluginHints ||
            request.PluginHints.Any(hint => string.IsNullOrWhiteSpace(hint) || hint.Length > routingOptions.MaxPluginHintLength))
        {
            return "Plugin preferences exceed the configured count or length limits, or contain an empty value.";
        }

        return null;
    }
}
