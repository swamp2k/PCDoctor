using Avalonia.Controls;
using PCDoctor.Agent;
using PCDoctor.Core;

namespace PCDoctor.App;

public partial class SettingsWindow : Window
{
    readonly AgentSettings _settings;
    readonly ISecretStore _secrets;
    readonly ISecretStore _proxySecrets;

    public SettingsWindow() : this(new AgentSettings(), new EnvironmentSecretStore(), new EnvironmentSecretStore("PCDOCTOR_PROXY_API_KEY")) { }

    public SettingsWindow(AgentSettings settings, ISecretStore secrets, ISecretStore proxySecrets)
    {
        InitializeComponent();
        _settings = settings;
        _secrets = secrets;
        _proxySecrets = proxySecrets;

        ProxyUrlBox.Text = settings.ProxyBaseUrl ?? "";
        ProxyModelBox.Text = string.IsNullOrWhiteSpace(settings.ProxyModel) ? ProxyChatModel.DefaultModel : settings.ProxyModel;
        IterationsBox.Value = settings.MaxIterations;
        TimeoutBox.Value = settings.ShellTimeoutSeconds;
        MaxTimeoutBox.Value = settings.MaxShellTimeoutSeconds;
        OutputBox.Value = settings.MaxOutputChars;
        RefreshStatus();

        SaveProxyButton.Click += (_, _) =>
        {
            string url = ProxyChatModel.NormalizeBaseUrl(ProxyUrlBox.Text);
            if (url.Length > 0 && !ProxyChatModel.IsValidBaseUrl(url))
            {
                ProxyTestResult.Text = L.T(
                    "Proxy-URL skal starte med http:// eller https://.",
                    "Proxy URL must start with http:// or https://.",
                    "Proxy-URL måste börja med http:// eller https://.",
                    "Proxy-URL må starte med http:// eller https://.",
                    "Die Proxy-URL muss mit http:// oder https:// beginnen.");
                return;
            }

            _settings.ProxyBaseUrl = url.Length == 0 ? null : url;
            string model = ProxyModelBox.Text?.Trim() ?? "";
            _settings.ProxyModel = model.Length == 0 ? ProxyChatModel.DefaultModel : model;
            ProxyModelBox.Text = _settings.ProxyModel;

            string key = ProxyKeyBox.Text?.Trim() ?? "";
            try
            {
                if (key.Length > 0)
                {
                    _proxySecrets.Write(key);
                    ProxyKeyBox.Text = "";
                }
                Services.SaveSettings(_settings);
                ProxyTestResult.Text = L.T("Proxy-indstillinger er gemt.", "Proxy settings saved.", "Proxy-inställningar sparade.", "Proxy-innstillinger lagret.", "Proxy-Einstellungen gespeichert.");
            }
            catch (Exception ex) { ProxyTestResult.Text = ex.Message; }
            RefreshStatus();
        };
        RemoveProxyKeyButton.Click += (_, _) =>
        {
            _proxySecrets.Delete();
            ProxyTestResult.Text = L.T("Proxy-nøglen er fjernet.", "The proxy key is removed.", "Proxy-nyckeln är borttagen.", "Proxy-nøkkelen er fjernet.", "Der Proxy-Schlüssel wurde entfernt.");
            RefreshStatus();
        };
        TestProxyButton.Click += async (_, _) =>
        {
            string url = ProxyChatModel.NormalizeBaseUrl(ProxyUrlBox.Text);
            if (!ProxyChatModel.IsValidBaseUrl(url))
            {
                ProxyTestResult.Text = L.T("Indtast en gyldig proxy-URL først.", "Enter a valid proxy URL first.", "Ange en giltig proxy-URL först.", "Skriv inn en gyldig proxy-URL først.", "Gib zuerst eine gültige Proxy-URL ein.");
                return;
            }
            string? key = !string.IsNullOrWhiteSpace(ProxyKeyBox.Text) ? ProxyKeyBox.Text.Trim() : _proxySecrets.Read();
            if (string.IsNullOrWhiteSpace(key))
            {
                ProxyTestResult.Text = L.T("Gem en proxy-nøgle først.", "Save a proxy key first.", "Spara en proxy-nyckel först.", "Lagre en proxy-nøkkel først.", "Speichere zuerst einen Proxy-Schlüssel.");
                return;
            }
            string model = string.IsNullOrWhiteSpace(ProxyModelBox.Text) ? ProxyChatModel.DefaultModel : ProxyModelBox.Text.Trim();
            ProxyTestResult.Text = L.T("Tester proxy…", "Testing proxy…", "Testar proxy…", "Tester proxy…", "Teste Proxy…");
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var health = await ProxyChatModel.TestConnectionAsync(url, key, model, cts.Token);
                ProxyTestResult.Text = L.T(
                    $"Proxy virker ({health.Summary}).",
                    $"Proxy works ({health.Summary}).",
                    $"Proxy fungerar ({health.Summary}).",
                    $"Proxy virker ({health.Summary}).",
                    $"Proxy funktioniert ({health.Summary}).");
            }
            catch (ProxyHttpException ex)
            {
                ProxyTestResult.Text = L.T(
                    $"Proxy fejlede (HTTP {(int)ex.StatusCode}): {ex.Detail}",
                    $"Proxy failed (HTTP {(int)ex.StatusCode}): {ex.Detail}",
                    $"Proxy misslyckades (HTTP {(int)ex.StatusCode}): {ex.Detail}",
                    $"Proxy feilet (HTTP {(int)ex.StatusCode}): {ex.Detail}",
                    $"Proxy fehlgeschlagen (HTTP {(int)ex.StatusCode}): {ex.Detail}");
            }
            catch (Exception ex)
            {
                ProxyTestResult.Text = L.T("Proxy fejlede: ", "Proxy failed: ", "Proxy misslyckades: ", "Proxy feilet: ", "Proxy fehlgeschlagen: ") + ex.Message;
            }
        };

