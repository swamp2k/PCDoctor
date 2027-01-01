using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PCDoctor.Core;

namespace PCDoctor.Agent;

/// <summary>
/// Non-success HTTP error from the home LLM proxy. Distinguishes auth/config errors (400/401/403)
/// from transient availability errors (429/502/503) so callers never silently mask misconfiguration.
/// </summary>
public sealed class ProxyHttpException(HttpStatusCode statusCode, string message)
    : Exception($"Proxy HTTP {(int)statusCode}: {message}")
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string Detail { get; } = message;

    public bool IsFallbackEligible =>
        StatusCode is HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable;
}

/// <summary>Result of checking <c>GET /health</c> on the proxy.</summary>
public sealed record ProxyHealthResult(bool Ok, bool? Vision, string? DefaultModel, string Summary);

/// <summary>
/// Talks to <c>paseo-llm-proxy</c> via its Anthropic-compatible <c>POST /v1/messages</c> endpoint.
/// Sends both <c>Authorization: Bearer</c> and <c>x-api-key</c>, omits adaptive-thinking/output-config
/// fields the proxy ignores, redacts base64 image payloads in history, and supports multi-turn tool loops.
/// </summary>
public sealed class ProxyChatModel : IChatModel
{
    public const string DefaultModel = "antigravity";
    public const string RouteName = "proxy";
    public const string AnthropicVersion = "2023-06-01";
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(150);

    readonly HttpClient _http;
    readonly bool _ownsHttp;
    readonly string _baseUrl;
    readonly string _apiKey;
    readonly string _model;
    readonly AgentSettings _settings;
    readonly List<JsonObject> _history = [];
    readonly List<JsonObject> _pendingUser = [];
    readonly HashSet<string> _unansweredToolIds = [];
    readonly string _systemPrompt;
    AnswerLanguage _language;
    bool _languageNoteDue;

    public ProxyChatModel(string baseUrl, string apiKey, AgentSettings settings, HttpClient? httpClient = null)
    {
        _baseUrl = NormalizeBaseUrl(baseUrl);
        _apiKey = apiKey;
        _settings = settings;
        _model = string.IsNullOrWhiteSpace(settings.ProxyModel) ? DefaultModel : settings.ProxyModel.Trim();
        _language = settings.Language;
        _systemPrompt = SystemPrompt.For(_language);
        _ownsHttp = httpClient is null;
        _http = httpClient ?? new HttpClient { Timeout = DefaultTimeout };
    }

    public string ModelId => _model;
    public string BaseUrl => _baseUrl;
    public string? LastRequestJson { get; private set; }
    public Action<ApiExchange>? Exchanged { get; set; }

