using System.Buffers;
using System.Text.Json;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Tools;

/// <summary>Removes unsafe data and enforces a strict serialized size limit on tool output.</summary>
public sealed class ToolResultSanitizer
{
    private const int MaxContinuationTokenBytes = 1_024;
    private static readonly HashSet<string> SafeErrorCodes = new(StringComparer.Ordinal)
    {
        "invalid_tool_arguments", "forbidden", "execution_budget_exhausted", "approval_rejected",
        "approval_expired", "approval_required", "idempotency_conflict", "tool_timeout",
        "tool_outcome_unknown", "tool_execution_failed", "writes_disabled", "invalid_tool_result"
    };
    private static readonly string[] SensitivePropertyFragments =
    [
        "password",
        "secret",
        "token",
        "credential",
        "connectionstring",
        "connection_string",
        "apikey",
        "api_key"
    ];

    private readonly AgentOptions _options;

    /// <summary>Creates a sanitizer using the configured maximum tool-result size.</summary>
    public ToolResultSanitizer(AgentOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.MaxToolResultBytes < AgentOptions.MinimumToolResultBytes)
            throw new ArgumentOutOfRangeException(nameof(options), "The tool-result byte limit is too small for a safe envelope.");
    }

    /// <summary>Sanitizes structured data and safely omits it if it cannot fit within the output limit.</summary>
    public ToolResult Sanitize(ToolResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var status = Enum.IsDefined(result.Status) ? result.Status : ToolResultStatus.Failed;
        var error = result.ErrorCode is null ? null :
            result.ErrorCode.Length <= 64 && SafeErrorCodes.Contains(result.ErrorCode) ? result.ErrorCode : "tool_execution_failed";
        if (!Enum.IsDefined(result.Status)) error = "invalid_tool_result";
        var token = result.ContinuationToken;
        var tokenOmitted = token is not null && System.Text.Encoding.UTF8.GetByteCount(token) > MaxContinuationTokenBytes;
        if (tokenOmitted) token = null;
        JsonElement? data = null;
        var dataOmitted = false;
        if (result.Data is JsonElement payload)
        {
            try { data = SanitizeData(payload, _options.MaxToolResultBytes); }
            catch (UnsafeOrOversizedResultException) { dataOmitted = true; }
        }
        var safe = new ToolResult(status, data, error, token, result.IsTruncated || tokenOmitted || dataOmitted, result.ApprovalId);
        if (Fits(safe)) return safe;

        // Drop data first, retaining a usable continuation token only if the full envelope fits.
        safe = new ToolResult(status, errorCode: error, continuationToken: token, isTruncated: true, approvalId: result.ApprovalId);
        if (Fits(safe)) return safe;
        safe = new ToolResult(status, errorCode: error, isTruncated: true, approvalId: result.ApprovalId);
        if (Fits(safe)) return safe;
        throw new InvalidOperationException("The configured tool-result limit cannot contain a safe envelope.");
    }

    private bool Fits(ToolResult result) => JsonSerializer.SerializeToUtf8Bytes(result, XrmJson.Options).Length <= _options.MaxToolResultBytes;

    private static JsonElement SanitizeData(JsonElement data, int maximumBytes)
    {
        // Give the JSON writer a small allowance for its internal buffer requests, while bounding
        // intermediate allocation even when a plugin supplies a very large string or array.
        var limit = maximumBytes <= int.MaxValue - 256 ? maximumBytes + 256 : int.MaxValue;
        var buffer = new CappedBufferWriter(limit);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteSanitized(data, writer, 0);
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void WriteSanitized(JsonElement value, Utf8JsonWriter writer, int depth)
    {
        if (depth > 32) throw new UnsafeOrOversizedResultException();
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject())
                {
                    if (!names.Add(property.Name)) throw new UnsafeOrOversizedResultException();
                    if (IsSensitiveProperty(property.Name))
                    {
                        continue;
                    }

                    writer.WritePropertyName(property.Name);
                    WriteSanitized(property.Value, writer, depth + 1);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteSanitized(item, writer, depth + 1);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.Undefined:
                throw new UnsafeOrOversizedResultException();
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static bool IsSensitiveProperty(string propertyName) =>
        SensitivePropertyFragments.Any(fragment =>
            propertyName.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private sealed class UnsafeOrOversizedResultException : Exception;

    private sealed class CappedBufferWriter(int limit) : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        internal ReadOnlyMemory<byte> WrittenMemory => _buffer.WrittenMemory;
        public void Advance(int count)
        {
            if (count < 0 || count > limit - _buffer.WrittenCount) throw new UnsafeOrOversizedResultException();
            _buffer.Advance(count);
        }
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            var remaining = limit - _buffer.WrittenCount;
            if (sizeHint > remaining || remaining == 0) throw new UnsafeOrOversizedResultException();
            return _buffer.GetMemory(sizeHint)[..Math.Min(_buffer.FreeCapacity, remaining)];
        }
        public Span<byte> GetSpan(int sizeHint = 0)
        {
            var remaining = limit - _buffer.WrittenCount;
            if (sizeHint > remaining || remaining == 0) throw new UnsafeOrOversizedResultException();
            return _buffer.GetSpan(sizeHint)[..Math.Min(_buffer.FreeCapacity, remaining)];
        }
    }
}
