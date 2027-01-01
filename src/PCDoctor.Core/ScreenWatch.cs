using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace PCDoctor.Core;

/// <summary>
/// One compressed screenshot captured during a "Show me" watch session, kept in memory only.
/// </summary>
public sealed record ScreenFrame(
    double Seconds,
    byte[] JpegBytes,
    int Width,
    int Height,
    string? ActiveWindow = null,
    string? ActiveProcess = null)
{
    public int Kilobytes => Math.Max(1, (JpegBytes.Length + 512) / 1024);
}

/// <summary>
/// Captures a single scaled JPEG screenshot of the primary display plus the foreground window name.
/// Returns null when screen capture is unavailable (for example on Wayland without a capture tool).
/// </summary>
public interface IScreenCapture
{
    ScreenFrame? Capture(double seconds);
}

/// <summary>
/// Everything collected during one "Show me" session: the flight recorder metrics, up to 4 key
/// screenshots selected around the problem moment, and when the user pressed "It happened".
/// </summary>
public sealed record WatchSessionResult(
    PerfRecording Recording,
    IReadOnlyList<ScreenFrame> KeyFrames,
    double? MarkedSeconds,
    double DurationSeconds,
    string? PrimaryWindow,
    int TotalFramesCaptured,
    IReadOnlyList<string>? FrameNotes = null);

/// <summary>
/// Picks up to 4 representative frames from a watch session's in-memory ring buffer so we send
/// only the most informative moments to the model (matching the proxy's 4-image limit).
/// </summary>
public static class WatchFrameSelector
{
    public const int MaxKeyFrames = 4;
    public const int MaxSingleImageBytes = 6 * 1024 * 1024; // 6 MB per image (proxy limit)
    public const int MaxTotalImageBytes = 12 * 1024 * 1024; // 12 MB total (proxy limit)

    /// <summary>
    /// Chooses up to <paramref name="maxFrames"/> frames ordered chronologically:
    /// an earlier baseline frame, frames right around the anchor (marked moment or worst perf spike),
    /// and the final frame.
    /// </summary>
    public static IReadOnlyList<ScreenFrame> Select(
        IReadOnlyList<ScreenFrame> buffer,
        IReadOnlyList<PerfSample> samples,
        double? markedSeconds,
        int maxFrames = MaxKeyFrames)
    {
        if (buffer.Count == 0 || maxFrames <= 0)
            return [];
        if (buffer.Count <= maxFrames)
            return buffer.OrderBy(f => f.Seconds).ToList();

        var ordered = buffer.OrderBy(f => f.Seconds).ToList();
        double anchor = markedSeconds ?? FindSpikeSeconds(samples) ?? ordered[^1].Seconds;

        int anchorIdx = NearestIndex(ordered, anchor);
        var chosen = new SortedSet<int>();

        // 1. Anchor frame (when "It happened" was pressed, or worst performance spike)
        chosen.Add(anchorIdx);

        // 2. Frame immediately before the anchor (shows what led up to the issue)
        if (anchorIdx > 0 && chosen.Count < maxFrames)
            chosen.Add(anchorIdx - 1);

        // 3. Final frame (shows the resulting error dialog or desktop state)
        if (chosen.Count < maxFrames)
            chosen.Add(ordered.Count - 1);

        // 4. Baseline "before" frame (around 8–12s before anchor, or earliest in buffer)
        if (chosen.Count < maxFrames)
        {
            int beforeIdx = NearestIndex(ordered, Math.Max(ordered[0].Seconds, anchor - 10));
            if (chosen.Contains(beforeIdx))
                beforeIdx = 0;
            chosen.Add(beforeIdx);
        }

        // Fill any remaining slot if a caller asked for more than 4
        if (chosen.Count < maxFrames)
        {
            if (anchorIdx + 1 < ordered.Count && !chosen.Contains(anchorIdx + 1))
                chosen.Add(anchorIdx + 1);
            else if (anchorIdx >= 2 && !chosen.Contains(anchorIdx - 2))
                chosen.Add(anchorIdx - 2);
            else if (!chosen.Contains(0))
                chosen.Add(0);
        }

        return chosen.Select(i => ordered[i]).ToList();
    }