    public static string NormalizeBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";
        return url.Trim().TrimEnd('/');
    }

    public static bool IsValidBaseUrl(string? url)
    {
        string normalized = NormalizeBaseUrl(url);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public void SetLanguage(AnswerLanguage language)
    {
        if (language == _language) return;
        _language = language;
        _languageNoteDue = true;
    }

    public void AddUserText(string text) => AddUserMessage(text, []);

    public void AddUserMessage(string text, IReadOnlyList<ScreenFrame> images)
    {
        foreach (string id in _unansweredToolIds)
        {
            _pendingUser.Add(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = id,
                ["content"] = "Stopped by the user before this tool ran.",
                ["is_error"] = true,
            });
        }
        _unansweredToolIds.Clear();

        if (_languageNoteDue)
        {
            _pendingUser.Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = $"[PC Doctor setting changed: from now on, write all answers in {_language.PromptName()}.]",
            });
            _languageNoteDue = false;
        }

        var (safeFrames, notes) = WatchFrameSelector.EnforceSizeLimits(images);
        foreach (var frame in safeFrames)
        {
            _pendingUser.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = "image/jpeg",
                    ["data"] = Convert.ToBase64String(frame.JpegBytes),
                },
            });
        }

        string finalText = notes.Count == 0
            ? text
            : $"{text}\n\nNote about screenshots:\n{string.Join("\n", notes.Select(n => "  - " + n))}";

        _pendingUser.Add(new JsonObject
        {
            ["type"] = "text",
            ["text"] = finalText,
        });
    }

    public void AddToolResults(IReadOnlyList<ToolCallResult> results)
    {
        foreach (var r in results)
        {
            _unansweredToolIds.Remove(r.ToolCallId);
            _pendingUser.Add(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = r.ToolCallId,
                ["content"] = r.Result.Content,
                ["is_error"] = r.Result.IsError,
            });
        }
    }

    public async Task<ModelTurn> NextTurnAsync(IReadOnlyList<ITool> tools, CancellationToken ct)
    {
        // Tool results must come before any images or text in the user message.
        var orderedUser = _pendingUser
            .OrderBy(b => string.Equals(b["type"]?.GetValue<string>(), "tool_result", StringComparison.Ordinal) ? 0 : 1)
            .Select(b => (JsonNode)b.DeepClone())
            .ToArray();

        var userMessage = new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(orderedUser),
        };

        var messages = new JsonArray();
        foreach (var m in _history)
            messages.Add(m.DeepClone());
        messages.Add(userMessage.DeepClone());

        var body = new JsonObject
        {
            ["model"] = _model,
            ["max_tokens"] = _settings.MaxTokens,
            ["system"] = _systemPrompt,
            ["messages"] = messages,
        };

        if (tools.Count > 0)
            body["tools"] = BuildToolsArray(tools);

        string wireJson = body.ToJsonString();
        string redactedRequest = RedactAndPretty(body);
        LastRequestJson = redactedRequest;

        var started = DateTimeOffset.Now;
        using var req = CreateMessagesRequest(_baseUrl, _apiKey, wireJson);
        HttpResponseMessage resp;
        string respText;
        try
        {
            resp = await _http.SendAsync(req, ct);
            respText = await resp.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex)
        {
            string err = ex is OperationCanceledException && ct.IsCancellationRequested
                ? L.T("Stoppet af brugeren", "Stopped by the user", "Stoppad av användaren", "Stoppet av brukeren", "Vom Benutzer gestoppt")
                : SecretMasker.Apply($"{ex.GetType().Name}: {ex.Message}", _apiKey);
            Exchanged?.Invoke(new ApiExchange(started, redactedRequest, null, Seconds(started), err, RouteName));
            throw;
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                string detail = SecretMasker.Apply(ExtractErrorDetail(respText), _apiKey);
                string err = $"HTTP {(int)resp.StatusCode}: {detail}";
                Exchanged?.Invoke(new ApiExchange(started, redactedRequest, null, Seconds(started), err, RouteName));
                throw new ProxyHttpException(resp.StatusCode, detail);
            }

            string prettyResp = SecretMasker.Apply(FormatResponseForHistory(respText, resp), _apiKey);
            Exchanged?.Invoke(new ApiExchange(started, redactedRequest, prettyResp, Seconds(started), null, RouteName));

            using var doc = JsonDocument.Parse(respText);
            var root = doc.RootElement;

            var assistantContent = new JsonArray();
            var text = new StringBuilder();
            var calls = new List<ToolCall>();

            if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (!block.TryGetProperty("type", out var typeProp))
                        continue;
                    string? type = typeProp.GetString();
                    if (type == "text")
                    {
                        string t = block.TryGetProperty("text", out var tp) ? tp.GetString() ?? "" : "";
                        assistantContent.Add(new JsonObject { ["type"] = "text", ["text"] = t });
                        text.Append(t);
                    }
                    else if (type == "tool_use")
                    {
                        string id = block.TryGetProperty("id", out var idp) ? idp.GetString() ?? "" : "";
                        string name = block.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                        JsonElement input = block.TryGetProperty("input", out var inp)
                            ? inp.Clone()
                            : JsonDocument.Parse("{}").RootElement.Clone();

                        assistantContent.Add(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["id"] = id,
                            ["name"] = name,
                            ["input"] = JsonNode.Parse(input.GetRawText()),
                        });
                        calls.Add(new ToolCall(id, name, input));
                        if (!string.IsNullOrEmpty(id))
                            _unansweredToolIds.Add(id);
                    }
                    // Thinking blocks are intentionally ignored on the proxy route.
                }
            }

            // Only commit to history once the call succeeded.
            _history.Add(userMessage);
            _pendingUser.Clear();
            if (assistantContent.Count > 0)
            {
                _history.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = assistantContent,
                });
            }

            string stop = root.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String
                ? sr.GetString() ?? "unknown"
                : "unknown";
            return new ModelTurn(text.ToString(), calls, stop);
        }
    }

    public static async Task<ProxyHealthResult> CheckHealthAsync(string baseUrl, CancellationToken ct, HttpClient? httpClient = null)
    {
        string normalized = NormalizeBaseUrl(baseUrl);
        if (!IsValidBaseUrl(normalized))
            throw new ArgumentException("Invalid proxy URL.");

        bool owns = httpClient is null;
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var resp = await client.GetAsync($"{normalized}/health", ct);
            string body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                return new ProxyHealthResult(false, null, null, $"HTTP {(int)resp.StatusCode}");

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            bool ok = root.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            bool? vision = null;
            if (root.TryGetProperty("capabilities", out var capEl)
                && capEl.ValueKind == JsonValueKind.Object
                && capEl.TryGetProperty("vision", out var visEl)
                && (visEl.ValueKind == JsonValueKind.True || visEl.ValueKind == JsonValueKind.False))
            {
                vision = visEl.GetBoolean();
            }
            string? defaultModel = root.TryGetProperty("defaultModel", out var dmEl) && dmEl.ValueKind == JsonValueKind.String
                ? dmEl.GetString()
                : null;
            string visionLabel = vision switch { true => "vision: true", false => "vision: false", null => "vision: unknown" };
            return new ProxyHealthResult(ok, vision, defaultModel, $"{(ok ? "ok" : "not ok")} ({visionLabel})");
        }
        finally
        {
            if (owns) client.Dispose();
        }
    }

    /// <summary>Checks <c>/health</c> and sends a tiny <c>POST /v1/messages</c> probe to confirm auth and model routing.</summary>
    public static async Task<ProxyHealthResult> TestConnectionAsync(
        string baseUrl, string apiKey, string? model, CancellationToken ct, HttpClient? httpClient = null)
    {
        string normalized = NormalizeBaseUrl(baseUrl);
        if (!IsValidBaseUrl(normalized))
            throw new ArgumentException("Invalid proxy URL.");

        bool owns = httpClient is null;
        var client = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        try
        {
            ProxyHealthResult health;
            try
            {
                health = await CheckHealthAsync(normalized, ct, client);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                health = new ProxyHealthResult(false, null, null, ex.Message);
            }

            string targetModel = string.IsNullOrWhiteSpace(model) ? DefaultModel : model.Trim();
            var body = new JsonObject
            {
                ["model"] = targetModel,
                ["max_tokens"] = 32,
                ["messages"] = new JsonArray
                {
                    new JsonObject { ["role"] = "user", ["content"] = "Reply with the single word OK." },
                },
            };

            using var req = CreateMessagesRequest(normalized, apiKey, body.ToJsonString());
            using var resp = await client.SendAsync(req, ct);
            string respText = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new ProxyHttpException(resp.StatusCode, SecretMasker.Apply(ExtractErrorDetail(respText), apiKey));

            return health with { Ok = true };
        }
        finally
        {
            if (owns) client.Dispose();
        }
    }

    static HttpRequestMessage CreateMessagesRequest(string baseUrl, string apiKey, string jsonBody)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1/messages")
        {
            Content = new StringContent(jsonBody, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicVersion);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return req;
    }

    static JsonArray BuildToolsArray(IReadOnlyList<ITool> tools)
    {
        var arr = new JsonArray();
        foreach (var tool in tools)
        {
            var schema = tool.InputSchema is not null
                ? JsonNode.Parse(tool.InputSchema.ToJsonString())
                : new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };

            arr.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = schema,
            });
        }
        return arr;
    }

    static string ExtractErrorDetail(string respText)
    {
        if (string.IsNullOrWhiteSpace(respText))
            return "empty response";
        try
        {
            using var doc = JsonDocument.Parse(respText);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String)
                    return err.GetString() ?? respText;
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    return msg.GetString() ?? respText;
            }
            if (root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
                return m.GetString() ?? respText;
        }
        catch (JsonException) { }
        return respText.Length > 300 ? respText[..300] + "…" : respText;
    }

    static string FormatResponseForHistory(string respText, HttpResponseMessage resp)
    {
        string visionHeader = resp.Headers.TryGetValues("X-Paseo-Vision", out var vals)
            ? string.Join(",", vals)
            : "";
        try
        {
            var node = JsonNode.Parse(respText);
            if (node is JsonObject obj && !string.IsNullOrEmpty(visionHeader))
                obj["_x_paseo_vision"] = visionHeader;
            AnthropicChatModel.RedactBase64Images(node);
            return node?.ToJsonString(Readable) ?? respText;
        }
        catch (JsonException) { return respText; }
    }

    static string RedactAndPretty(JsonObject body)
    {
        var copy = body.DeepClone();
        AnthropicChatModel.RedactBase64Images(copy);
        return copy.ToJsonString(Readable);
    }

    static double Seconds(DateTimeOffset started) => (DateTimeOffset.Now - started).TotalSeconds;

    static readonly JsonSerializerOptions Readable = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public void Dispose()
    {
        if (_ownsHttp)
            _http.Dispose();
    }
}

