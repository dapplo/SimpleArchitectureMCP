namespace SimpleArchitectureMcp.Server.Core.Http;

/// <summary>
/// Reads the body of a successful GET inside the resilience step, so a connection that drops halfway through the
/// answer (<see cref="HttpRequestError.ResponseEnded"/>, common behind proxies and VPNs) is retried like any other
/// network error instead of failing the command. Bodies up to <see cref="MaxBufferedBytes"/> are read here; a larger
/// one (a big attachment) is passed on with what was read so far in front, and streams as before.
/// </summary>
public sealed class BodyBufferHandler : DelegatingHandler
{
    public const int MaxBufferedBytes = 4 * 1024 * 1024;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (request.Method != HttpMethod.Get || !response.IsSuccessStatusCode
            || response.Content.Headers.ContentLength > MaxBufferedBytes)
        {
            return response;
        }

        try
        {
            var original = response.Content;
            var network = await original.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while (buffer.Length <= MaxBufferedBytes && (read = await network.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
            }

            buffer.Position = 0;
            HttpContent content = buffer.Length <= MaxBufferedBytes
                ? new StreamContent(buffer)
                : new StreamContent(new PrefixedStream(buffer, network, original));
            foreach (var header in original.Headers)
            {
                if (!string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }

            if (buffer.Length <= MaxBufferedBytes)
            {
                original.Dispose();
            }

            response.Content = content;
            return response;
        }
        catch (IOException ex) when (!cancellationToken.IsCancellationRequested)
        {
            response.Dispose();
            // An HttpRequestException is what the retry steps (RetryHandler, Polly) treat as a network error.
            throw new HttpRequestException(HttpRequestError.ResponseEnded,
                $"The connection to {request.RequestUri?.Host} closed before the answer was complete.", ex);
        }
    }

    /// <summary>The bytes already read, then the rest of the network stream.</summary>
    private sealed class PrefixedStream(MemoryStream prefix, Stream rest, IDisposable owner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = prefix.Read(buffer, offset, count);
            return n > 0 ? n : rest.Read(buffer, offset, count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var n = prefix.Read(buffer.Span);
            return n > 0 ? n : await rest.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                prefix.Dispose();
                rest.Dispose();
                owner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
