using System.Net;
using SimpleArchitectureMcp.Server.Core.Http;
using SimpleArchitectureMcp.Server.Core.Tools;

namespace SimpleArchitectureMcp.Tests.Core;

public class BodyBufferHandlerTests
{
    /// <summary>The network: answers from <paramref name="bodies"/> in turn; a null body drops the connection halfway.</summary>
    private sealed class FakeNetwork(params byte[]?[] bodies) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = bodies[Calls++];
            Stream stream = body is null ? new DroppingStream() : new MemoryStream(body);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) });
        }
    }

    private sealed class DroppingStream : MemoryStream
    {
        private bool _sent;

        public DroppingStream() : base("{\"partial\":"u8.ToArray()) { }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent)
            {
                throw new HttpIOException(HttpRequestError.ResponseEnded, "net_http_invalid_response_premature_eof");
            }

            _sent = true;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    private static HttpClient Client(HttpMessageHandler network) =>
        new(new RetryHandler(TimeSpan.FromSeconds(30)) { InnerHandler = new BodyBufferHandler { InnerHandler = network } });

    [Fact]
    public async Task An_answer_cut_off_while_reading_is_retried()
    {
        var network = new FakeNetwork(null, "{\"ok\":true}"u8.ToArray());

        var text = await Client(network).GetStringAsync(new Uri("https://wiki.example.com/rest/api/content/1"), TestContext.Current.CancellationToken);

        Assert.Equal("{\"ok\":true}", text);
        Assert.Equal(2, network.Calls);
    }

    [Fact]
    public async Task A_large_body_streams_through_unchanged()
    {
        var body = new byte[BodyBufferHandler.MaxBufferedBytes + 300_000];
        new Random(7).NextBytes(body);

        var bytes = await Client(new FakeNetwork(body)).GetByteArrayAsync(new Uri("https://wiki.example.com/download/attachments/1/big.bin"), TestContext.Current.CancellationToken);

        Assert.Equal(body, bytes);
    }

    [Fact]
    public async Task A_connection_that_keeps_dropping_says_so_in_words()
    {
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            Client(new FakeNetwork(null, null, null)).GetStringAsync(new Uri("https://wiki.example.com/rest/api/content/1"), TestContext.Current.CancellationToken));

        var message = ErrorText.Describe(ex, "Confluence", CancellationToken.None);
        Assert.Equal(HttpRequestError.ResponseEnded, ex.HttpRequestError);
        Assert.StartsWith("Confluence request failed: the connection closed before the answer was complete.", message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bare_resource_key_is_replaced_by_words()
    {
        var message = ErrorText.Describe(new HttpIOException(HttpRequestError.ResponseEnded, "net_http_invalid_response_premature_eof (ResponseEnded)"),
            "Confluence", CancellationToken.None);

        Assert.DoesNotContain("net_http", message, StringComparison.Ordinal);
        Assert.Contains("closed before the answer was complete", message, StringComparison.Ordinal);
    }
}