    /// <summary>
    /// Drops empty, oversized (>6 MB each), excess (>maxFrames), or oldest frames over the 12 MB total budget
    /// so requests stay within the proxy's image limits instead of failing.
    /// </summary>
    public static (IReadOnlyList<ScreenFrame> Frames, IReadOnlyList<string> Notes) EnforceSizeLimits(
        IReadOnlyList<ScreenFrame> frames,
        int maxFrames = MaxKeyFrames,
        int maxSingleBytes = MaxSingleImageBytes,
        int maxTotalBytes = MaxTotalImageBytes)
    {
        var kept = new List<ScreenFrame>(frames.Count);
        var notes = new List<string>();

        foreach (var frame in frames)
        {
            if (frame.JpegBytes.Length == 0)
                continue;
            if (frame.JpegBytes.Length > maxSingleBytes)
            {
                notes.Add(string.Format(CultureInfo.InvariantCulture,
                    "Dropped frame at {0:0.0}s ({1:0.1} MB exceeds the {2:0.#} MB per-image limit).",
                    frame.Seconds, frame.JpegBytes.Length / (1024.0 * 1024.0), maxSingleBytes / (1024.0 * 1024.0)));
                continue;
            }
            kept.Add(frame);
        }

        while (kept.Count > maxFrames)
        {
            var dropped = kept[0];
            kept.RemoveAt(0);
            notes.Add(string.Format(CultureInfo.InvariantCulture,
                "Dropped earliest frame at {0:0.0}s (max {1} images).",
                dropped.Seconds, maxFrames));
        }

        long totalBytes = kept.Sum(f => (long)f.JpegBytes.Length);
        while (totalBytes > maxTotalBytes && kept.Count > 0)
        {
            var dropped = kept[0];
            kept.RemoveAt(0);
            totalBytes -= dropped.JpegBytes.Length;
            notes.Add(string.Format(CultureInfo.InvariantCulture,
                "Dropped earliest frame at {0:0.0}s to stay within the {1:0.#} MB total image limit.",
                dropped.Seconds, maxTotalBytes / (1024.0 * 1024.0)));
        }

        return (kept, notes);
    }

    /// <summary>
    /// Finds the timestamp of the most severe performance anomaly in the samples
    /// (100% disk/CPU/GPU saturation, lost ping, or sharp jump). Null if no samples exist.
    /// </summary>
    public static double? FindSpikeSeconds(IReadOnlyList<PerfSample> samples)
    {
        if (samples.Count == 0)
            return null;

        double bestScore = -1;
        double bestSeconds = samples[^1].Seconds;

        foreach (var s in samples)
        {
            double score = s.Cpu * 0.8
                + (s.Gpu ?? 0) * 0.7
                + (s.Disk ?? 0) * 1.1
                + (s.Ram > 90 ? 40 : 0)
                + (s.PingLost ? 60 : (s.PingMs is > 150 ? 35 : 0))
                + (s.GpuQueryMs is > 500 ? 70 : 0);

            if (score > bestScore)
            {
                bestScore = score;
                bestSeconds = s.Seconds;
            }
        }
        return bestSeconds;
    }

    static int NearestIndex(IReadOnlyList<ScreenFrame> ordered, double seconds)
    {
        int best = 0;
        double bestDiff = double.MaxValue;
        for (int i = 0; i < ordered.Count; i++)
        {
            double diff = Math.Abs(ordered[i].Seconds - seconds);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = i;
            }
        }
        return best;
    }
}

