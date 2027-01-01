using System.Text.Json.Nodes;
using PCDoctor.Agent;
using PCDoctor.Core;

namespace PCDoctor.Tests;

public class ScreenWatchTests
{
    static ScreenFrame Frame(double sec, string? window = "Roblox") =>
        new(sec, [0xFF, 0xD8, 0xFF, 0xD9], 1280, 720, window, "RobloxPlayerBeta");

    static PerfSample Sample(double sec, double cpu = 25, double? gpu = 40, double ram = 50, double? disk = 5, bool pingLost = false) =>
        new(sec, cpu, gpu, ram, 8.0, disk, "RobloxPlayerBeta", cpu, PingLost: pingLost);

    [Fact]
    public void FrameSelector_anchors_on_marked_moment_and_caps_at_four_frames()
    {
        var buffer = Enumerable.Range(0, 20).Select(i => Frame(i * 2.0)).ToList(); // 0s..38s
        var samples = Enumerable.Range(0, 39).Select(i => Sample(i)).ToList();

        var selected = WatchFrameSelector.Select(buffer, samples, markedSeconds: 20.0);

        Assert.Equal(4, selected.Count);
        Assert.Contains(selected, f => f.Seconds == 20.0);
        Assert.Contains(selected, f => f.Seconds == 38.0); // final frame
        Assert.Equal(selected.OrderBy(f => f.Seconds).Select(f => f.Seconds), selected.Select(f => f.Seconds));
    }

    [Fact]
    public void FrameSelector_falls_back_to_worst_perf_spike_when_unmarked()
    {
        var buffer = Enumerable.Range(0, 15).Select(i => Frame(i * 2.0)).ToList(); // 0s..28s
        var samples = Enumerable.Range(0, 29)
            .Select(i => i == 14 ? Sample(i, cpu: 95, gpu: 98, disk: 100, pingLost: true) : Sample(i))
            .ToList();

        var selected = WatchFrameSelector.Select(buffer, samples, markedSeconds: null);

        Assert.Equal(4, selected.Count);
        Assert.Contains(selected, f => f.Seconds == 14.0);
    }

    [Fact]
    public void EnforceSizeLimits_drops_oversized_and_excess_frames_with_notes()
    {
        var small = new ScreenFrame(1.0, new byte[1024], 100, 100);
        var tooBig = new ScreenFrame(2.0, new byte[WatchFrameSelector.MaxSingleImageBytes + 1], 100, 100);
        var fourMb1 = new ScreenFrame(3.0, new byte[4 * 1024 * 1024], 100, 100);
        var fourMb2 = new ScreenFrame(4.0, new byte[4 * 1024 * 1024], 100, 100);
        var fourMb3 = new ScreenFrame(5.0, new byte[4 * 1024 * 1024], 100, 100);
        var fourMb4 = new ScreenFrame(6.0, new byte[4 * 1024 * 1024], 100, 100);

        var (kept, notes) = WatchFrameSelector.EnforceSizeLimits([small, tooBig, fourMb1, fourMb2, fourMb3, fourMb4]);

        Assert.True(kept.Count <= WatchFrameSelector.MaxKeyFrames);
        Assert.True(kept.Sum(f => (long)f.JpegBytes.Length) <= WatchFrameSelector.MaxTotalImageBytes);
        Assert.DoesNotContain(kept, f => f.Seconds == 2.0);
        Assert.NotEmpty(notes);
    }

