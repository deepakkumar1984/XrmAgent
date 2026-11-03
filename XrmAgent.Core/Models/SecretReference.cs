namespace XrmAgent.Core.Models;

/// <summary>Validates the supported, non-secret environment-variable reference format.</summary>
public static class SecretReference
{
    private const string Prefix = "env:XRM_AGENT_SECRET_";

    public static bool IsValid(string? reference) =>
        !string.IsNullOrWhiteSpace(reference) && reference.StartsWith(Prefix, StringComparison.Ordinal) &&
        reference.Length > Prefix.Length && reference.Length <= 160 &&
        !reference.AsSpan(Prefix.Length).ContainsAnyExcept("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");
}
