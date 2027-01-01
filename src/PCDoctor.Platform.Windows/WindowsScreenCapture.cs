using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using PCDoctor.Core;

namespace PCDoctor.Platform.Windows;

/// <summary>
/// Captures the primary display as a scaled JPEG (max 1280px wide) plus the active window title
/// and process name. Kept strictly in memory; nothing is written to disk.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsScreenCapture : IScreenCapture
{
    const int MaxWidth = 1280;
    const long JpegQuality = 65L;
    const int SM_CXSCREEN = 0;
    const int SM_CYSCREEN = 1;

    static readonly ImageCodecInfo? JpegEncoder =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public ScreenFrame? Capture(double seconds)
    {
        if (JpegEncoder is null)
            return null;

        int srcW = GetSystemMetrics(SM_CXSCREEN);
        int srcH = GetSystemMetrics(SM_CYSCREEN);
        if (srcW <= 0 || srcH <= 0)
            return null;

        var (windowTitle, processName) = ReadForegroundWindow();

        using var full = new Bitmap(srcW, srcH, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(full))
            g.CopyFromScreen(0, 0, 0, 0, new Size(srcW, srcH), CopyPixelOperation.SourceCopy);

        int dstW = srcW;
        int dstH = srcH;
        Bitmap toEncode = full;
        Bitmap? resized = null;

        if (srcW > MaxWidth)
        {
            dstW = MaxWidth;
            dstH = Math.Max(1, (int)Math.Round(srcH * (MaxWidth / (double)srcW)));
            resized = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
            using var g = Graphics.FromImage(resized);
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(full, 0, 0, dstW, dstH);
            toEncode = resized;
        }

        try
        {
            using var ms = new MemoryStream();
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
            toEncode.Save(ms, JpegEncoder, ep);
            return new ScreenFrame(seconds, ms.ToArray(), dstW, dstH, windowTitle, processName);
        }
        finally
        {
            resized?.Dispose();
        }
    }

    static (string? Title, string? ProcessName) ReadForegroundWindow()
    {
        try
        {
            nint hwnd = GetForegroundWindow();
            if (hwnd == 0)
                return (null, null);

            var sb = new StringBuilder(256);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            string? title = len > 0 ? sb.ToString().Trim() : null;

            string? procName = null;
            _ = GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid > 0)
            {
                try
                {
                    using var p = Process.GetProcessById((int)pid);
                    procName = p.ProcessName;
                }
                catch (Exception) { /* process may have exited */ }
            }
            return (title, procName);
        }
        catch (Exception) { return (null, null); }
    }

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
}
