using System.Globalization;
using System.Text;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using PCDoctor.Core;

namespace PCDoctor.App;

/// <summary>One screenshot tile in the Case Card's Instant Replay filmstrip.</summary>
public sealed class WatchFrameTile : IDisposable
{
    public Bitmap Thumbnail { get; }
    public string TimeLabel { get; }
    public string Caption { get; }

    public WatchFrameTile(Bitmap thumbnail, string timeLabel, string caption)
    {
        Thumbnail = thumbnail;
        TimeLabel = timeLabel;
        Caption = caption;
    }

    public void Dispose() => Thumbnail.Dispose();
}

/// <summary>
/// The "Show me" page: idle entry screen -> hides main window behind WatchBarWindow ->
/// analyzes the captured frames + flight recorder -> displays the Case Card.
/// </summary>
public partial class ShowMePage : UserControl
{
    readonly Func<IPerfSampler?> _createSampler;
    readonly Func<IScreenCapture?> _createCapture;
    readonly Func<WatchSessionResult, Action<string>, CancellationToken, Task<string?>> _analyze;
    readonly Action _openChat;
    readonly Action<bool> _setMainWindowHidden;

    CancellationTokenSource? _watchCts;
    CancellationTokenSource? _analyzeCts;
    WatchBarWindow? _bar;
    readonly List<WatchFrameTile> _tiles = [];

    public ShowMePage(
        Func<IPerfSampler?> createSampler,
        Func<IScreenCapture?> createCapture,
        Func<WatchSessionResult, Action<string>, CancellationToken, Task<string?>> analyze,
        Action openChat,
        Action<bool> setMainWindowHidden)
    {
        _createSampler = createSampler;
        _createCapture = createCapture;
        _analyze = analyze;
        _openChat = openChat;
        _setMainWindowHidden = setMainWindowHidden;

        InitializeComponent();

        WatchButton.Click += async (_, _) => await StartWatchingAsync();
        WatchAgainTopButton.Click += (_, _) => ShowEntry();
        WatchAgainButton.Click += (_, _) => ShowEntry();
        ContinueChatButton.Click += (_, _) => _openChat();
        CancelAnalysisButton.Click += (_, _) => _analyzeCts?.Cancel();
    }

    public void Shutdown()
    {
        _watchCts?.Cancel();
        _analyzeCts?.Cancel();
        CloseBar();
        ClearTiles();
    }

    void ShowEntry()
    {
        EntryPanel.IsVisible = true;
        BusyPanel.IsVisible = false;
        CasePanel.IsVisible = false;
    }

    void ShowBusy(string status)
    {
        EntryPanel.IsVisible = false;
        BusyPanel.IsVisible = true;
        CasePanel.IsVisible = false;
        BusyStatusText.Text = status;
    }

    void ShowCase()
    {
        EntryPanel.IsVisible = false;
        BusyPanel.IsVisible = false;
        CasePanel.IsVisible = true;
    }

    async Task StartWatchingAsync()
    {
        if (_watchCts is not null || _analyzeCts is not null)
            return;

        _watchCts = new CancellationTokenSource();
        var ct = _watchCts.Token;

        var sampler = _createSampler();
        var capture = _createCapture();
        var session = new WatchSession(sampler, capture);

        _bar = new WatchBarWindow();
        _bar.HappenedClicked += () =>
        {
            Task.Run(() =>
            {
                session.MarkHappened();
                _watchCts?.Cancel();
            });
        };
        _bar.StopClicked += () => _watchCts?.Cancel();
        _bar.Show();
        _setMainWindowHidden(true);

        WatchSessionResult result;
        try
        {
            result = await Task.Run(() => session.RunAsync(
                sec => Dispatcher.UIThread.Post(() => _bar?.UpdateElapsed(sec)),
                ct));
        }
        finally
        {
            CloseBar();
            _setMainWindowHidden(false);
            _watchCts.Dispose();
            _watchCts = null;
            if (sampler is IDisposable d)
                d.Dispose();
        }

        await RunAnalysisAsync(result);
    }

