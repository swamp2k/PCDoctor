namespace PCDoctor.Core;

/// <summary>Adjustable limits that stop runaway sessions without blocking deep troubleshooting.</summary>
public sealed class AgentSettings
{
    /// <summary>Max model round-trips per question.</summary>
    public int MaxIterations { get; set; } = 25;

    /// <summary>Default time limit for one shell command.</summary>
    public int ShellTimeoutSeconds { get; set; } = 60;

    /// <summary>The model may ask for a longer limit, up to this.</summary>
    public int MaxShellTimeoutSeconds { get; set; } = 600;

    /// <summary>Tool output longer than this is cut; the full output is saved to a file.</summary>
    public int MaxOutputChars { get; set; } = 20_000;

    /// <summary>The language the agent answers in.</summary>
    public AnswerLanguage Language { get; set; } = AnswerLanguage.Danish;

    /// <summary>Max tokens per model reply.</summary>
    public int MaxTokens { get; set; } = 16_000;

    /// <summary>
    /// Time of the newest graphics-card / hardware hang the user has already been told about at startup.
    /// Null until the first notice; the first check then looks back 48 hours.
    /// </summary>
    public DateTimeOffset? LastFaultSeen { get; set; }

    /// <summary>
    /// Optional home LLM proxy base URL (e.g. http://192.168.50.50:8787).
    /// When set together with a proxy API key in the OS secret store, requests try the proxy first.
    /// </summary>
    public string? ProxyBaseUrl { get; set; }

    /// <summary>
    /// Model name sent to the proxy. Defaults to "antigravity" so the proxy's configured default decides.
    /// </summary>
    public string ProxyModel { get; set; } = "antigravity";
}
