using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Loop.Core.Settings;
using Loop.Platform;

namespace Loop.App;

public partial class App : Application
{
    private const string MutexName = @"Local\LoopForWindows.SingleInstance";
    private const string OpenSettingsEventName = @"Local\LoopForWindows.OpenSettings";

    /// <summary>Marks a start that replaces the running Loop (to gain or drop administrator rights).</summary>
    private const string RestartedArg = "--restarted";

    /// <summary>
    /// Starts Loop as just its settings window (for the running Loop, which starts it), followed by
    /// the settings file's path. See <see cref="OpenSettings"/> for why the window has its own process.
    /// </summary>
    private const string SettingsWindowArg = "--settings-window";

    /// <summary>What the settings process writes to its standard output after saving.</summary>
    private const string SettingsSavedMessage = "saved";

    private EventWaitHandle? _openSettingsSignal;
    private RegisteredWaitHandle? _openSettingsWait;

    /// <summary>
    /// How long a new instance waits for a running one to exit. Covers Loop restarting itself (to gain
    /// or drop administrator rights): the new process starts just before the old one quits.
    /// </summary>
    private static readonly TimeSpan HandOverWait = TimeSpan.FromSeconds(3);

    private Mutex? _singleInstance;
    private LoopService? _loop;
    private FrameTicker? _ticker;
    private PreviewOverlay? _overlay;
    private DirectionIndicator? _indicator;
    private TrayIcon? _tray;
    private Process? _settingsProcess;
    private string _settingsPath = SettingsStore.DefaultPath;

    private static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var settingsWindowAt = Array.FindIndex(e.Args, a => string.Equals(a, SettingsWindowArg, StringComparison.OrdinalIgnoreCase));
        if (settingsWindowAt >= 0)
        {
            RunSettingsWindow(settingsWindowAt + 1 < e.Args.Length ? e.Args[settingsWindowAt + 1] : SettingsStore.DefaultPath);
            return;
        }

