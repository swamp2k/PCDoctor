using System.Diagnostics;
using System.Runtime.Versioning;
using PCDoctor.Core;

namespace PCDoctor.Platform.Linux;

/// <summary>
/// Best-effort screen capture on Linux:
/// - Wayland (<c>grim</c>): captures JPEG directly to stdout in memory (never touches disk).
/// - X11 (<c>scrot</c>): writes only inside a private <c>XDG_RUNTIME_DIR</c> subfolder (mode 0700, file 0600)
///   and deletes it immediately in <c>finally</c>. If <c>XDG_RUNTIME_DIR</c> is unavailable, capture is disabled
///   rather than ever writing screenshots to shared <c>/tmp</c>.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class LinuxScreenCapture : IScreenCapture
{
    readonly string? _tool;

    public LinuxScreenCapture() : this(FindTool()) { }

    internal LinuxScreenCapture(string? tool)
    {
        _tool = tool;
    }

    public ScreenFrame? Capture(double seconds)
    {
        if (_tool is null)
            return null;

        return _tool == "grim"
            ? CaptureGrimStdout(seconds)
            : CaptureScrotPrivateRuntime(seconds);
    }

    internal static IReadOnlyList<string> BuildGrimArguments() =>
        ["-t", "jpeg", "-q", "65", "-"];

    internal static IReadOnlyList<string> BuildScrotArguments(string privateFilePath) =>
        ["-q", "65", "-o", privateFilePath];

    /// <summary>
    /// Returns a private per-user runtime directory (<c>$XDG_RUNTIME_DIR/pcdoctor-capture</c>, mode 0700),
    /// or null when <c>XDG_RUNTIME_DIR</c> is not set. Never falls back to shared <c>/tmp</c>.
    /// </summary>
    internal static string? ResolvePrivateRuntimeDir(string? xdgRuntimeDir = null)
    {
        string? runtimeRoot = xdgRuntimeDir ?? Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (string.IsNullOrWhiteSpace(runtimeRoot) || !Path.IsPathRooted(runtimeRoot))
            return null;

        string dir = Path.Combine(runtimeRoot, "pcdoctor-capture");
        try
        {
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
                if (OperatingSystem.IsLinux())
                    File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            return dir;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static void CleanupTempFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception) { }
    }

    static ScreenFrame? CaptureGrimStdout(double seconds)
    {
        try
        {
            var psi = new ProcessStartInfo("grim")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in BuildGrimArguments())
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;

            using var ms = new MemoryStream();
            var copyTask = proc.StandardOutput.BaseStream.CopyToAsync(ms);
            if (!proc.WaitForExit(2000))
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }
            copyTask.Wait(500);

            if (proc.ExitCode != 0 || ms.Length == 0)
                return null;

            return new ScreenFrame(seconds, ms.ToArray(), 0, 0);
        }
        catch (Exception)
        {
            return null;
        }
    }

    static ScreenFrame? CaptureScrotPrivateRuntime(double seconds)
    {
        string? dir = ResolvePrivateRuntimeDir();
        if (dir is null)
            return null;

        string file = Path.Combine(dir, $"frame-{Guid.NewGuid():N}.jpg");
        try
        {
            // Pre-create with mode 0600 so the image is never readable by other users.
            using (new FileStream(file, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
            })) { }

            var psi = new ProcessStartInfo("scrot")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string arg in BuildScrotArguments(file))
                psi.ArgumentList.Add(arg);

            using var proc = Process.Start(psi);
            if (proc is null)
                return null;
            if (!proc.WaitForExit(2000))
            {
                try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
                return null;
            }
            if (proc.ExitCode != 0 || !File.Exists(file))
                return null;

            byte[] bytes = File.ReadAllBytes(file);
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
            CleanupTempFile(file);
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
