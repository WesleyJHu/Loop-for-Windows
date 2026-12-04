<#
.SYNOPSIS
  Checks that Loop never holds anything on a GPU, so it can't block a hybrid-graphics laptop from
  moving its display between GPUs ("Applications blocking display mode change").

.DESCRIPTION
  NVIDIA Advanced Optimus (and similar MUX switching) moves the built-in display between the
  integrated and the discrete GPU while Windows runs. The driver refuses while a process holds
  Direct3D state on the GPU it is leaving, in particular any Direct3D 9 application, and Windows
  lists those processes in "Applications blocking display mode change".

  WPF renders with Direct3D 9: the first WPF window a process renders loads d3d9.dll and the GPU
  vendor's D3D9 driver into it and opens a device on the display's GPU, and they stay until the
  process exits, even with software rendering, hidden or closed windows. So Loop's long-running
  process must never render WPF content.

  This test starts Loop (with a temporary settings file), drives it through everything it draws,
  and after each step checks the Loop process for:
    - a Direct3D device on any GPU (per-process GPU counters),
    - a GPU vendor's user-mode driver DLL,
    - the Direct3D 9 runtime (d3d9.dll), which on its own marks the process as a DX9 application.

  Loop's settings window runs in a short-lived process of its own; it may use the GPU while it is
  open (it blocks a switch only then, like any open app), and the test checks it goes away when closed.

.NOTES
  - Quit any running Loop first (only one instance can run).
  - Sends a few keystrokes (the trigger and an arrow key) to a throwaway window; don't type while it runs.
  - Docker/Windows containers can't run this: they have no desktop, DWM or GPU display adapters.
  - Run:  .\tests\gpu\Test-GpuFootprint.ps1
#>
param(
    [string]$AppExe = (Join-Path $PSScriptRoot '..\..\src\Loop.App\bin\Debug\net8.0-windows\LoopForWindows.exe')
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $AppExe)) { throw "Build first: $AppExe not found (dotnet build)" }
$AppExe = (Resolve-Path $AppExe).Path
if (Get-Process LoopForWindows -ErrorAction SilentlyContinue) { throw "Quit the running Loop first (tray icon > Quit)." }

Import-Module (Join-Path $PSScriptRoot 'GpuFootprint.psm1') -Force

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class LoopGpuInput {
  [StructLayout(LayoutKind.Sequential)] public struct KI { public ushort vk; public ushort scan; public uint flags; public uint time; public UIntPtr extra; }
  [StructLayout(LayoutKind.Explicit, Size=40)] public struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KI ki; }
  [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int cb);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
  public static void Key(int vk, bool up) {
    var i = new INPUT[1]; i[0].type = 1; i[0].ki.vk = (ushort)vk; i[0].ki.flags = up ? 2u : 0u;
    SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
  }
}
'@

$script:failures = 0
$script:app = $null
$settingsFile = Join-Path ([IO.Path]::GetTempPath()) "loop-gpu-settings-$PID.json"
$title = "LoopGpuTarget-$PID"

function Check-Process([string]$step, [int]$processId) {
    $f = Get-GpuFootprint -ProcessId $processId
    $d3d9 = @($f.RuntimeModules | Where-Object { $_ -in 'd3d9.dll', 'd3d9on12.dll' })
    $problems = @()
    foreach ($d in $f.Devices) {
        $problems += 'Direct3D device on {0}{1} ({2:N1} MB)' -f $d.Name, $(if ($d.DrivesDisplay) { ', which drives a display' } else { '' }), ($d.DedicatedBytes / 1MB)
    }
    if ($f.DriverModules.Count) { $problems += 'GPU driver loaded: ' + ($f.DriverModules -join ', ') }
    if ($d3d9.Count) { $problems += 'Direct3D 9 runtime loaded: ' + ($d3d9 -join ', ') }

    if ($problems.Count -eq 0) {
        Write-Host ("PASS  {0,-44} no GPU device, driver or D3D9 runtime" -f $step) -ForegroundColor Green
    } else {
        Write-Host ("FAIL  {0,-44} {1}" -f $step, ($problems -join '; ')) -ForegroundColor Red
        $script:failures++
    }
}

function Check-True([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Host ("PASS  {0,-44} {1}" -f $name, $detail) -ForegroundColor Green }
    else { Write-Host ("FAIL  {0,-44} {1}" -f $name, $detail) -ForegroundColor Red; $script:failures++ }
}

function Wait-Until([scriptblock]$condition, [int]$ms = 5000) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.ElapsedMilliseconds -lt $ms) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 100 }
    return [bool](& $condition)
}

# Loop's settings-window processes (started with --settings-window by the running Loop).
# Callers wrap calls in @(): PowerShell 5.1 has no .Count on a single CimInstance.
function Get-SettingsProcesses {
    @(Get-CimInstance Win32_Process -Filter "Name = 'LoopForWindows.exe'" |
        Where-Object { $_.CommandLine -like '*--settings-window*' })
}

Write-Host 'GPUs:'
Get-GpuAdapters | ForEach-Object { Write-Host ('  {0} [{1}]{2}' -f $_.Name, $_.Luid, $(if ($_.Outputs) { " - drives $($_.Outputs) display(s)" } else { '' })) }

$formScript = "Add-Type -AssemblyName System.Windows.Forms; `$f = New-Object Windows.Forms.Form; `$f.Text = '$title'; " +
              "`$f.StartPosition = 'Manual'; `$f.Left = 300; `$f.Top = 200; `$f.Width = 800; `$f.Height = 600; [Windows.Forms.Application]::Run(`$f)"
$encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($formScript))
$target = Start-Process powershell -ArgumentList @('-NoProfile', '-WindowStyle', 'Hidden', '-EncodedCommand', $encoded) -PassThru

try {
    $h = [IntPtr]::Zero
    if (-not (Wait-Until { $script:h = [LoopGpuInput]::FindWindow([NullString]::Value, $title); $script:h -ne [IntPtr]::Zero } 10000)) {
        throw 'Target window never appeared.'
    }
    $h = $script:h

    # Everything Loop can draw: preview, indicator, animations.
    (@{ ShowPreview = $true; ShowIndicator = $true; AnimatePreview = $true; AnimateWindows = $true } | ConvertTo-Json) |
        Set-Content -Path $settingsFile -Encoding UTF8
    $env:LOOP_SETTINGS = $settingsFile
    $script:app = Start-Process $AppExe -PassThru
    Remove-Item Env:LOOP_SETTINGS
    if (-not (Wait-Until { [LoopGpuInput]::FindWindow([NullString]::Value, 'Loop preview') -ne [IntPtr]::Zero } 10000)) {
        throw 'Loop started but its preview overlay never appeared.'
    }
    $loopId = $script:app.Id
    Start-Sleep -Seconds 2   # GPU counters lag the device by up to a second
    Check-Process 'idle after start' $loopId

    # ---- Preview and indicator on screen ---------------------------------------------------------
    for ($attempt = 0; $attempt -lt 5 -and [LoopGpuInput]::GetForegroundWindow() -ne $h; $attempt++) {
        [LoopGpuInput]::Key(0xE8, $false); [LoopGpuInput]::Key(0xE8, $true)   # lifts the foreground lock
        [LoopGpuInput]::SetForegroundWindow($h) | Out-Null
        Start-Sleep -Milliseconds 200
    }
    foreach ($m in 0xA2, 0x5B, 0xA4) { [LoopGpuInput]::Key($m, $false) }       # hold LCtrl+LWin+LAlt (default trigger)
    try {
        [LoopGpuInput]::Key(0x27, $false); Start-Sleep -Milliseconds 150; [LoopGpuInput]::Key(0x27, $true)  # Right
        $preview = [LoopGpuInput]::FindWindow([NullString]::Value, 'Loop preview')
        Check-True 'preview shows while trigger held' (Wait-Until { [LoopGpuInput]::IsWindowVisible($preview) } 2000)
        Start-Sleep -Milliseconds 1500
        Check-Process 'preview + indicator visible' $loopId
        [LoopGpuInput]::Key(0x1B, $false); [LoopGpuInput]::Key(0x1B, $true)    # Esc: cancel, don't move the window
    } finally {
        foreach ($m in 0xA4, 0x5B, 0xA2) { [LoopGpuInput]::Key($m, $true) }
    }
    Start-Sleep -Seconds 2
    Check-Process 'after preview hides' $loopId

    # ---- Settings window -------------------------------------------------------------------------
    Start-Process $AppExe -ArgumentList '--settings' | Out-Null   # asks the running Loop to show its settings
    $opened = Wait-Until { @(Get-SettingsProcesses).Count -gt 0 -or
                           [LoopGpuInput]::FindWindow([NullString]::Value, 'Loop settings') -ne [IntPtr]::Zero } 10000
    Check-True 'settings window opens' $opened
    Start-Sleep -Seconds 2
    Check-Process 'settings window open' $loopId

    $children = @(Get-SettingsProcesses)
    Check-True 'settings run in their own process' ($children.Count -gt 0) $(if ($children.Count) { "pid $($children[0].ProcessId)" } else { 'shown by the Loop process itself' })
    foreach ($c in $children) {
        $p = Get-Process -Id $c.ProcessId -ErrorAction SilentlyContinue
        if ($p) { $p.CloseMainWindow() | Out-Null }
    }
    if (-not $children.Count) {
        # Old behavior: the window belongs to Loop itself. Close it so the next check is meaningful.
        $w = [LoopGpuInput]::FindWindow([NullString]::Value, 'Loop settings')
        if ($w -ne [IntPtr]::Zero) { Add-Type -Namespace LoopGpu2 -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern IntPtr PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);'; [LoopGpu2.U]::PostMessage($w, 0x10, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }
    }
    Check-True 'settings process exits when closed' (Wait-Until { @(Get-SettingsProcesses).Count -eq 0 } 5000)
    Start-Sleep -Seconds 2
    Check-Process 'after settings window closes' $loopId
    Check-True 'Loop still running' (-not $script:app.HasExited)
}
finally {
    foreach ($c in Get-SettingsProcesses) { Stop-Process -Id $c.ProcessId -Force -ErrorAction SilentlyContinue }
    if ($script:app -and -not $script:app.HasExited) { Stop-Process -Id $script:app.Id -ErrorAction SilentlyContinue }
    if ($target -and -not $target.HasExited) { Stop-Process -Id $target.Id -ErrorAction SilentlyContinue }
    Remove-Item $settingsFile -ErrorAction SilentlyContinue
}

Write-Host ''
if ($script:failures -eq 0) { Write-Host 'All GPU footprint checks passed.' -ForegroundColor Green; exit 0 }
Write-Host "$($script:failures) check(s) failed." -ForegroundColor Red
exit 1
