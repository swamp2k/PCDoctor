using System.Diagnostics;
using System.Runtime.Versioning;
using PCDoctor.Core;

namespace PCDoctor.Platform.Linux;

/// <summary>
/// Best-effort screen capture on Linux using grim (Wayland) or scrot (X11) when installed.
/// Returns null cleanly if no capture tool is available so the flight recorder still works.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxScreenCapture : IScreenCapture
{
    readonly string? _tool;

    public LinuxScreenCapture()
    {
        _tool = FindTool();
    }

    public ScreenFrame? Capture(double seconds)
    {
        if (_tool is null)
            return null;

        string tmp = Path.Combine(Path.GetTempPath(), $"pcdoctor-frame-{Guid.NewGuid():N}.jpg");
        try
        {
            var psi = new ProcessStartInfo(_tool)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            if (_tool == "grim")
            {
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add("jpeg");
                psi.ArgumentList.Add("-q");
                psi.ArgumentList.Add("65");
                psi.ArgumentList.Add(tmp);
            }
            else
            {
                psi.ArgumentList.Add("-q");
                psi.ArgumentList.Add("65");
                psi.ArgumentList.Add("-o");
                psi.ArgumentList.Add(tmp);
            }

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;
            if (!proc.WaitForExit(2000))
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }
            if (proc.ExitCode != 0 || !File.Exists(tmp))
                return null;

            byte[] bytes = File.ReadAllBytes(tmp);
            if (bytes.Length == 0)
                return null;

            return new ScreenFrame(seconds, bytes, 0, 0);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
        }
    }

    static string? FindTool()
    {
        bool wayland = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        string[] candidates = wayland ? ["grim", "scrot"] : ["scrot", "grim"];
        foreach (string tool in candidates)
        {
            if (IsOnPath(tool))
                return tool;
        }
        return null;
    }

    static bool IsOnPath(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return false;
        foreach (string dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(Path.Combine(dir, name)))
                return true;
        }
        return false;
    }
}
