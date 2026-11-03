using Microsoft.AspNetCore.Http.Features;
using XrmAgent.Api.Contracts;

namespace XrmAgent.Api.Middleware;

/// <summary>Limits request bodies before JSON parsing, including streaming bodies on supported servers.</summary>
public sealed class RequestBodyLimitMiddleware(RequestDelegate next, IConfiguration configuration)
{
    private readonly long _maximumBytes = configuration.GetValue<long>("Api:MaxRequestBodyBytes", 1_048_576);

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.ContentLength > _maximumBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(new ApiError
            {
                Code = "request_too_large",
                Message = "The request body exceeds the configured limit.",
                CorrelationId = CorrelationMiddleware.GetCorrelationId(context)
            });
            return;
        }

        var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (feature is { IsReadOnly: false })
            feature.MaxRequestBodySize = feature.MaxRequestBodySize is long existing ? Math.Min(existing, _maximumBytes) : _maximumBytes;
        var originalBody = context.Request.Body;
        context.Request.Body = new LimitedReadStream(originalBody, _maximumBytes);
        try { await next(context); }
        finally { context.Request.Body = originalBody; }
    }

    // A host may not expose IHttpMaxRequestBodySizeFeature; enforce the same boundary while reading.
    private sealed class LimitedReadStream(Stream inner, long maximumBytes) : Stream
    {
        private long _read;
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Count(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Count(await inner.ReadAsync(buffer, cancellationToken));
        private int Count(int count)
        {
            _read += count;
            if (_read > maximumBytes) throw new BadHttpRequestException("The request body exceeds the configured limit.", StatusCodes.Status413PayloadTooLarge);
            return count;
        }
    }
}
