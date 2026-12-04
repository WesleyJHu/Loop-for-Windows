using System;
using System.Runtime.InteropServices;
using Loop.Core.Animation;
using Loop.Core.Rendering;
using Loop.Core.Settings;
using Loop.Platform;
using Rect = Loop.Core.Geometry.Rect;

namespace Loop.App;

/// <summary>
/// The translucent "the window will go here" rectangle. Fades in and out, and glides between
/// targets while you cycle sizes or build a chord.
///
/// The overlay window is exactly the rectangle: each frame moves, resizes and repaints it in one
/// UpdateLayeredWindow call (see <see cref="LayeredWindow"/>), so it never shows a half-updated frame.
/// </summary>
internal sealed class PreviewOverlay : IPreviewOverlay
{
    private const int Inset = 4;              // physical px, so the preview sits just inside the target
    private const double CornerRadius = 10;   // DIPs
    private const double BorderWidth = 2;     // DIPs

    private readonly LayeredWindow _window;
    private readonly FrameTicker _ticker;
    private AnimationOptions _animation = AnimationOptions.None;
    private Rgba _fill, _stroke;
    private Rect? _display;    // the display the preview is on
    private double _scale = 1; // physical px per DIP on that display
    private Rect? _current;    // where the rectangle is drawn now (physical)
    private Rect _from, _to;
    private TimeSpan _glideStart;
    private int _glideGeneration;
    private bool _gliding;

    public PreviewOverlay(string colorHex, FrameTicker ticker)
    {
        _ticker = ticker;
        _window = new LayeredWindow("Loop preview", ticker);
        SetColor(colorHex);
    }

    public void SetColor(string colorHex)
    {
        if (!LoopSettings.TryParseColor(colorHex, out var c)) return;
        _fill = new Rgba(c.R, c.G, c.B, 0x40);
        _stroke = new Rgba(c.R, c.G, c.B, 0xD0);
        if (_current is { } r && _window.IsVisible) Draw(r);
    }

    public void SetAnimation(AnimationOptions options) => _animation = options;

    public void Show(Rect bounds, Rect displayBounds, bool animate)
    {
        if (bounds.Width <= Inset * 2 || bounds.Height <= Inset * 2) return;
        var r = new Rect(bounds.Left + Inset, bounds.Top + Inset, bounds.Width - Inset * 2, bounds.Height - Inset * 2);
        var fade = animate ? _animation.FadeDuration : TimeSpan.Zero;
        var appearing = !_window.IsVisible || _current is null;

        if (_display != displayBounds)
        {
            // Another display (or the first time): jump there rather than glide.
            _display = displayBounds;
            _scale = ScaleOf(displayBounds);
            Jump(r);
            _window.EnsureShown(startTransparent: animate && appearing);
            _window.Fade(1, fade);
            return;
        }

        if (appearing)
        {
            Jump(r);
            _window.EnsureShown(startTransparent: animate);
            _window.Fade(1, fade);
            return;
        }

        _window.Fade(1, fade); // in case it was fading out
        if (!animate || _animation.Duration <= TimeSpan.Zero)
        {
            Jump(r);
            return;
        }

        // Already showing: glide from wherever it is now (even mid-glide) to the new target.
        _from = _current!.Value;
        _to = r;
        _glideStart = _ticker.Now;
        if (!_gliding)
        {
            _gliding = true;
            var generation = ++_glideGeneration;
            _ticker.Add(now => generation == _glideGeneration && OnFrame(now));
        }
    }

    public void Hide(bool animate)
    {
        StopGlide();
        if (animate) _window.FadeOutAndHide(_animation.FadeDuration, () => _current = null);
        else
        {
            _window.HideNow();
            _current = null;
        }
    }

    public void Close()
    {
        StopGlide();
        _window.Dispose();
    }

    private void Jump(Rect r)
    {
        StopGlide();
        Draw(r);
    }

    /// <summary>Moves the window onto <paramref name="r"/> (physical screen pixels) and paints the rectangle.</summary>
    private void Draw(Rect r)
    {
        _current = r;
        var radius = CornerRadius * _scale;
        var border = Math.Max(1, Math.Round(BorderWidth * _scale));
        var (fill, stroke) = (_fill, _stroke);
        _window.Render(r, (pixels, width, height, stride) =>
            ShapeRaster.RoundedRectangle(pixels, width, height, stride, radius, border, fill, stroke));

        // Where the rectangle is, in physical pixels, for the smoke test.
        _window.SetProperty("Loop.Preview.Left", r.Left);
        _window.SetProperty("Loop.Preview.Top", r.Top);
        _window.SetProperty("Loop.Preview.Width", r.Width);
        _window.SetProperty("Loop.Preview.Height", r.Height);
    }

    /// <returns>Whether to keep gliding.</returns>
    private bool OnFrame(TimeSpan now)
    {
        var progress = RectTween.Progress(now - _glideStart, _animation.Duration, _animation.Easing);
        Draw(RectTween.At(_from, _to, progress));
        if (progress < 1) return true;
        _gliding = false;
        return false;
    }

    private void StopGlide()
    {
        if (!_gliding) return;
        _gliding = false;
        ++_glideGeneration;
    }

    /// <summary>Physical pixels per DIP on the display with these bounds.</summary>
    private static double ScaleOf(Rect display)
    {
        var r = new RECT { Left = display.Left, Top = display.Top, Right = display.Right, Bottom = display.Bottom };
        var monitor = MonitorFromRect(ref r, MONITOR_DEFAULTTONEAREST);
        return GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
