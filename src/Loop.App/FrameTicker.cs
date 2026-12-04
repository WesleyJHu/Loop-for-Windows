using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace Loop.App;

/// <summary>
/// Calls back on the UI thread once per desktop composition frame while anything is animating.
/// Stands in for WPF's CompositionTarget.Rendering and animation clock, which would start WPF's
/// Direct3D renderer (see <see cref="LayeredWindow"/> for why Loop must not).
///
/// A background thread waits for each DWM frame (DwmFlush) and posts one tick to the UI thread
/// at a time, so a busy UI thread gets fewer frames rather than a backlog. It sleeps while idle.
/// </summary>
internal sealed class FrameTicker : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly List<Func<TimeSpan, bool>> _callbacks = new(); // UI thread only
    private readonly ManualResetEventSlim _active = new(false);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Thread _thread;
    private volatile bool _disposed;
    private int _tickPending;

    public FrameTicker(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _thread = new Thread(Pump) { IsBackground = true, Name = "Loop frame ticker" };
        _thread.Start();
    }

    /// <summary>Time since the ticker started; ticks pass it to their callbacks.</summary>
    public TimeSpan Now => _clock.Elapsed;

    /// <summary>
    /// Calls <paramref name="onFrame"/> on the UI thread every frame, with <see cref="Now"/>, until it returns false.
    /// Call on the UI thread.
    /// </summary>
    public void Add(Func<TimeSpan, bool> onFrame)
    {
        _callbacks.Add(onFrame);
        _active.Set();
    }

    private void Pump()
    {
        while (!_disposed)
        {
            _active.Wait();
            if (_disposed) return;
            if (DwmFlush() != 0) Thread.Sleep(16); // composition unavailable: pace roughly instead
            if (Interlocked.Exchange(ref _tickPending, 1) == 0)
                _dispatcher.BeginInvoke(Tick, DispatcherPriority.Normal);
        }
    }

    private void Tick()
    {
        Volatile.Write(ref _tickPending, 0);
        var now = Now;
        // Callbacks may add more; those run from the next frame.
        var count = _callbacks.Count;
        for (var i = 0; i < count; i++)
        {
            var keep = false;
            try { keep = _callbacks[i](now); }
            catch (Exception ex) { Loop.Platform.Log.Write($"frame callback failed: {ex}"); }
            if (!keep)
            {
                _callbacks.RemoveAt(i);
                i--;
                count--;
            }
        }
        if (_callbacks.Count == 0) _active.Reset();
    }

    public void Dispose()
    {
        _disposed = true;
        _active.Set();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmFlush();
}