        SaveKeyButton.Click += (_, _) =>
        {
            string key = KeyBox.Text?.Trim() ?? "";
            if (key.Length == 0) { TestResult.Text = L.T("Indsæt en nøgle først.", "Paste a key first.", "Klistra in en nyckel först.", "Lim inn en nøkkel først.", "Füge zuerst einen Schlüssel ein."); return; }
            try
            {
                _secrets.Write(key);
                KeyBox.Text = "";
                TestResult.Text = L.T("Nøglen er gemt.", "The key is saved.", "Nyckeln är sparad.", "Nøkkelen er lagret.", "Der Schlüssel ist gespeichert.");
            }
            catch (Exception ex) { TestResult.Text = ex.Message; }
            RefreshStatus();
        };
        RemoveKeyButton.Click += (_, _) =>
        {
            _secrets.Delete();
            TestResult.Text = L.T("Nøglen er fjernet.", "The key is removed.", "Nyckeln är borttagen.", "Nøkkelen er fjernet.", "Der Schlüssel wurde entfernt.");
            RefreshStatus();
        };
        TestButton.Click += async (_, _) =>
        {
            string? key = _secrets.Read();
            if (string.IsNullOrWhiteSpace(key)) { TestResult.Text = L.T("Gem en nøgle først.", "Save a key first.", "Spara en nyckel först.", "Lagre en nøkkel først.", "Speichere zuerst einen Schlüssel."); return; }
            TestResult.Text = L.T("Tester…", "Testing…", "Testar…", "Tester…", "Teste…");
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                await AnthropicChatModel.TestConnectionAsync(key, cts.Token);
                TestResult.Text = L.T("Anthropic-forbindelsen virker.", "The Anthropic connection works.", "Anthropic-anslutningen fungerar.", "Anthropic-forbindelsen virker.", "Die Anthropic-Verbindung funktioniert.");
            }
            catch (Exception ex) { TestResult.Text = L.T("Anthropic-forbindelsen fejlede: ", "The Anthropic connection failed: ", "Anthropic-anslutningen misslyckades: ", "Anthropic-forbindelsen feilet: ", "Die Anthropic-Verbindung ist fehlgeschlagen: ") + ex.Message; }
        };
        SaveLimitsButton.Click += (_, _) =>
        {
            _settings.MaxIterations = (int)(IterationsBox.Value ?? 25);
            _settings.ShellTimeoutSeconds = (int)(TimeoutBox.Value ?? 60);
            _settings.MaxShellTimeoutSeconds = Math.Max(_settings.ShellTimeoutSeconds, (int)(MaxTimeoutBox.Value ?? 600));
            _settings.MaxOutputChars = (int)(OutputBox.Value ?? 20000);
            try
            {
                Services.SaveSettings(_settings);
                LimitsResult.Text = L.T("Gemt.", "Saved.", "Sparat.", "Lagret.", "Gespeichert.");
            }
            catch (Exception ex) { LimitsResult.Text = ex.Message; }
        };
    }

    void RefreshStatus()
    {
        bool hasAnthropic = !string.IsNullOrWhiteSpace(_secrets.Read());
        bool hasProxyKey = !string.IsNullOrWhiteSpace(_proxySecrets.Read());
        bool hasProxy = ProxyChatModel.IsValidBaseUrl(_settings.ProxyBaseUrl) && hasProxyKey;

        ProxyKeyStatus.Text = hasProxyKey
            ? L.T("Status: en proxy-nøgle er gemt.", "Status: a proxy key is saved.", "Status: en proxy-nyckel är sparad.", "Status: en proxy-nøkkel er lagret.", "Status: ein Proxy-Schlüssel ist gespeichert.")
            : L.T("Status: ingen proxy-nøgle gemt.", "Status: no proxy key saved.", "Status: ingen proxy-nyckel sparad.", "Status: ingen proxy-nøkkel lagret.", "Status: kein Proxy-Schlüssel gespeichert.");

        KeyStatus.Text = hasAnthropic
            ? L.T("Status: en Anthropic-nøgle er gemt.", "Status: an Anthropic key is saved.", "Status: en Anthropic-nyckel är sparad.", "Status: en Anthropic-nøkkel er lagret.", "Status: ein Anthropic-Schlüssel ist gespeichert.")
            : L.T("Status: ingen Anthropic-nøgle gemt.", "Status: no Anthropic key saved.", "Status: ingen Anthropic-nyckel sparad.", "Status: ingen Anthropic-nøkkel lagret.", "Status: kein Anthropic-Schlüssel gespeichert.");

        string proxyModel = string.IsNullOrWhiteSpace(_settings.ProxyModel) ? ProxyChatModel.DefaultModel : _settings.ProxyModel;
        if (hasProxy && hasAnthropic)
            ModelInfo.Text = $"Primary: proxy ({proxyModel}) · Fallback: {AnthropicChatModel.ModelId} (Claude Haiku 5.5).";
        else if (hasProxy)
            ModelInfo.Text = $"Primary: proxy ({proxyModel}) · No Anthropic fallback key saved.";
        else
            ModelInfo.Text = $"{AnthropicChatModel.ModelId} (Claude Haiku 5.5), adaptive thinking, effort: medium.";
    }
}
