using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic;
using PCDoctor.Agent;
using PCDoctor.Core;

namespace PCDoctor.Tests;

public class ProxyChatModelTests
{
    sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Raw = [];
        public readonly List<string> Bodies = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Raw.Add(request);
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            return await respond(request, ct);
        }
    }

    static string Reply(string stop, params object[] content) => JsonSerializer.Serialize(new
    {
        id = "msg_proxy_1",
        type = "message",
        role = "assistant",
        model = "antigravity",
        content,
        stop_reason = stop,
        stop_sequence = (string?)null,
        usage = new { input_tokens = 12, output_tokens = 6 },
    });

    static HttpResponseMessage OkJson(string json, string? visionHeader = null)
    {
        var resp = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (visionHeader is not null)
            resp.Headers.TryAddWithoutValidation("X-Paseo-Vision", visionHeader);
        return resp;
    }

    static readonly ITool[] Tools = [new RecordingTool("system_hardware", ToolKind.ReadOnly)];

    [Fact]
    public async Task Proxy_sends_both_auth_headers_omits_thinking_and_redacts_images_in_history()
    {
        var exchanges = new List<ApiExchange>();
        var handler = new FakeHandler((_, _) =>
            Task.FromResult(OkJson(Reply("end_turn", new { type = "text", text = "I see Roblox." }), visionHeader: "1")));

        var settings = new AgentSettings { ProxyBaseUrl = "http://proxy.local:8787", ProxyModel = "antigravity" };
        var model = new ProxyChatModel("http://proxy.local:8787/", "proxy-secret-xyz", settings, new HttpClient(handler))
        {
            Exchanged = exchanges.Add,
        };

        byte[] fakeJpeg = new byte[2048];
        fakeJpeg[0] = 0xFF;
        fakeJpeg[1] = 0xD8;
        fakeJpeg[^2] = 0xFF;
        fakeJpeg[^1] = 0xD9;
        string rawBase64 = Convert.ToBase64String(fakeJpeg);

        model.AddUserMessage("Why did it lag?", [new ScreenFrame(1.0, fakeJpeg, 1280, 720, "Roblox")]);
        var turn = await model.NextTurnAsync(Tools, CancellationToken.None);

        Assert.Equal("I see Roblox.", turn.Text);
        Assert.Equal("end_turn", turn.StopReason);

        var req = handler.Raw[0];
        Assert.Equal("http://proxy.local:8787/v1/messages", req.RequestUri!.ToString());
        Assert.Equal("Bearer proxy-secret-xyz", req.Headers.Authorization!.ToString());
        Assert.Equal("proxy-secret-xyz", req.Headers.GetValues("x-api-key").Single());
        Assert.Equal(ProxyChatModel.AnthropicVersion, req.Headers.GetValues("anthropic-version").Single());

        using var doc = JsonDocument.Parse(handler.Bodies[0]);
        var root = doc.RootElement;
        Assert.Equal("antigravity", root.GetProperty("model").GetString());
        Assert.False(root.TryGetProperty("thinking", out _));
        Assert.False(root.TryGetProperty("output_config", out _));
        Assert.False(root.TryGetProperty("temperature", out _));
        Assert.Contains(rawBase64, handler.Bodies[0]); // sent on the wire

        // Redacted in LastRequestJson and ApiExchange
        Assert.DoesNotContain(rawBase64, model.LastRequestJson);
        Assert.Contains("image base64 omitted", model.LastRequestJson);
        Assert.DoesNotContain("proxy-secret-xyz", model.LastRequestJson);
        var ex = Assert.Single(exchanges);
        Assert.Equal("proxy", ex.Route);
        Assert.Contains("_x_paseo_vision", ex.Response);
        Assert.DoesNotContain(rawBase64, ex.Request);
    }

    [Fact]
    public async Task Proxy_supports_multiturn_tool_loop_and_ignores_thinking_blocks()
    {
        var replies = new Queue<string>([
            Reply("tool_use",
                new { type = "thinking", thinking = "hidden", signature = "sig" },
                new { type = "text", text = "Checking." },
                new { type = "tool_use", id = "toolu_p1", name = "system_hardware", input = new { } }),
            Reply("end_turn", new { type = "text", text = "All good." }),
        ]);
        var handler = new FakeHandler((_, _) => Task.FromResult(OkJson(replies.Dequeue())));
        var model = new ProxyChatModel("http://proxy.local:8787", "secret", new AgentSettings(), new HttpClient(handler));

        model.AddUserText("Check my PC");
        var first = await model.NextTurnAsync(Tools, CancellationToken.None);
        var call = Assert.Single(first.ToolCalls);
        Assert.Equal("toolu_p1", call.Id);

        model.AddToolResults([new ToolCallResult("toolu_p1", ToolResult.Json(new { cpu = "Ryzen" }))]);
        model.AddUserText("And tell me simply.");
        var second = await model.NextTurnAsync(Tools, CancellationToken.None);

        Assert.Equal("All good.", second.Text);
        using var doc = JsonDocument.Parse(handler.Bodies[1]);
        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());

        // Assistant turn must not echo thinking blocks back to the proxy
        var assistant = messages[1].GetProperty("content");
        Assert.DoesNotContain(assistant.EnumerateArray(), b => b.GetProperty("type").GetString() == "thinking");
        Assert.Contains(assistant.EnumerateArray(), b => b.GetProperty("type").GetString() == "tool_use");

        // tool_result must be placed BEFORE user text
        var user = messages[2].GetProperty("content");
        Assert.Equal("tool_result", user[0].GetProperty("type").GetString());
        Assert.Equal("toolu_p1", user[0].GetProperty("tool_use_id").GetString());
        Assert.Equal("text", user[1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Fallback_switches_to_anthropic_on_503_and_records_both_routes()
    {
        var exchanges = new List<ApiExchange>();
        var proxyHandler = new FakeHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("""{"error":{"message":"busy"}}""", Encoding.UTF8, "application/json"),
            }));
        var anthropicHandler = new FakeHandler((_, _) =>
            Task.FromResult(OkJson(Reply("end_turn", new { type = "text", text = "Fallback answer." }))));

        var settings = new AgentSettings();
        var proxy = new ProxyChatModel("http://proxy.local:8787", "proxy-key", settings, new HttpClient(proxyHandler));
        var anthropic = new AnthropicChatModel(
            new AnthropicClient { ApiKey = "sk-ant-fallback", HttpClient = new HttpClient(anthropicHandler), MaxRetries = 0 },
            settings);
        var routed = new FallbackChatModel(proxy, anthropic) { Exchanged = exchanges.Add };

        routed.AddUserText("Hello");
        var turn = await routed.NextTurnAsync(Tools, CancellationToken.None);

        Assert.True(routed.FellBack);
        Assert.Equal("anthropic-fallback", routed.ActiveRoute);
        Assert.Equal("Fallback answer.", turn.Text);
        Assert.Equal(2, exchanges.Count);
        Assert.Equal("proxy", exchanges[0].Route);
        Assert.NotNull(exchanges[0].Error);
        Assert.Equal("anthropic-fallback", exchanges[1].Route);
        Assert.Null(exchanges[1].Error);
    }

    [Fact]
    public async Task Fallback_switches_to_anthropic_on_network_error()
    {
        var proxyHandler = new FakeHandler((_, _) => throw new HttpRequestException("connection refused"));
        var anthropicHandler = new FakeHandler((_, _) =>
            Task.FromResult(OkJson(Reply("end_turn", new { type = "text", text = "From Anthropic." }))));

        var settings = new AgentSettings();
        var proxy = new ProxyChatModel("http://proxy.local:8787", "proxy-key", settings, new HttpClient(proxyHandler));
        var anthropic = new AnthropicChatModel(
            new AnthropicClient { ApiKey = "sk-ant-fallback", HttpClient = new HttpClient(anthropicHandler), MaxRetries = 0 },
            settings);
        var routed = new FallbackChatModel(proxy, anthropic);

        routed.AddUserText("Hello");
        var turn = await routed.NextTurnAsync(Tools, CancellationToken.None);

        Assert.True(routed.FellBack);
        Assert.Equal("From Anthropic.", turn.Text);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Auth_and_config_errors_are_not_silently_masked_by_fallback(HttpStatusCode status)
    {
        var proxyHandler = new FakeHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"error":"bad config or key"}""", Encoding.UTF8, "application/json"),
            }));
        var anthropicCalled = false;
        var anthropicHandler = new FakeHandler((_, _) =>
        {
            anthropicCalled = true;
            return Task.FromResult(OkJson(Reply("end_turn", new { type = "text", text = "should not happen" })));
        });

        var settings = new AgentSettings();
        var proxy = new ProxyChatModel("http://proxy.local:8787", "proxy-key", settings, new HttpClient(proxyHandler));
        var anthropic = new AnthropicChatModel(
            new AnthropicClient { ApiKey = "sk-ant-fallback", HttpClient = new HttpClient(anthropicHandler), MaxRetries = 0 },
            settings);
        var routed = new FallbackChatModel(proxy, anthropic);
        var invoker = new ToolInvoker(Tools, settings, () => PermissionMode.ReadOnly, (_, _) => Task.FromResult(false));
        var loop = new AgentLoop(routed, invoker, settings);

        var events = new List<AgentEvent>();
        await loop.RunAsync("Hello", events.Add, CancellationToken.None);

        Assert.False(anthropicCalled);
        Assert.False(routed.FellBack);
        Assert.Contains(events, e => e.Kind == AgentEventKind.Error && e.Title.Contains(((int)status).ToString()));
    }

    [Fact]
    public async Task CheckHealthAsync_parses_vision_capability()
    {
        var handler = new FakeHandler((_, _) => Task.FromResult(OkJson(
            """{"ok":true,"defaultModel":"antigravity","capabilities":{"vision":true}}""")));

        var health = await ProxyChatModel.CheckHealthAsync("http://proxy.local:8787", CancellationToken.None, new HttpClient(handler));

        Assert.True(health.Ok);
        Assert.True(health.Vision);
        Assert.Equal("antigravity", health.DefaultModel);
        Assert.Contains("vision: true", health.Summary);
    }
}