/// <summary>
/// Builds the structured user message sent to PC Doctor after a "Show me" recording finishes.
/// </summary>
public static class WatchPromptBuilder
{
    public static string Build(WatchSessionResult result, PerfSummary? summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The user used 'Show me' so you can watch what went wrong instead of explaining it.");
        sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "Watch duration: {0:0.0} seconds.", result.DurationSeconds));

        if (!string.IsNullOrWhiteSpace(result.PrimaryWindow))
            sb.AppendLine($"Main window on screen: {result.PrimaryWindow}");

        if (result.MarkedSeconds is { } marked)
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "The user clicked 'It happened' at {0:0.0}s.", marked));
        else
            sb.AppendLine("The user clicked 'Stop' without marking a specific second (focus on the worst spike or final frames).");

        if (result.KeyFrames.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Attached screenshots ({result.KeyFrames.Count} key frames in chronological order):");
            for (int i = 0; i < result.KeyFrames.Count; i++)
            {
                var f = result.KeyFrames[i];
                string win = string.IsNullOrWhiteSpace(f.ActiveWindow) ? "" : $" — window: {f.ActiveWindow}";
                string proc = string.IsNullOrWhiteSpace(f.ActiveProcess) ? "" : $" ({f.ActiveProcess})";
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "  Frame {0}: at {1:0.0}s ({2}x{3}){4}{5}",
                    i + 1, f.Seconds, f.Width, f.Height, win, proc));
            }
        }
        else
        {
            sb.AppendLine("No screenshots were captured on this system; rely on the flight recorder metrics and your diagnostic tools.");
        }

        if (result.FrameNotes is { Count: > 0 } notes)
        {
            sb.AppendLine("Note about screenshots:");
            foreach (var note in notes)
                sb.AppendLine($"  - {note}");
        }

        if (summary is not null)
        {
            sb.AppendLine();
            sb.AppendLine("Flight recorder summary:");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "- CPU: avg {0:0}%, max {1:0}%, >90% for {2:0}% of time",
                summary.Cpu.Average, summary.Cpu.Max, summary.Cpu.PercentOfTimeAbove90));
            if (summary.Gpu is { } gpu)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "- GPU: avg {0:0}%, max {1:0}%, >90% for {2:0}% of time",
                    gpu.Average, gpu.Max, gpu.PercentOfTimeAbove90));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "- RAM: avg {0:0}%, max {1:0}% (peak {2:0.0} GB)",
                summary.Ram.Average, summary.Ram.Max, summary.MaxRamUsedGb));
            if (summary.Disk is { } disk)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "- Disk: avg {0:0}%, max {1:0}%, >90% for {2:0}% of time",
                    disk.Average, disk.Max, disk.PercentOfTimeAbove90));
            if (summary.Ping is { } ping)
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "- Ping: avg {0:0} ms, max {1:0} ms, {2} spikes, {3:0}% lost",
                    ping.AverageMs, ping.MaxMs, ping.Spikes, ping.LostPercent));
            if (summary.TopProcesses.Count > 0)
            {
                string procs = string.Join(", ", summary.TopProcesses.Take(4)
                    .Select(p => string.Format(CultureInfo.InvariantCulture, "{0} ({1:0}%)", p.Name, p.AverageCpu)));
                sb.AppendLine($"- Top CPU processes: {procs}");
            }
        }

        // Include the 8 samples closest to the marked/spike moment for exact correlation
        if (result.Recording.Samples.Count > 0)
        {
            double anchor = result.MarkedSeconds
                ?? WatchFrameSelector.FindSpikeSeconds(result.Recording.Samples)
                ?? result.Recording.Samples[^1].Seconds;

            var window = result.Recording.Samples
                .Where(s => Math.Abs(s.Seconds - anchor) <= 5.0)
                .Take(10)
                .ToList();

            if (window.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("Flight recorder around the moment (second by second):");
                foreach (var s in window)
                {
                    sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "  {0:0.0}s: CPU {1:0}%, GPU {2}, RAM {3:0}%, Disk {4}, Top: {5}",
                        s.Seconds,
                        s.Cpu,
                        s.Gpu is { } g ? $"{g:0}%" : "n/a",
                        s.Ram,
                        s.Disk is { } d ? $"{d:0}%" : "n/a",
                        s.TopProcess ?? "n/a"));
                }
            }
        }

        sb.AppendLine();
        sb.AppendLine("Look at the screenshots together with the flight recorder. If needed, check system_events, gaming_logs, minecraft_mods or other_game_logs around this time.");
        sb.AppendLine("Explain in plain, kid-friendly language what went wrong and the single clearest thing to try next.");
        return sb.ToString();
    }
}

/// <summary>
/// Runs a manual "Show me" watch session: records 1 Hz performance metrics alongside a
/// 60-second in-memory screenshot ring buffer (1 frame every 2 seconds, max 5 minutes total).
/// </summary>
public sealed class WatchSession
{
    public static readonly TimeSpan DefaultMaxDuration = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan CaptureInterval = TimeSpan.FromSeconds(2);
    public const int MaxBufferedFrames = 30; // 60 seconds at 0.5 fps

