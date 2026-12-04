using System;
using System.Runtime.InteropServices;
using Loop.Core.Animation;
using Loop.Core.Rendering;
using Loop.Core.Settings;
using Loop.Platform;
using Rect = Loop.Core.Geometry.Rect;

namespace Loop.App;

/// <summary>
/// A ring of eight direction segments around a center dot, shown at the cursor while the trigger
/// is held. The segment for the chosen direction lights up (the center for maximize and centering).
/// Drawn by <see cref="ShapeRaster.DirectionRing"/> into a <see cref="LayeredWindow"/>.
/// </summary>
internal sealed class DirectionIndicator : IDirectionIndicator
{
    private static readonly Rgba Track = new(0x20, 0x20, 0x24, 0x99);
    private static readonly Rgba Backdrop = new(0x10, 0x10, 0x12, 0x55);

    private readonly LayeredWindow _window;
    private readonly FrameTicker _ticker;
    private readonly Rgba[] _colors = new Rgba[9]; // the eight directions, then the center: as drawn now
    private readonly Rgba[] _from = new Rgba[9];
    private readonly Rgba[] _to = new Rgba[9];
    private AnimationOptions _animation = AnimationOptions.None;
    private Rgba _accent = new(0x1E, 0x90, 0xFF, 0xFF);
    private IndicatorSegment _lit = IndicatorSegment.None;
    private Rect _bounds;
    private TimeSpan _blendStart, _blendDuration;
    private int _blendGeneration;

    public DirectionIndicator(string colorHex, FrameTicker ticker)
    {
        _ticker = ticker;
        _window = new LayeredWindow("Loop indicator", ticker);
        Array.Fill(_colors, Track);
        SetColor(colorHex);
    }

    public void SetColor(string colorHex)
    {
        if (LoopSettings.TryParseColor(colorHex, out var c)) _accent = new Rgba(c.R, c.G, c.B, 0xFF);
        Light(_lit, animate: false);
    }

    public void SetAnimation(AnimationOptions options) => _animation = options;

    public void Show(IndicatorSegment segment, bool animate, (int X, int Y)? center = null)
    {
        var fade = animate ? _animation.FadeDuration : TimeSpan.Zero;
        if (!_window.IsVisible)
        {
            _bounds = Around(center ?? CursorPosition());
            Light(segment, animate: false);
            _window.EnsureShown(startTransparent: animate);
        }
        else
        {
            if (center is { } c) _bounds = Around(c); // e.g. reopened while still fading out
            Light(segment, animate);
        }
        _window.Fade(1, fade);
    }

    public void Hide(bool animate)
    {
        if (animate) _window.FadeOutAndHide(_animation.FadeDuration);
        else _window.HideNow();
    }

    public void Close()
    {
        ++_blendGeneration;
        _window.Dispose();
    }

    /// <summary>Lights <paramref name="segment"/> (and dims the rest), blending colors over the fade duration when animating.</summary>
    private void Light(IndicatorSegment segment, bool animate)
    {
        _lit = segment;
        for (var i = 0; i < 9; i++)
        {
            _from[i] = _colors[i];
            _to[i] = i == (int)segment ? _accent : Track;
        }

        var generation = ++_blendGeneration;
        _blendDuration = animate ? _animation.FadeDuration : TimeSpan.Zero;
        if (_blendDuration <= TimeSpan.Zero)
        {
            Array.Copy(_to, _colors, 9);
            Draw();
            return;
        }

        _blendStart = _ticker.Now;
        _ticker.Add(now =>
        {
            if (generation != _blendGeneration) return false;
            var t = (now - _blendStart).TotalMilliseconds / _blendDuration.TotalMilliseconds;
            for (var i = 0; i < 9; i++) _colors[i] = Rgba.Lerp(_from[i], _to[i], t);
            Draw();
            return t < 1;
        });
        Draw(); // a moved indicator shows at its new place right away
    }

    private void Draw()
    {
        if (_bounds.IsEmpty) return;
        var colors = _colors;
        _window.Render(_bounds, (pixels, width, _, stride) =>
            ShapeRaster.DirectionRing(pixels, width, stride, Backdrop, colors));
    }

    private static (int X, int Y) CursorPosition()
    {
        GetCursorPos(out var p);
        return (p.X, p.Y);
    }

    /// <summary>The indicator's bounds in physical pixels, centered on a point and sized for its monitor's DPI.</summary>
    private static Rect Around((int X, int Y) center)
    {
        var p = new POINT { X = center.X, Y = center.Y };
        var dpi = GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out var x, out _) == 0 ? x : 96u;
        var px = (int)Math.Round(ShapeRaster.Ring.Size * dpi / 96.0);
        return new Rect(p.X - px / 2, p.Y - px / 2, px, px);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