    [LinuxFact]
    public void LinuxScreenCapture_grim_uses_stdout_and_scrot_refuses_shared_tmp()
    {
        var grimArgs = PCDoctor.Platform.Linux.LinuxScreenCapture.BuildGrimArguments();
        Assert.Equal("-", grimArgs[^1]);

        var scrotArgs = PCDoctor.Platform.Linux.LinuxScreenCapture.BuildScrotArguments("/run/user/1000/pcdoctor-capture/f.jpg");
        Assert.Equal("/run/user/1000/pcdoctor-capture/f.jpg", scrotArgs[^1]);

        Assert.Null(PCDoctor.Platform.Linux.LinuxScreenCapture.ResolvePrivateRuntimeDir(""));

        string tempRoot = Path.Combine(Path.GetTempPath(), $"pcdoctor-test-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            string? resolved = PCDoctor.Platform.Linux.LinuxScreenCapture.ResolvePrivateRuntimeDir(tempRoot);
            Assert.NotNull(resolved);
            Assert.StartsWith(tempRoot, resolved!);
            Assert.True(Directory.Exists(resolved));

            string fakeFrame = Path.Combine(resolved!, "frame.jpg");
            File.WriteAllBytes(fakeFrame, [1, 2, 3]);
            PCDoctor.Platform.Linux.LinuxScreenCapture.CleanupTempFile(fakeFrame);
            Assert.False(File.Exists(fakeFrame));
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void PromptBuilder_includes_marked_second_frames_and_flight_recorder()
    {
        var rec = new PerfRecording
        {
            Started = DateTimeOffset.Now,
            IntervalSeconds = 1.0,
            Samples = [Sample(1.0, cpu: 30, disk: 10), Sample(2.0, cpu: 80, disk: 100)],
        };
        var result = new WatchSessionResult(rec, [Frame(0.0), Frame(2.0)], MarkedSeconds: 2.0, DurationSeconds: 2.5, PrimaryWindow: "Roblox", TotalFramesCaptured: 2);

        string prompt = WatchPromptBuilder.Build(result, PerfSummary.From(rec));

        Assert.Contains("Roblox", prompt);
        Assert.Contains("2.0s", prompt);
        Assert.Contains("Flight recorder summary:", prompt);
        Assert.Contains("Frame 1:", prompt);
        Assert.Contains("Frame 2:", prompt);
    }

    [Fact]
    public async Task WatchSession_works_without_screen_capture_and_records_mark()
    {
        var sampler = new FakePerfSampler();
        var session = new WatchSession(sampler, capture: null, maxDuration: TimeSpan.FromSeconds(5));
        using var cts = new CancellationTokenSource();

        var task = session.RunAsync(sec =>
        {
            if (sec >= 1.0)
            {
                session.MarkHappened();
                cts.Cancel();
            }
        }, cts.Token);

        var result = await task;

        Assert.NotNull(result.MarkedSeconds);
        Assert.Empty(result.KeyFrames);
        Assert.True(result.Recording.Samples.Count >= 1);
    }

    [Fact]
    public void RedactBase64Images_strips_large_payloads_for_history()
    {
        string big = new('A', 4000);
        var node = JsonNode.Parse($$"""
            {
              "messages": [
                {
                  "role": "user",
                  "content": [
                    { "type": "image", "source": { "type": "base64", "media_type": "image/jpeg", "data": "{{big}}" } },
                    { "type": "text", "text": "hello" }
                  ]
                }
              ]
            }
            """);

        AnthropicChatModel.RedactBase64Images(node);
        string serialized = node!.ToJsonString();

        Assert.DoesNotContain(big, serialized);
        Assert.Contains("image base64 omitted", serialized);
        Assert.Contains("hello", serialized);
    }

    [Fact]
    public async Task AgentLoop_forwards_screenshots_to_model()
    {
        var model = new ScriptedModel();
        model.Enqueue(new ModelTurn("Looks like Roblox disconnected.", [], "end_turn"));
        var invoker = new ToolInvoker([], new AgentSettings(), () => PermissionMode.ReadOnly, (_, _) => Task.FromResult(false));
        var loop = new AgentLoop(model, invoker, new AgentSettings());

        var events = new List<AgentEvent>();
        await loop.RunAsync("Watch prompt", [Frame(1.0), Frame(3.0)], events.Add, CancellationToken.None);

        Assert.Equal(2, model.UserImages.Count);
        Assert.Contains(events, e => e.Kind == AgentEventKind.AssistantMessage && e.Title.Contains("Roblox"));
    }

    sealed class FakePerfSampler : IPerfSampler
    {
        public PerfSample Read() => Sample(0);
    }
}
