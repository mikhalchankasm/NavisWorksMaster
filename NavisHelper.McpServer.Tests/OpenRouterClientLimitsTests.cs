using System.Net;
using System.Net.Http;
using System.Text;
using System.Xml.Linq;
using NavisHelper.AI;
using Xunit;

namespace NavisHelper.McpServer.Tests;

// The worker's own request deadline and response-size cap.
public sealed class OpenRouterClientLimitsTests
{
    private const string CatalogJson =
        """{"data":[{"id":"vendor/model","name":"Model","supported_parameters":["structured_outputs"]}]}""";

    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(50);

    [Fact]
    public void Defaults_are_bounded_and_leave_the_plugin_deadline_in_charge()
    {
        // Above the plugin's longest operation deadline (90 s, AIColorOperationCoordinator),
        // so in normal use the plugin's own timeout classifies the failure.
        Assert.InRange(
            OpenRouterClient.DefaultRequestTimeout, TimeSpan.FromSeconds(91), TimeSpan.FromMinutes(5));
        Assert.InRange(OpenRouterClient.DefaultMaxResponseBytes, 1024 * 1024, 64L * 1024 * 1024);
    }

    [Fact]
    public async Task Worker_deadline_reports_timeout_for_every_operation()
    {
        using var http = new HttpClient(new HangingHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = new OpenRouterClient(http, false, Short, OpenRouterClient.DefaultMaxResponseBytes);
        var token = TestContext.Current.CancellationToken;

        var validation = await client.ValidateKeyAsync("test-secret", token);
        var catalog = await client.GetModelsAsync("test-secret", token);
        var colors = await GetColorsAsync(client, token);

        Assert.Equal(OpenRouterFailureKind.Timeout, validation.FailureKind);
        Assert.Equal(OpenRouterFailureKind.Timeout, catalog.FailureKind);
        Assert.Equal(AiColorOutcomeKind.Timeout, colors.Kind);
        Assert.Empty(colors.Colors);
    }

    [Fact]
    public async Task Caller_cancellation_stays_cancelled_under_the_worker_deadline()
    {
        using var http = new HttpClient(new HangingHandler()) { Timeout = Timeout.InfiniteTimeSpan };
        using var client = new OpenRouterClient(
            http, false, TimeSpan.FromMinutes(5), OpenRouterClient.DefaultMaxResponseBytes);
        using var caller = new CancellationTokenSource(Short);

        var catalog = await client.GetModelsAsync("test-secret", caller.Token);

        Assert.Equal(OpenRouterFailureKind.Cancelled, catalog.FailureKind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Catalog_body_at_the_cap_is_read_and_one_byte_over_is_refused(bool declaresLength)
    {
        int size = Encoding.UTF8.GetByteCount(CatalogJson);

        var atCap = await CatalogWithCap(size, declaresLength);
        var overCap = await CatalogWithCap(size - 1, declaresLength);

        Assert.True(atCap.IsAvailable);
        Assert.True(atCap.Models.ContainsKey("vendor/model"));
        Assert.False(overCap.IsAvailable);
        Assert.Equal(OpenRouterFailureKind.ResponseTooLarge, overCap.FailureKind);
    }

    [Fact]
    public async Task Oversized_color_reply_is_refused_without_colors()
    {
        var body = new byte[4096];
        using var http = new HttpClient(new BodyHandler(() => Unsized(body)));
        using var client = new OpenRouterClient(http, false, OpenRouterClient.DefaultRequestTimeout, 1024);

        var outcome = await GetColorsAsync(client, TestContext.Current.CancellationToken);

        Assert.Equal(AiColorOutcomeKind.ResponseTooLarge, outcome.Kind);
        Assert.Equal(AiColorSource.None, outcome.Source);
        Assert.Empty(outcome.Colors);
        Assert.NotNull(outcome.Diagnostics);
    }

    [Fact]
    public async Task Connection_lost_while_reading_the_body_is_a_network_failure()
    {
        using var http = new HttpClient(new BodyHandler(() => new StreamContent(new FailingStream())));
        using var client = new OpenRouterClient(http);

        var catalog = await client.GetModelsAsync("test-secret", TestContext.Current.CancellationToken);

        Assert.Equal(OpenRouterFailureKind.Network, catalog.FailureKind);
    }

    [Fact]
    public async Task Worker_envelope_and_panel_name_the_oversized_reply()
    {
        var handler = new AiWorkerRequestHandler(new TooLargeTransport());
        var request = AiWorkerRequestEnvelope.Create(
            Guid.NewGuid().ToString("N"),
            AiWorkerOperation.GetColors,
            new AiWorkerRequestPayload
            {
                ObjectNames = ["Pipe"],
                ModelId = "vendor/model",
                SupportedParameters = ["structured_outputs", "max_tokens"]
            });

        var response = await handler.HandleAsync(request, "test-secret", TestContext.Current.CancellationToken);

        Assert.False(response.IsSuccess);
        Assert.Equal(nameof(OpenRouterFailureKind.ResponseTooLarge), response.FailureKind);
        string colorsKey = AiPanelOutcomeFormatter.FailureResource(AiColorOutcomeKind.ResponseTooLarge);
        string catalogKey = AiModelStatusMapper.Evaluate(
            true,
            OpenRouterCatalogResult.Unavailable(OpenRouterFailureKind.ResponseTooLarge),
            "vendor/model").StatusResource;
        Assert.Equal("Panel_Colors_Ai_ResponseTooLarge", colorsKey);
        Assert.Equal("Settings_Ai_Model_CatalogTooLarge", catalogKey);
        foreach (var file in new[] { "Resources.resx", "Resources.ru.resx" })
        {
            var keys = XDocument.Load(Path.Combine(RepositoryRoot(), "NavisHelper", "Properties", file))
                .Root!.Elements("data").Select(data => (string)data.Attribute("name")).ToHashSet();
            Assert.Contains(colorsKey, keys);
            Assert.Contains(catalogKey, keys);
        }
    }

    private static async Task<OpenRouterCatalogResult> CatalogWithCap(long cap, bool declaresLength)
    {
        var bytes = Encoding.UTF8.GetBytes(CatalogJson);
        using var http = new HttpClient(new BodyHandler(() => declaresLength
            ? new ByteArrayContent(bytes)
            : Unsized(bytes)));
        using var client = new OpenRouterClient(http, false, OpenRouterClient.DefaultRequestTimeout, cap);
        return await client.GetModelsAsync("test-secret", TestContext.Current.CancellationToken);
    }

    private static Task<AiColorOutcome> GetColorsAsync(OpenRouterClient client, CancellationToken token) =>
        client.GetColorsAsync(
            "test-secret",
            new[] { "Pipe" },
            "Architectural",
            "vendor/model",
            ["structured_outputs"],
            0.3,
            token);

    // A non-seekable stream gives StreamContent no length, as a chunked reply has none.
    private static HttpContent Unsized(byte[] bytes)
    {
        var content = new StreamContent(new UnseekableStream(bytes));
        Assert.Null(content.Headers.ContentLength);
        return content;
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return directory!.FullName;
    }

    private sealed class UnseekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class FailingStream : MemoryStream
    {
        public override bool CanSeek => false;
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
            throw new IOException("reset");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            throw new IOException("reset");
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class BodyHandler(Func<HttpContent> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = body() });
    }

    private sealed class TooLargeTransport : IOpenRouterTransport
    {
        public Task<OpenRouterValidationResult> ValidateKeyAsync(string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<OpenRouterCatalogResult> GetModelsAsync(string key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AiColorOutcome> GetColorsAsync(
            string key,
            IReadOnlyCollection<string> objectNames,
            string schemeName,
            OpenRouterModelInfo model,
            double temperature,
            CancellationToken cancellationToken) =>
            Task.FromResult(AiColorOutcome.Failure(AiColorOutcomeKind.ResponseTooLarge));
    }
}