/// <summary>
/// Tries <see cref="ProxyChatModel"/> first and falls back to direct <see cref="AnthropicChatModel"/>
/// on network failure, timeout, HTTP 429, 502, or 503 (only when an Anthropic key is configured).
/// Auth/config errors (400/401/403) are NEVER silently masked and propagate directly.
/// </summary>
public sealed class FallbackChatModel : IChatModel
{
    readonly ProxyChatModel _proxy;
    readonly AnthropicChatModel? _fallback;
    readonly List<string> _transcriptNotes = [];
    string? _pendingText;
    IReadOnlyList<ScreenFrame> _pendingImages = [];
    List<ToolCallResult> _pendingToolResults = [];
    bool _usingFallback;
    bool _proxyCompletedAnyTurn;

    public FallbackChatModel(ProxyChatModel proxy, AnthropicChatModel? fallback)
    {
        _proxy = proxy;
        _fallback = fallback;
    }

    public string ActiveRoute => _usingFallback ? "anthropic-fallback" : ProxyChatModel.RouteName;
    public bool FellBack => _usingFallback;
    public string? LastRequestJson => _usingFallback ? _fallback?.LastRequestJson : _proxy.LastRequestJson;

    public Action<ApiExchange>? Exchanged
    {
        set
        {
            _proxy.Exchanged = value;
            if (_fallback is not null)
            {
                _fallback.Exchanged = value is null
                    ? null
                    : x => value(x with { Route = "anthropic-fallback" });
            }
        }
    }

