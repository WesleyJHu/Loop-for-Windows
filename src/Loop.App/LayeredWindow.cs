using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Rect = Loop.Core.Geometry.Rect;

namespace Loop.App;

/// <summary>Draws a frame into a window's pixels: premultiplied BGRA, rows <c>stride</c> pixels apart.</summary>
internal delegate void PixelPainter(Span<uint> pixels, int width, int height, int stride);

/// <summary>
/// A borderless, topmost, click-through window that never takes focus, drawn on the CPU into a
/// bitmap and handed to the desktop compositor with UpdateLayeredWindow. Positioned in physical
/// pixels. Shared by the preview overlay and the direction indicator.
///
/// Why not a WPF window: WPF renders with Direct3D 9. The first WPF window a process shows loads
/// d3d9.dll and the GPU vendor's driver into it and opens a device on the display's GPU, and they
/// stay until the process exits: hiding or closing the window, or software rendering, doesn't
/// release them. On hybrid-graphics laptops (NVIDIA Advanced Optimus and the like) that blocks the
/// driver from moving the display between GPUs: Windows lists the process under "Applications
/// blocking display mode change". Loop runs all the time, so it must hold nothing on any GPU.
/// tests/gpu/Test-GpuFootprint.ps1 checks this.
/// </summary>
internal sealed class LayeredWindow : IDisposable
{
    private const string ClassName = "Loop.LayeredWindow";
    private static bool s_registered;

    private readonly FrameTicker _ticker;
    private IntPtr _hwnd;
    private IntPtr _memDc, _bitmap, _oldBitmap, _bits;
    private int _capacityWidth, _capacityHeight; // the bitmap's size; frames use its top-left corner
    private Rect _bounds;
    private bool _hasContent;
    private int _fadeGeneration;

