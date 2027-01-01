using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace PCDoctor.App;

/// <summary>
/// Slim floating pill docked at top-center while PC Doctor watches the user's screen.
/// Stays out of the way of game HUDs and can be dragged aside if needed.
/// </summary>
public partial class WatchBarWindow : Window
{
    public event Action? HappenedClicked;
    public event Action? StopClicked;

    public WatchBarWindow()
    {
        InitializeComponent();
        HappenedButton.Click += (_, _) => HappenedClicked?.Invoke();
        StopButton.Click += (_, _) => StopClicked?.Invoke();
        PillBorder.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        Opened += (_, _) => PositionTopCenter();
    }

    public void UpdateElapsed(double seconds)
    {
        int total = Math.Max(0, (int)Math.Floor(seconds));
        TimerText.Text = $"{total / 60}:{total % 60:00}";
    }

    void PositionTopCenter()
    {
        if (Screens.Primary is not { } screen)
            return;
        double scale = screen.Scaling;
        int winWidthPx = (int)Math.Round((Bounds.Width > 0 ? Bounds.Width : 440) * scale);
        int x = screen.WorkingArea.X + Math.Max(0, (screen.WorkingArea.Width - winWidthPx) / 2);
        int y = screen.WorkingArea.Y + (int)Math.Round(12 * scale);
        Position = new PixelPoint(x, y);
    }
}