        _singleInstance = AcquireSingleInstance(TimeSpan.Zero);
        if (_singleInstance is null)
        {
            // Started again (Start menu, the settings shortcut) while Loop runs: show its settings.
            // A restart (--restarted) instead waits for the old instance to quit and takes over.
            var restarted = e.Args.Contains(RestartedArg, StringComparer.OrdinalIgnoreCase);
            if (!restarted && SignalRunningInstance())
            {
                Shutdown();
                return;
            }

            _singleInstance = AcquireSingleInstance(HandOverWait);
            if (_singleInstance is null)
            {
                MessageBox.Show("Loop is already running. Right-click its tray icon for settings.", "Loop",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
        }
        ListenForOpenSettings();

        // LOOP_SETTINGS points at another settings file (used by the smoke test).
        _settingsPath = Environment.GetEnvironmentVariable("LOOP_SETTINGS") is { Length: > 0 } p ? p : SettingsStore.DefaultPath;
        var (settings, problem) = SettingsStore.Load(_settingsPath);

        // Set to run as administrator but started normally (Start menu, double-click): ask Windows
        // for administrator rights and hand over to the elevated instance.
        var elevationDeclined = false;
        if (settings.RunAsAdministrator && !Elevation.IsElevated)
        {
            if (Elevation.StartElevated(ExePath, RestartedArg))
            {
                Shutdown();
                return;
            }
            elevationDeclined = true;
        }

        try
        {
            _ticker = new FrameTicker(Dispatcher);
            _overlay = new PreviewOverlay(settings.PreviewColor, _ticker);
            _indicator = new DirectionIndicator(settings.PreviewColor, _ticker);
            ApplyVisualSettings(settings);
            _loop = new LoopService(settings, _overlay, _indicator);
            _loop.Start();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Loop could not start:\n{ex.Message}", "Loop", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _tray = new TrayIcon(settings.Trigger, Elevation.IsElevated,
            onEnabledChanged: enabled => _loop.Enabled = enabled,
            onSettings: OpenSettings,
            onQuit: () => Shutdown());

        if (problem is not null) _tray.ShowWarning(problem);
        else if (elevationDeclined)
            _tray.ShowWarning("Loop is running without administrator rights, so it can't move windows of apps that run as administrator.");
        else ReconcileStartup(settings);

        if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase)) OpenSettings();
    }

    /// <summary>Makes the sign-in registration match the settings (if the user ever chose in Loop).</summary>
    private void ReconcileStartup(LoopSettings settings)
    {
        if (settings.LaunchAtStartup is not { } launch) return;
        if (StartupRegistration.Apply(launch, settings.RunAsAdministrator, ExePath) is { } startupProblem)
            _tray?.ShowWarning(startupProblem);
    }

    /// <summary>
    /// Shows the settings window, in a process of its own that exits when the window closes.
    /// It's a WPF window, and the first WPF window a process shows loads Direct3D 9 and the GPU's
    /// driver into it for good (see <see cref="LayeredWindow"/>), which would stop hybrid-graphics
    /// laptops from switching GPUs for as long as Loop runs. In its own process it only does that
    /// while it's open, like any other app.
    /// </summary>
    private void OpenSettings()
    {
        if (_loop is null) return;
        if (_settingsProcess is { HasExited: false } running)
        {
            BringToFront(running);
            return;
        }

        var start = new ProcessStartInfo(ExePath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            ArgumentList = { SettingsWindowArg, _settingsPath },
        };
        Process process;
        try
        {
            process = Process.Start(start) ?? throw new InvalidOperationException("The process didn't start.");
        }
        catch (Exception ex)
        {
            _tray?.ShowWarning($"Couldn't open the settings: {ex.Message}");
            return;
        }
        AllowSetForegroundWindow(process.Id); // let it come to the front, as we were asked to show it
        process.OutputDataReceived += (_, line) =>
        {
            if (line.Data == SettingsSavedMessage) Dispatcher.BeginInvoke(OnSettingsSaved);
        };
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(_settingsProcess, process)) _settingsProcess = null;
            process.Dispose();
        });
        process.BeginOutputReadLine();
        _settingsProcess = process;
    }

    private static void BringToFront(Process process)
    {
        process.Refresh();
        var hwnd = process.MainWindowHandle;
        if (hwnd == IntPtr.Zero) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    /// <summary>
    /// Runs this process as just the settings window: saves to <paramref name="settingsPath"/>,
    /// tells the Loop that started it (on standard output), and exits when the window closes.
    /// </summary>
    private void RunSettingsWindow(string settingsPath)
    {
        var (settings, _) = SettingsStore.Load(settingsPath);
        var window = new SettingsWindow(settings, settings.LaunchAtStartup ?? StartupRegistration.IsEnabled(), Elevation.IsElevated);
        window.Saved += (saved, launchAtStartup) =>
        {
            saved.LaunchAtStartup = launchAtStartup;
            SettingsStore.Save(settingsPath, saved); // throws on failure; the window shows the message and stays open
            Console.Out.WriteLine(SettingsSavedMessage);
            Console.Out.Flush();
        };
        window.Closed += (_, _) => Shutdown();
        window.Show();
        window.Activate();
    }

    /// <summary>The settings process saved new settings: load and apply them.</summary>
    private void OnSettingsSaved()
    {
        if (_loop is null) return;
        var (settings, problem) = SettingsStore.Load(_settingsPath);
        if (problem is not null)
        {
            _tray?.ShowWarning(problem);
            return;
        }

        if (settings.RunAsAdministrator && !Elevation.IsElevated)
        {
            // The elevated instance sets up sign-in registration when it starts.
            if (Elevation.StartElevated(ExePath, RestartedArg))
            {
                Dispatcher.BeginInvoke(() => Shutdown());
                return;
            }
            _tray!.ShowWarning("Windows didn't give Loop administrator rights, so it keeps running without them. " +
                               "It will ask again the next time Loop starts.");
        }
        else if (!settings.RunAsAdministrator && Elevation.IsElevated)
        {
            ReconcileStartup(settings); // remove the elevated startup task while we still have the rights to
            Elevation.StartUnelevated(ExePath);
            Dispatcher.BeginInvoke(() => Shutdown());
            return;
        }
        else
        {
            ReconcileStartup(settings);
        }

        _loop!.ApplySettings(settings);
        ApplyVisualSettings(settings);
        _tray!.SetTrigger(settings.Trigger);
    }

    private void ApplyVisualSettings(LoopSettings settings)
    {
        var animation = settings.ToAnimationOptions();
        _overlay!.SetColor(settings.PreviewColor);
        _overlay.SetAnimation(animation);
        _indicator!.SetColor(settings.PreviewColor);
        _indicator.SetAnimation(animation);
    }

    /// <summary>Lets a second launch of Loop ask this one to show its settings.</summary>
    private void ListenForOpenSettings()
    {
        try
        {
            _openSettingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEventName);
            _openSettingsWait = ThreadPool.RegisterWaitForSingleObject(_openSettingsSignal,
                (_, _) => Dispatcher.BeginInvoke(OpenSettings), null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // Another (elevated) Loop's signal we can't use; second launches just get the usual message.
        }
    }

    /// <summary>Asks the running Loop to open its settings. False if it can't be reached.</summary>
    private static bool SignalRunningInstance()
    {
        try
        {
            using var signal = EventWaitHandle.OpenExisting(OpenSettingsEventName);
            AllowSetForegroundWindow(ASFW_ANY); // so the running Loop can bring its settings to the front
            return signal.Set();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return false; // not running yet/anymore, or running as administrator (out of reach)
        }
    }

    /// <summary>
    /// Takes the single-instance lock, waiting up to <paramref name="wait"/> for another Loop to exit.
    /// Returns null if another Loop keeps running.
    /// </summary>
    private static Mutex? AcquireSingleInstance(TimeSpan wait)
    {
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            try
            {
                var mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
                if (created) return mutex;
                try
                {
                    var remaining = deadline - DateTime.UtcNow;
                    if (mutex.WaitOne(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero)) return mutex;
                }
                catch (AbandonedMutexException)
                {
                    return mutex; // the other Loop exited without releasing: ours now
                }
                mutex.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                // Held by a Loop running as administrator, which this one can't open. It may be
                // restarting us without administrator rights: wait for it to go away.
                if (DateTime.UtcNow >= deadline) return null;
                Thread.Sleep(200);
            }
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _openSettingsWait?.Unregister(null);
        if (_settingsProcess is { HasExited: false } settingsProcess) settingsProcess.CloseMainWindow();
        _openSettingsSignal?.Dispose();
        _tray?.Dispose();
        _loop?.Dispose();
        _overlay?.Close();
        _indicator?.Close();
        _ticker?.Dispose();
        if (_singleInstance is not null)
        {
            try { _singleInstance.ReleaseMutex(); } catch (ApplicationException) { /* not owned */ }
            _singleInstance.Dispose();
        }
        base.OnExit(e);
    }

    private const int ASFW_ANY = -1, SW_RESTORE = 9;

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
}