    public LayeredWindow(string title, FrameTicker ticker)
    {
        _ticker = ticker;
        RegisterClass();
        _hwnd = CreateWindowEx(
            WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
            ClassName, title, WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not create the {title} window.");
        _memDc = CreateCompatibleDC(IntPtr.Zero);
    }

    public bool IsVisible => _hwnd != IntPtr.Zero && IsWindowVisible(_hwnd);

    /// <summary>Whole-window opacity, 0–1.</summary>
    public double Opacity { get; private set; } = 1;

    /// <summary>Where the window is, in physical pixels (as of the last <see cref="Render"/>).</summary>
    public Rect Bounds => _bounds;

    /// <summary>
    /// Publishes a number as a window property (readable from other processes with GetProp), so
    /// tests can see what the window draws. Costs no messages, so it's fine to call every frame.
    /// </summary>
    public void SetProperty(string name, int value)
    {
        if (_hwnd != IntPtr.Zero) SetProp(_hwnd, name, new IntPtr(value));
    }

    /// <summary>Moves the window to <paramref name="bounds"/> (physical pixels) and shows what <paramref name="paint"/> draws there, in one step.</summary>
    public void Render(Rect bounds, PixelPainter paint)
    {
        if (_hwnd == IntPtr.Zero || bounds.IsEmpty) return;
        EnsureCapacity(bounds.Width, bounds.Height);
        unsafe
        {
            var pixels = new Span<uint>((void*)_bits, _capacityWidth * _capacityHeight);
            for (var y = 0; y < bounds.Height; y++) pixels.Slice(y * _capacityWidth, bounds.Width).Clear();
            paint(pixels, bounds.Width, bounds.Height, _capacityWidth);
        }
        GdiFlush(); // the bitmap must be complete before the compositor reads it

        var dst = new POINT { X = bounds.Left, Y = bounds.Top };
        var size = new SIZE { CX = bounds.Width, CY = bounds.Height };
        var src = new POINT();
        var blend = Blend(Opacity);
        UpdateLayeredWindow(_hwnd, IntPtr.Zero, ref dst, ref size, _memDc, ref src, 0, ref blend, ULW_ALPHA);
        _bounds = bounds;
        _hasContent = true;
    }

    /// <summary>Shows the window (fully transparent if it will fade in) without activating it. Call <see cref="Render"/> first.</summary>
    public void EnsureShown(bool startTransparent)
    {
        if (IsVisible || !_hasContent) return;
        CancelFade();
        SetOpacity(startTransparent ? 0 : 1);
        ShowWindow(_hwnd, SW_SHOWNOACTIVATE);
        // Above windows that became topmost since (the taskbar, other tools).
        SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>Fades opacity to <paramref name="to"/>; <paramref name="done"/> runs when it gets there (unless superseded).</summary>
    public void Fade(double to, TimeSpan duration, Action? done = null)
    {
        var generation = ++_fadeGeneration;
        if (duration <= TimeSpan.Zero || Math.Abs(Opacity - to) < 0.001)
        {
            SetOpacity(to);
            done?.Invoke();
            return;
        }

        // Starts at the current (possibly mid-fade) opacity, so reversing a fade is smooth.
        var from = Opacity;
        var start = _ticker.Now;
        _ticker.Add(now =>
        {
            if (generation != _fadeGeneration || _hwnd == IntPtr.Zero) return false;
            var t = Math.Clamp((now - start).TotalMilliseconds / duration.TotalMilliseconds, 0, 1);
            SetOpacity(from + (to - from) * t);
            if (t < 1) return true;
            done?.Invoke();
            return false;
        });
    }

    /// <summary>Hides immediately, cancelling any fade.</summary>
    public void HideNow()
    {
        CancelFade();
        if (IsVisible) ShowWindow(_hwnd, SW_HIDE);
    }

    /// <summary>Fades out (or hides at once when <paramref name="fade"/> is zero), then calls <paramref name="hidden"/>.</summary>
    public void FadeOutAndHide(TimeSpan fade, Action? hidden = null)
    {
        if (!IsVisible) { CancelFade(); hidden?.Invoke(); return; }
        Fade(0, fade, () =>
        {
            if (IsVisible) ShowWindow(_hwnd, SW_HIDE);
            hidden?.Invoke();
        });
    }

    private void CancelFade() => ++_fadeGeneration;

    private void SetOpacity(double opacity)
    {
        Opacity = Math.Clamp(opacity, 0, 1);
        if (!_hasContent) return;
        // Same content and place, new opacity: no need to hand over the bitmap again.
        var blend = Blend(Opacity);
        UpdateLayeredWindowBlend(_hwnd, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, ref blend, ULW_ALPHA);
    }

    private static BLENDFUNCTION Blend(double opacity) => new()
    {
        BlendOp = AC_SRC_OVER,
        SourceConstantAlpha = (byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255),
        AlphaFormat = AC_SRC_ALPHA,
    };

    /// <summary>Makes the bitmap at least this big. It only grows (by a margin), so a gliding preview doesn't reallocate every frame.</summary>
    private void EnsureCapacity(int width, int height)
    {
        if (width <= _capacityWidth && height <= _capacityHeight) return;
        var w = Math.Max(width, _capacityWidth);
        var h = Math.Max(height, _capacityHeight);
        if (w > _capacityWidth) w = Math.Max(w, Math.Min(w + w / 4, w + 512));
        if (h > _capacityHeight) h = Math.Max(h, Math.Min(h + h / 4, h + 512));

        var info = new BITMAPINFOHEADER
        {
            Size = Marshal.SizeOf<BITMAPINFOHEADER>(),
            Width = w,
            Height = -h, // top-down rows
            Planes = 1,
            BitCount = 32,
        };
        var bitmap = CreateDIBSection(IntPtr.Zero, ref info, DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the overlay bitmap.");
        var previous = SelectObject(_memDc, bitmap);
        if (_bitmap != IntPtr.Zero) DeleteObject(_bitmap);
        else _oldBitmap = previous;
        _bitmap = bitmap;
        _bits = bits;
        _capacityWidth = w;
        _capacityHeight = h;
    }

    public void Dispose()
    {
        CancelFade();
        if (_hwnd != IntPtr.Zero)
        {
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBitmap != IntPtr.Zero) SelectObject(_memDc, _oldBitmap);
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }
        if (_bitmap != IntPtr.Zero)
        {
            DeleteObject(_bitmap);
            _bitmap = IntPtr.Zero;
        }
    }

    private static void RegisterClass()
    {
        if (s_registered) return;
        // The windows handle no messages of their own: Windows' default handling is all they need.
        var wc = new WNDCLASSEX
        {
            Size = Marshal.SizeOf<WNDCLASSEX>(),
            WndProc = GetProcAddress(GetModuleHandle("user32.dll"), "DefWindowProcW"),
            Instance = GetModuleHandle(null),
            ClassName = ClassName,
        };
        if (RegisterClassEx(ref wc) == 0)
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ERROR_CLASS_ALREADY_EXISTS) throw new Win32Exception(error, "Could not register the overlay window class.");
        }
        s_registered = true;
    }

    // ---- interop ---------------------------------------------------------------------------------

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000;
    private const int SW_HIDE = 0, SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    private const uint ULW_ALPHA = 0x2, DIB_RGB_COLORS = 0;
    private const byte AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
    private const int ERROR_CLASS_ALREADY_EXISTS = 1410;
    private static readonly IntPtr HWND_TOPMOST = new(-1);

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int CX, CY; }
    [StructLayout(LayoutKind.Sequential)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public int Size;
        public uint Style;
        public IntPtr WndProc;
        public int ClsExtra, WndExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public IntPtr IconSmall;
    }

    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int width, int height,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, BestFitMapping = false)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetProp(IntPtr hwnd, string name, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc,
        ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint flags);

    /// <summary>UpdateLayeredWindow changing only the opacity (null position, size and source).</summary>
    [DllImport("user32.dll", EntryPoint = "UpdateLayeredWindow")]
    private static extern bool UpdateLayeredWindowBlend(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, IntPtr psize, IntPtr hdcSrc,
        IntPtr pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);

    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
}
