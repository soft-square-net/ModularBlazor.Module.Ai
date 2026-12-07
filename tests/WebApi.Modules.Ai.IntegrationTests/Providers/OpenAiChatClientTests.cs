using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using NSubstitute;
using soft.square.net.WebApi.Modules.Ai.Core.ProviderAggregate;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Ai.Infrastructure.Providers;
using soft.square.net.WebApi.Modules.Ai.UseCases;
using soft.square.net.WebApi.Modules.Ai.UseCases.Routing;

namespace soft.square.net.WebApi.Modules.Ai.IntegrationTests.Providers;

/// <summary>
/// The OpenAI-style adapter against a fake server on the loopback address (never a real provider): the wire format it sends, what
/// it reads back (text, streamed text, usage), that the key goes only into the bearer header and never into an error, and that the
/// factory's external clients redact personal data before it leaves.
/// </summary>
public sealed class OpenAiChatClientTests : IDisposable
{
    private const string Key = "sk-test-FAKE0123456789abcdef";
    private readonly FakeServer _server = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public async Task A_structured_answer_is_sent_with_a_json_schema_a_bearer_key_and_read_back_with_its_usage()
    {
        _server.Reply = (200, """{"model":"gpt-test","choices":[{"message":{"role":"assistant","content":"{\"description\":\"ok\"}"}}],"usage":{"prompt_tokens":120,"completion_tokens":30,"total_tokens":150}}""");
        using var client = new OpenAiChatClient(new HttpClient(), _server.Address, "gpt-test", Key, newTokenLimit: true);
        var schema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { description = new { type = "string" } } });

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.System, "Be brief."), new ChatMessage(ChatRole.User, "Describe.")],
            new ChatOptions { Temperature = 0.3f, MaxOutputTokens = 200, ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "seo values!", "d") });

        response.Text.ShouldBe("""{"description":"ok"}""");
        response.Usage!.InputTokenCount.ShouldBe(120);
        response.Usage.OutputTokenCount.ShouldBe(30);
        var request = _server.Requests.ShouldHaveSingleItem();
        request.Path.ShouldBe("/chat/completions");
        request.Authorization.ShouldBe("Bearer " + Key);
        request.Body["model"]!.GetValue<string>().ShouldBe("gpt-test");
        request.Body["stream"]!.GetValue<bool>().ShouldBeFalse();
        request.Body["max_completion_tokens"]!.GetValue<int>().ShouldBe(200);
        request.Body["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()).ShouldBe(["system", "user"]);
        request.Body["response_format"]!["type"]!.GetValue<string>().ShouldBe("json_schema");
        request.Body["response_format"]!["json_schema"]!["name"]!.GetValue<string>().ShouldBe("seo_values_");
        request.Body["response_format"]!["json_schema"]!["schema"]!["properties"]!["description"]!["type"]!.GetValue<string>().ShouldBe("string");
    }

    [Fact]
    public async Task A_compatible_server_gets_max_tokens_and_a_stream_arrives_in_pieces_with_the_usage_last()
    {
        _server.Reply = (200, string.Join("\n\n",
            """data: {"choices":[{"delta":{"content":"Heavy "}}]}""",
            """data: {"choices":[{"delta":{"content":"rain."}}]}""",
            """data: {"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":2,"total_tokens":12}}""",
            "data: [DONE]") + "\n\n");
        _server.ContentType = "text/event-stream";
        using var client = new OpenAiChatClient(new HttpClient(), _server.Address + "/", "local-model", Key, newTokenLimit: false);

        var pieces = new List<string>();
        UsageDetails? usage = null;
        await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Write.")], new ChatOptions { MaxOutputTokens = 50 }))
        {
            if (update.Text.Length > 0) pieces.Add(update.Text);
            usage ??= update.Contents.OfType<UsageContent>().FirstOrDefault()?.Details;
        }

        pieces.ShouldBe(["Heavy ", "rain."]);
        usage!.InputTokenCount.ShouldBe(10);
        usage.OutputTokenCount.ShouldBe(2);
        var body = _server.Requests.ShouldHaveSingleItem().Body;
        body["stream"]!.GetValue<bool>().ShouldBeTrue();
        body["stream_options"]!["include_usage"]!.GetValue<bool>().ShouldBeTrue();
        body["max_tokens"]!.GetValue<int>().ShouldBe(50);
        body["max_completion_tokens"].ShouldBeNull();
    }

    [Fact]
    public async Task A_refused_call_names_the_status_and_error_code_but_never_the_providers_message_or_the_key()
    {
        _server.Reply = (401, "{\"error\":{\"message\":\"Incorrect API key provided: " + Key + ".\",\"type\":\"invalid_request_error\",\"code\":\"invalid_api_key\"}}");
        using var client = new OpenAiChatClient(new HttpClient(), _server.Address, "gpt-test", Key, newTokenLimit: true);

        var failure = await Should.ThrowAsync<HttpRequestException>(() => client.GetResponseAsync([new ChatMessage(ChatRole.User, "hi")]));

        failure.Message.ShouldContain("401");
        failure.Message.ShouldContain("invalid_api_key");
        failure.Message.ShouldNotContain("FAKE0123456789");
        failure.Message.ShouldNotContain("Incorrect API key");
    }

    [Fact]
    public void An_empty_endpoint_means_openais_own_and_a_trailing_slash_is_dropped()
    {
        OpenAiChatClient.Normalize("").ShouldBe("https://api.openai.com/v1");
        OpenAiChatClient.Normalize(null).ShouldBe("https://api.openai.com/v1");
        OpenAiChatClient.Normalize(" http://gw:8080/v1/ ").ShouldBe("http://gw:8080/v1");
    }

    [Fact]
    public async Task The_factorys_external_client_redacts_personal_data_before_the_call_and_uses_the_tenants_key()
    {
        _server.Reply = (200, """{"choices":[{"message":{"content":"done"}}],"usage":{"prompt_tokens":5,"completion_tokens":1}}""");
        var protector = Substitute.For<ISecretProtector>();
        protector.Unprotect("acme", "cipher").Returns(Key);
        using var http = new ModuleHttp();
        var factory = new ChatClientFactory(http, Options.Create(new AiOptions()), protector);
        factory.Supports(ProviderKinds.OpenAiCompatible).ShouldBeTrue();
        factory.Supports(ProviderKinds.OpenAi).ShouldBeTrue();
        factory.Supports(ProviderKinds.AzureOpenAi).ShouldBeTrue();

        using var client = factory.Create(new RouteDecision(ProviderKinds.OpenAiCompatible, 7, _server.Address, "m", true, "cipher", null), "acme");
        await client.GetResponseAsync([new ChatMessage(ChatRole.User,
            "Contact mona.said@example.org or +20 100 123 4567 about https://x.example/a?token=abc123def456 and key sk-live-ABCDEFGHIJKLMNOP.")]);

        var request = _server.Requests.ShouldHaveSingleItem();
        request.Authorization.ShouldBe("Bearer " + Key);
        var sent = request.Body["messages"]![0]!["content"]!.GetValue<string>();
        sent.ShouldContain("[email]");
        sent.ShouldContain("[number]");
        sent.ShouldContain("token=[secret]");
        sent.ShouldNotContain("mona.said");
        sent.ShouldNotContain("123 4567");
        sent.ShouldNotContain("ABCDEFGHIJKLMNOP");
    }

    [Fact]
    public void A_key_that_cannot_be_read_stops_the_call_before_anything_is_sent()
    {
        var protector = Substitute.For<ISecretProtector>();
        protector.Unprotect(Arg.Any<string>(), Arg.Any<string>()).Returns((string?)null);
        using var http = new ModuleHttp();
        var factory = new ChatClientFactory(http, Options.Create(new AiOptions()), protector);

        Should.Throw<InvalidOperationException>(() => factory.Create(new RouteDecision(ProviderKinds.OpenAi, 7, "", "m", true, "cipher", null), "other"));
        Should.Throw<InvalidOperationException>(() => factory.Create(new RouteDecision(ProviderKinds.OpenAi, 7, "", "m", true, null, null), "acme"));
        _server.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_azure_deployment_is_called_at_its_own_address_with_the_api_version_and_the_key_in_the_api_key_header()
    {
        _server.Reply = (200, """{"model":"gpt-4o-mini","choices":[{"message":{"content":"{\"description\":\"ok\"}"}}],"usage":{"prompt_tokens":40,"completion_tokens":8}}""");
        using var client = new OpenAiChatClient(new HttpClient(), _server.Address, "seo deploy", Key, newTokenLimit: true, azureApiVersion: "2025-01-01-preview");
        var schema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { description = new { type = "string" } } });

        var response = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Describe.")],
            new ChatOptions { MaxOutputTokens = 120, ResponseFormat = ChatResponseFormat.ForJsonSchema(schema, "seo") });

        response.Text.ShouldBe("""{"description":"ok"}""");
        response.Usage!.InputTokenCount.ShouldBe(40);
        var request = _server.Requests.ShouldHaveSingleItem();
        request.Path.ShouldBe("/openai/deployments/seo%20deploy/chat/completions");
        request.Query.ShouldBe("?api-version=2025-01-01-preview");
        request.ApiKey.ShouldBe(Key);
        request.Authorization.ShouldBeNull();
        request.Body["max_tokens"]!.GetValue<int>().ShouldBe(120);
        request.Body["max_completion_tokens"].ShouldBeNull();
        request.Body["response_format"]!["type"]!.GetValue<string>().ShouldBe("json_schema");
    }

    [Fact]
    public async Task An_azure_stream_arrives_in_pieces_with_the_usage_last()
    {
        _server.Reply = (200, string.Join("\n\n",
            """data: {"choices":[],"prompt_filter_results":[]}""",
            """data: {"choices":[{"delta":{"content":"Hello"}}]}""",
            """data: {"choices":[],"usage":{"prompt_tokens":3,"completion_tokens":1}}""",
            "data: [DONE]") + "\n\n");
        _server.ContentType = "text/event-stream";
        using var client = new OpenAiChatClient(new HttpClient(), _server.Address + "/openai/", "chat", Key, newTokenLimit: false, azureApiVersion: "2024-10-21");

        var pieces = new List<string>();
        UsageDetails? usage = null;
        await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "Hi")]))
        {
            if (update.Text.Length > 0) pieces.Add(update.Text);
            usage ??= update.Contents.OfType<UsageContent>().FirstOrDefault()?.Details;
        }

        pieces.ShouldBe(["Hello"]);
        usage!.OutputTokenCount.ShouldBe(1);
        _server.Requests.ShouldHaveSingleItem().Path.ShouldBe("/openai/deployments/chat/chat/completions");
    }

    [Fact]
    public void The_azure_address_takes_the_resource_endpoint_with_or_without_openai()
    {
        OpenAiChatClient.AzureUrl("https://contoso-test.openai.azure.com/", "d1", "2024-10-21")
            .ShouldBe("https://contoso-test.openai.azure.com/openai/deployments/d1/chat/completions?api-version=2024-10-21");
        OpenAiChatClient.AzureUrl("https://contoso-test.openai.azure.com/openai", "d1", "2024-10-21")
            .ShouldBe("https://contoso-test.openai.azure.com/openai/deployments/d1/chat/completions?api-version=2024-10-21");
    }

    [Fact]
    public async Task The_factorys_azure_client_reads_the_tenants_key_redacts_and_defaults_the_api_version()
    {
        _server.Reply = (200, """{"choices":[{"message":{"content":"done"}}]}""");
        var protector = Substitute.For<ISecretProtector>();
        protector.Unprotect("acme", "cipher").Returns(Key);
        using var http = new ModuleHttp();
        var factory = new ChatClientFactory(http, Options.Create(new AiOptions()), protector);

        using var client = factory.Create(new RouteDecision(ProviderKinds.AzureOpenAi, 7, _server.Address, "deploy", true, "cipher", null), "acme");
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Write to mona.said@example.org")]);

        var request = _server.Requests.ShouldHaveSingleItem();
        request.Path.ShouldBe("/openai/deployments/deploy/chat/completions");
        request.Query.ShouldBe("?api-version=" + AiProvider.DefaultAzureApiVersion);
        request.ApiKey.ShouldBe(Key);
        var sent = request.Body["messages"]![0]!["content"]!.GetValue<string>();
        sent.ShouldContain("[email]");
        sent.ShouldNotContain("mona.said");

        // No key (or one this tenant cannot read): nothing is sent.
        Should.Throw<InvalidOperationException>(() => factory.Create(new RouteDecision(ProviderKinds.AzureOpenAi, 7, _server.Address, "deploy", true, null, null), "acme"));
        Should.Throw<InvalidOperationException>(() => factory.Create(new RouteDecision(ProviderKinds.AzureOpenAi, 7, "", "deploy", true, "cipher", null), "acme"));
        _server.Requests.Count.ShouldBe(1);
    }

    private sealed record Seen(string Path, string Query, string? Authorization, string? ApiKey, JsonObject Body);

    /// <summary>A throwaway HTTP server on 127.0.0.1 that records what it gets and answers with what a test set.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _loop;

        public FakeServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Address = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add(Address + "/");
            _listener.Start();
            _loop = Task.Run(Serve);
        }

        public string Address { get; }
        public (int Status, string Body) Reply { get; set; } = (200, "{}");
        public string ContentType { get; set; } = "application/json";
        public List<Seen> Requests { get; } = [];

        private async Task Serve()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }

                using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var body = JsonNode.Parse(await reader.ReadToEndAsync()) as JsonObject ?? new JsonObject();
                lock (Requests) Requests.Add(new Seen(context.Request.Url!.AbsolutePath, context.Request.Url.Query, context.Request.Headers["Authorization"],
                    context.Request.Headers["api-key"], body));
                var bytes = Encoding.UTF8.GetBytes(Reply.Body);
                context.Response.StatusCode = Reply.Status;
                context.Response.ContentType = ContentType;
                await context.Response.OutputStream.WriteAsync(bytes);
                context.Response.Close();
            }
        }

        public void Dispose()
        {
            _listener.Close();
            _loop.Wait(TimeSpan.FromSeconds(2));
        }
    }
}