    async Task RunAnalysisAsync(WatchSessionResult result)
    {
        ShowBusy(L.T(
            "Sender øjebliksbilleder og målinger til PC Doctor …",
            "Sending screenshots and flight recorder to PC Doctor …",
            "Skickar skärmbilder och mätvärden till PC Doctor …",
            "Sender skjermbilder og målinger til PC Doctor …",
            "Sende Screenshots und Messwerte an PC Doctor …"));

        _analyzeCts = new CancellationTokenSource();
        string? verdict = null;
        try
        {
            verdict = await _analyze(
                result,
                status => Dispatcher.UIThread.Post(() => BusyStatusText.Text = status),
                _analyzeCts.Token);
        }
        finally
        {
            _analyzeCts.Dispose();
            _analyzeCts = null;
        }

        if (verdict is null)
        {
            ShowEntry();
            return;
        }

        PopulateCaseCard(result, verdict);
        ShowCase();
    }

    void PopulateCaseCard(WatchSessionResult result, string verdict)
    {
        int secs = Math.Max(1, (int)Math.Round(result.DurationSeconds));
        string win = string.IsNullOrWhiteSpace(result.PrimaryWindow) ? "" : $" · {result.PrimaryWindow}";
        SessionMetaText.Text = L.T(
            $"Kiggede med i {secs} sekunder{win}",
            $"Watched for {secs} seconds{win}",
            $"Tittade i {secs} sekunder{win}",
            $"Så med i {secs} sekunder{win}",
            $"{secs} Sekunden zugeschaut{win}");

        VerdictText.Markdown = verdict;

        ClearTiles();
        foreach (var frame in result.KeyFrames)
        {
            try
            {
                using var ms = new MemoryStream(frame.JpegBytes);
                var bmp = new Bitmap(ms);
                string timeLabel = FormatTime(frame.Seconds);
                if (result.MarkedSeconds is { } m && Math.Abs(frame.Seconds - m) <= 1.5)
                    timeLabel += " · " + L.T("Det skete", "It happened", "Det hände", "Det skjedde", "Es ist passiert");
                string caption = !string.IsNullOrWhiteSpace(frame.ActiveWindow)
                    ? frame.ActiveWindow!
                    : L.T("Skærmbillede", "Screen capture", "Skärmbild", "Skjermbilde", "Bildschirmaufnahme");
                _tiles.Add(new WatchFrameTile(bmp, timeLabel, caption));
            }
            catch (Exception) { /* skip unreadable frame */ }
        }

        FilmstripList.ItemsSource = _tiles.ToList();
        FilmstripSection.IsVisible = _tiles.Count > 0;

        TechDetailsText.Text = BuildTechDetails(result);
    }

    static string BuildTechDetails(WatchSessionResult result)
    {
        var sb = new StringBuilder();
        var summary = result.Recording.Samples.Count > 0 ? PerfSummary.From(result.Recording) : null;
        if (summary is not null)
        {
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "CPU: avg {0:0}% · peak {1:0}%   |   RAM: avg {2:0}% · peak {3:0.0} GB",
                summary.Cpu.Average, summary.Cpu.Max, summary.Ram.Average, summary.MaxRamUsedGb));
            if (summary.Gpu is { } gpu)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "GPU: avg {0:0}% · peak {1:0}%", gpu.Average, gpu.Max));
            if (summary.Disk is { } disk)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Disk: avg {0:0}% · peak {1:0}%", disk.Average, disk.Max));
            if (summary.Ping is { } ping)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "Ping: avg {0:0} ms · peak {1:0} ms · {2} spikes", ping.AverageMs, ping.MaxMs, ping.Spikes));
            if (summary.TopProcesses.Count > 0)
                sb.AppendLine("Top: " + string.Join(", ", summary.TopProcesses.Take(4).Select(p => $"{p.Name} ({p.AverageCpu:0}%)")));
        }
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "Frames sent: {0} JPEG (from {1} captured in memory)",
            result.KeyFrames.Count, result.TotalFramesCaptured));
        return sb.ToString().TrimEnd();
    }

    static string FormatTime(double seconds)
    {
        int total = Math.Max(0, (int)Math.Round(seconds));
        return $"{total / 60}:{total % 60:00}";
    }

    void CloseBar()
    {
        if (_bar is null)
            return;
        try { _bar.Close(); } catch (Exception) { }
        _bar = null;
    }

    void ClearTiles()
    {
        FilmstripList.ItemsSource = null;
        foreach (var t in _tiles)
            t.Dispose();
        _tiles.Clear();
    }
}