    public void SetLanguage(AnswerLanguage language)
    {
        _proxy.SetLanguage(language);
        _fallback?.SetLanguage(language);
    }

    public void AddUserText(string text) => AddUserMessage(text, []);

    public void AddUserMessage(string text, IReadOnlyList<ScreenFrame> images)
    {
        _pendingText = text;
        _pendingImages = images;
        _pendingToolResults.Clear();
        if (_usingFallback && _fallback is not null)
        {
            _fallback.AddUserMessage(text, images);
            return;
        }
        _proxy.AddUserMessage(text, images);
        if (!_proxyCompletedAnyTurn)
            _fallback?.AddUserMessage(text, images);
        _transcriptNotes.Add($"User: {Truncate(text, 2000)}");
    }

    public void AddToolResults(IReadOnlyList<ToolCallResult> results)
    {
        _pendingToolResults.AddRange(results);
        if (_usingFallback && _fallback is not null)
        {
            _fallback.AddToolResults(results);
            return;
        }
        _proxy.AddToolResults(results);
        foreach (var r in results)
            _transcriptNotes.Add($"Tool result ({r.ToolCallId}): {Truncate(r.Result.Content, 3000)}");
    }

    public async Task<ModelTurn> NextTurnAsync(IReadOnlyList<ITool> tools, CancellationToken ct)
    {
        if (_usingFallback && _fallback is not null)
            return await _fallback.NextTurnAsync(tools, ct);

        try
        {
            var turn = await _proxy.NextTurnAsync(tools, ct);
            _proxyCompletedAnyTurn = true;
            if (!string.IsNullOrWhiteSpace(turn.Text))
                _transcriptNotes.Add($"Assistant: {Truncate(turn.Text, 2000)}");
            return turn;
        }
        catch (Exception ex) when (CanFallback(ex, ct))
        {
            _usingFallback = true;
            // If the proxy already completed earlier turns (e.g. a tool_use turn), give the fallback
            // a clean plain-text recap so there are no orphan tool_use_ids in Anthropic's message list.
            if (_proxyCompletedAnyTurn)
            {
                string recap = "[Fallback note: the home proxy became unavailable mid-conversation. Here is what happened so far:]\n"
                               + string.Join("\n", _transcriptNotes.TakeLast(12));
                _fallback!.AddUserMessage(recap, _pendingImages);
            }
            return await _fallback!.NextTurnAsync(tools, ct);
        }
    }

    bool CanFallback(Exception ex, CancellationToken ct)
    {
        if (_fallback is null || ct.IsCancellationRequested)
            return false;
        return ex switch
        {
            HttpRequestException => true,
            TaskCanceledException => true, // timeout, since ct was not cancelled
            ProxyHttpException p => p.IsFallbackEligible,
            _ => false,
        };
    }

    static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
