<#
.SYNOPSIS
  Measures what a process holds on the machine's GPUs.

.DESCRIPTION
  On hybrid-graphics laptops (NVIDIA Advanced Optimus, AMD/Intel MUX switching) the driver can
  only move the built-in display between GPUs when no process holds Direct3D state on the GPU it
  is leaving; otherwise Windows shows "Applications blocking display mode change" and lists them.

  Two independent signals tell whether a process holds such state:
    - Per-process GPU performance counters (\GPU Process Memory, \GPU Engine). The kernel graphics
      driver creates an instance for a process on an adapter as soon as the process has a device
      there, and removes it when the last device goes away.
    - Loaded user-mode graphics drivers (nvldumdx.dll, amdxx64.dll, igd*umd*.dll, ...). The D3D
      runtime loads the vendor's driver DLL into a process only to create a device; d3d9.dll alone
      means the D3D9 runtime is loaded (WPF's renderer is built on it).
#>

Set-StrictMode -Version Latest

if (-not ('LoopGpu.Dxgi' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace LoopGpu {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
  public struct DXGI_ADAPTER_DESC1 {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
    public uint VendorId, DeviceId, SubSysId, Revision;
    public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
    public uint LuidLow; public int LuidHigh; public uint Flags;
  }
  // Vtable slots before the ones we call are declared (never called) to keep the layout right.
  [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDXGIAdapter1 {
    void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
    [PreserveSig] int EnumOutputs(uint index, out IntPtr output);
    void GetDesc(); void CheckInterfaceSupport();
    [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
  }
  [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IDXGIFactory1 {
    void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
    void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
    [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
  }
  public sealed class Adapter {
    public string Luid; public string Name; public uint VendorId; public int Outputs; public bool Software;
  }
  public static class Dxgi {
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 factory);
    public static List<Adapter> Adapters() {
      var list = new List<Adapter>();
      var iid = typeof(IDXGIFactory1).GUID;
      IDXGIFactory1 f;
      if (CreateDXGIFactory1(ref iid, out f) != 0) return list;
      for (uint i = 0; ; i++) {
        IDXGIAdapter1 a;
        if (f.EnumAdapters1(i, out a) != 0) break;
        DXGI_ADAPTER_DESC1 d; a.GetDesc1(out d);
        int outputs = 0; IntPtr o;
        while (a.EnumOutputs((uint)outputs, out o) == 0) { Marshal.Release(o); outputs++; }
        list.Add(new Adapter {
          Luid = string.Format("0x{0:x8}_0x{1:x8}", d.LuidHigh, d.LuidLow), Name = d.Description,
          VendorId = d.VendorId, Outputs = outputs, Software = (d.Flags & 2) != 0 });
        Marshal.ReleaseComObject(a);
      }
      Marshal.ReleaseComObject(f);
      return list;
    }
  }
}
'@
}

# Vendor user-mode graphics drivers. One of these in a process means it created a D3D/OpenGL/Vulkan device.
$script:UmdPattern = '^(nvldumdx?|nvd3dumx?|nvwgf2umx?|nvoglv64|nvcuda64|amdxx64|amdxn64|amdxc64|aticfx64|atiumd64|atidxx64|atiumdag|atiu9p64|amdvlk64|igdumdim64|igd10iumd64|igd12umd64|igdgmm64|igd9dxva64|igxelpicd64|igvk64)\.dll$'
# Direct3D runtimes.
$script:RuntimePattern = '^(d3d9|d3d9on12|d3d10.*|d3d11|d3d12(core)?|dxgi|wpfgfx_cor3|wpfgfx_v0400)\.dll$'

function Get-GpuAdapters {
    <# The machine's hardware adapters: LUID (as the GPU counters spell it), name, connected outputs. #>
    [LoopGpu.Dxgi]::Adapters() | Where-Object { -not $_.Software }
}

function Get-GpuFootprint {
    <#
    .SYNOPSIS
      What process $ProcessId holds on each GPU right now.
    .OUTPUTS
      [pscustomobject] ProcessId, Devices (per adapter: Luid, Name, DrivesDisplay, DedicatedBytes,
      SharedBytes, Engines), DriverModules, RuntimeModules, HoldsGpu (true if any device or driver).
    #>
    param([Parameter(Mandatory)][int]$ProcessId)

    $adapters = @{}
    foreach ($a in Get-GpuAdapters) { $adapters[$a.Luid] = $a }

    $devices = @{}
    $samples = @()
    try {
        $samples = (Get-Counter "\GPU Process Memory(pid_${ProcessId}_*)\Dedicated Usage", "\GPU Process Memory(pid_${ProcessId}_*)\Shared Usage" -ErrorAction Stop).CounterSamples
    } catch { <# no instances: the process has no device on any adapter #> }
    foreach ($s in $samples) {
        if ($s.InstanceName -notmatch 'luid_(0x[0-9a-f]+_0x[0-9a-f]+)') { continue }
        $luid = $Matches[1]
        if (-not $devices.ContainsKey($luid)) {
            $info = $adapters[$luid]
            $devices[$luid] = [pscustomobject]@{
                Luid = $luid
                Name = if ($info) { $info.Name } else { '(unknown adapter)' }
                DrivesDisplay = [bool]($info -and $info.Outputs -gt 0)
                DedicatedBytes = 0L; SharedBytes = 0L; Engines = 0
            }
        }
        if ($s.Path -like '*dedicated usage') { $devices[$luid].DedicatedBytes = [long]$s.CookedValue }
        else { $devices[$luid].SharedBytes = [long]$s.CookedValue }
    }
    try {
        foreach ($s in (Get-Counter "\GPU Engine(pid_${ProcessId}_*)\Running Time" -ErrorAction Stop).CounterSamples) {
            if ($s.InstanceName -match 'luid_(0x[0-9a-f]+_0x[0-9a-f]+)' -and $devices.ContainsKey($Matches[1])) { $devices[$Matches[1]].Engines++ }
        }
    } catch { }

    $modules = @()
    try { $modules = @((Get-Process -Id $ProcessId -ErrorAction Stop).Modules | ForEach-Object { $_.ModuleName.ToLowerInvariant() }) }
    catch { Write-Warning "Can't list modules of process ${ProcessId} (elevated?): module checks skipped." }

    $drivers = @($modules | Where-Object { $_ -match $script:UmdPattern } | Sort-Object -Unique)
    [pscustomobject]@{
        ProcessId      = $ProcessId
        Devices        = @($devices.Values)
        DriverModules  = $drivers
        RuntimeModules = @($modules | Where-Object { $_ -match $script:RuntimePattern } | Sort-Object -Unique)
        HoldsGpu       = ($devices.Count -gt 0) -or ($drivers.Count -gt 0)
    }
}

function Format-GpuFootprint {
    param([Parameter(Mandatory, ValueFromPipeline)]$Footprint)
    process {
        if ($Footprint.Devices.Count -eq 0) { '  GPU devices : none' }
        foreach ($d in $Footprint.Devices) {
            '  GPU device  : {0} [{1}]{2} - {3:N1} MB dedicated, {4:N1} MB shared, {5} engines' -f $d.Name, $d.Luid,
                $(if ($d.DrivesDisplay) { ' (drives a display)' } else { '' }), ($d.DedicatedBytes / 1MB), ($d.SharedBytes / 1MB), $d.Engines
        }
        '  GPU drivers : {0}' -f $(if ($Footprint.DriverModules.Count) { $Footprint.DriverModules -join ', ' } else { 'none' })
        '  D3D runtime : {0}' -f $(if ($Footprint.RuntimeModules.Count) { $Footprint.RuntimeModules -join ', ' } else { 'none' })
    }
}

Export-ModuleMember -Function Get-GpuAdapters, Get-GpuFootprint, Format-GpuFootprint