    readonly IPerfSampler? _sampler;
    readonly IScreenCapture? _capture;
    readonly TimeSpan _maxDuration;
    readonly object _gate = new();
    readonly Queue<ScreenFrame> _frames = new();
    readonly Stopwatch _clock = new();

    double? _markedSeconds;
    int _totalCaptured;

    public WatchSession(IPerfSampler? sampler, IScreenCapture? capture, TimeSpan? maxDuration = null)
    {
        _sampler = sampler;
        _capture = capture;
        _maxDuration = maxDuration ?? DefaultMaxDuration;
    }

    public double ElapsedSeconds => _clock.Elapsed.TotalSeconds;

    /// <summary>
    /// Marks the exact moment the problem happened and immediately grabs a fresh screenshot.
    /// </summary>
    public double MarkHappened()
    {
        double now = Math.Round(_clock.Elapsed.TotalSeconds, 1);
        lock (_gate)
            _markedSeconds = now;
        TryCaptureFrame(now);
        return now;
    }

    /// <summary>
    /// Runs until <paramref name="ct"/> is cancelled or the 5-minute safety cap is reached.
    /// </summary>
    public async Task<WatchSessionResult> RunAsync(Action<double>? onTick, CancellationToken ct)
    {
        var recording = new PerfRecording
        {
            Started = DateTimeOffset.Now,
            IntervalSeconds = 1.0,
        };

        _clock.Restart();
        if (_sampler is not null)
        {
            try { _sampler.Read(); } catch (Exception) { /* prime rate counters */ }
        }

        // Grab an immediate starting frame so even a 2-second session has context
        TryCaptureFrame(0.0);

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        int tick = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                tick++;
                double sec = Math.Round(_clock.Elapsed.TotalSeconds, 1);
                onTick?.Invoke(sec);

                if (_sampler is not null)
                {
                    try
                    {
                        var sample = _sampler.Read() with { Seconds = sec };
                        recording.Samples.Add(sample);
                    }
                    catch (Exception) { /* never let one failed reading stop the watch */ }
                }

                if (tick % (int)Math.Max(1, CaptureInterval.TotalSeconds) == 0)
                    TryCaptureFrame(sec);

                if (_clock.Elapsed >= _maxDuration)
                {
                    recording.StopReason = "limit";
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            recording.StopReason = "user";
        }
        finally
        {
            _clock.Stop();
        }

        // Capture one final frame on stop if we haven't captured in the last second
        double endSec = Math.Round(_clock.Elapsed.TotalSeconds, 1);
        TryCaptureFrame(endSec);

        List<ScreenFrame> snapshot;
        double? marked;
        int total;
        lock (_gate)
        {
            snapshot = [.. _frames];
            marked = _markedSeconds;
            total = _totalCaptured;
            _frames.Clear(); // release unneeded frames from memory immediately
        }

        var selected = WatchFrameSelector.Select(snapshot, recording.Samples, marked);
        var (keyFrames, frameNotes) = WatchFrameSelector.EnforceSizeLimits(selected);
        string? primaryWindow = PickPrimaryWindow(keyFrames, snapshot);

        return new WatchSessionResult(
            recording,
            keyFrames,
            marked,
            endSec,
            primaryWindow,
            total,
            frameNotes);
    }

    void TryCaptureFrame(double seconds)
    {
        if (_capture is null)
            return;
        try
        {
            if (_capture.Capture(seconds) is not { } frame)
                return;
            lock (_gate)
            {
                _totalCaptured++;
                _frames.Enqueue(frame);
                while (_frames.Count > MaxBufferedFrames)
                    _frames.Dequeue();
            }
        }
        catch (Exception) { /* screen capture is best-effort; flight recorder keeps going */ }
    }

    static string? PickPrimaryWindow(IReadOnlyList<ScreenFrame> keyFrames, IReadOnlyList<ScreenFrame> all)
    {
        var names = keyFrames
            .Select(f => f.ActiveWindow)
            .Concat(all.Select(f => f.ActiveWindow))
            .Where(w => !string.IsNullOrWhiteSpace(w) && !w!.Contains("PC Doctor", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (names.Count == 0)
            return null;

        return names
            .GroupBy(n => n!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .First().Key;
    }
}
