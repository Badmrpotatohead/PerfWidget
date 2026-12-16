using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace PerfWidget;

/// <summary>One memory module. Speeds in MT/s (the "3200" in DDR4-3200); 0 = unknown.</summary>
public sealed record MemoryStick(string Slot, long Bytes, string Maker, string Part, int RatedMTs, int RunningMTs);

/// <summary>
/// What the machine is: CPU model, cores, memory size, type and speed. Read once when the collector starts,
/// because none of it changes without a reboot (a BIOS memory-speed change included). Fields stay empty / 0
/// when the OS doesn't say (memory speed on macOS and on Linux without root).
/// </summary>
public sealed class MachineInfo
{
    public string CpuName = "";
    public int CpuCores, CpuThreads;
    /// <summary>Rated clock in MHz (Windows "max clock speed", Linux cpuinfo_max_freq). 0 = unknown.</summary>
    public double CpuRatedMHz;
    /// <summary>Installed memory, the sum of the modules. 0 = unknown (use Snapshot.RamTotal).</summary>
    public long RamInstalled;
    /// <summary>DDR4, DDR5, LPDDR5… or "" when unknown.</summary>
    public string RamType = "";
    /// <summary>Speed the memory is running at, MT/s (the slowest module, which sets the pace). 0 = unknown.</summary>
    public int RamMTs;
    /// <summary>True on Apple Silicon: memory is shared by CPU and GPU.</summary>
    public bool UnifiedMemory;
    public List<MemoryStick> Sticks = new();
    /// <summary>When the machine last started (UTC). Sleep doesn't reset it; a restart does.</summary>
    public DateTime BootTimeUtc;

    /// <summary>Time since the last restart.</summary>
    public TimeSpan Uptime => BootTimeUtc == default ? TimeSpan.Zero : DateTime.UtcNow - BootTimeUtc;

    /// <summary>"Ryzen 9 5900XT" from "AMD Ryzen 9 5900XT 16-Core Processor".</summary>
    public string CpuShort => ShortCpuName(CpuName);

    /// <summary>"DDR4-2933", "DDR5", or "" when neither is known.</summary>
    public string RamLabel => RamType.Length > 0 && RamMTs > 0 ? $"{RamType}-{RamMTs}" : RamType.Length > 0 ? RamType : RamMTs > 0 ? $"{RamMTs} MT/s" : "";

    public static MachineInfo Read()
    {
        var m = new MachineInfo();
        try
        {
            if (OperatingSystem.IsWindows()) ReadWindows(m);
            else if (OperatingSystem.IsMacOS()) ReadMac(m);
            else if (OperatingSystem.IsLinux()) ReadLinux(m);
        }
        catch (Exception ex) { Log.Error(ex); }
        if (m.CpuThreads <= 0) m.CpuThreads = Environment.ProcessorCount;
        try { m.BootTimeUtc = ReadBootTime(); } catch (Exception ex) { Log.Error(ex); }
        return m;
    }

    /// <summary>
    /// Windows: the tick count runs through sleep and hibernate, so now minus it is the last restart.
    /// Linux: /proc/uptime counts suspend too. macOS: the tick count stops during sleep, so read kern.boottime.
    /// </summary>
    static DateTime ReadBootTime()
    {
        var now = DateTime.UtcNow;
        if (OperatingSystem.IsLinux() && File.Exists("/proc/uptime"))
        {
            var first = File.ReadAllText("/proc/uptime").Split(' ')[0];
            if (double.TryParse(first, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var secs))
                return now - TimeSpan.FromSeconds(secs);
        }
        if (OperatingSystem.IsMacOS())
        {
            if (MacNative.BootTimeSeconds() is long sec) return DateTimeOffset.FromUnixTimeSeconds(sec).UtcDateTime;
        }
        return now - TimeSpan.FromMilliseconds(Environment.TickCount64);
    }

    public static string ShortCpuName(string name)
    {
        string s = Regex.Replace(name, @"\((R|TM)\)", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s*@\s*[\d.]+\s*GHz", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b\d+-Core\b", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b\d+(st|nd|rd|th) Gen\b", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\b(AMD|Intel|CPU|Processor|with Radeon Graphics)\b", "", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length > 0 ? s : name.Trim();
    }

    /// <summary>SMBIOS memory type codes (Win32_PhysicalMemory.SMBIOSMemoryType).</summary>
    static string SmbiosType(int t) => t switch
    {
        18 => "DDR", 19 => "DDR2", 24 => "DDR3", 26 => "DDR4", 27 => "LPDDR", 28 => "LPDDR2",
        29 => "LPDDR3", 30 => "LPDDR4", 34 => "DDR5", 35 => "LPDDR5", _ => "",
    };

    [SupportedOSPlatform("windows")]
    static void ReadWindows(MachineInfo m)
    {
        try { ReadWmi(m); }
        catch (Exception ex) { Log.Error(ex); } // WMI is unavailable in the cross-platform build running on Windows
        if (m.CpuName.Length == 0)
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            m.CpuName = (k?.GetValue("ProcessorNameString") as string ?? "").Trim();
            if (m.CpuRatedMHz <= 0 && k?.GetValue("~MHz") is int mhz) m.CpuRatedMHz = mhz;
        }
    }

    [SupportedOSPlatform("windows")]
    static void ReadWmi(MachineInfo m)
    {
        // Two one-off WMI queries at startup; nothing here runs per sample.
        using (var q = new System.Management.ManagementObjectSearcher(
                   "SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor"))
        using (var res = q.Get())
            foreach (var o in res)
                using (o)
                {
                    if (m.CpuName.Length == 0) m.CpuName = (o["Name"] as string ?? "").Trim();
                    m.CpuCores += Convert.ToInt32(o["NumberOfCores"] ?? 0);
                    m.CpuThreads += Convert.ToInt32(o["NumberOfLogicalProcessors"] ?? 0);
                    m.CpuRatedMHz = Math.Max(m.CpuRatedMHz, Convert.ToDouble(o["MaxClockSpeed"] ?? 0));
                }

        using (var q = new System.Management.ManagementObjectSearcher(
                   "SELECT DeviceLocator, Capacity, Manufacturer, PartNumber, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory"))
        using (var res = q.Get())
            foreach (var o in res)
                using (o)
                {
                    long bytes = Convert.ToInt64(o["Capacity"] ?? 0L);
                    if (bytes <= 0) continue;
                    int rated = Convert.ToInt32(o["Speed"] ?? 0);
                    int running = Convert.ToInt32(o["ConfiguredClockSpeed"] ?? 0);
                    m.Sticks.Add(new MemoryStick(
                        (o["DeviceLocator"] as string ?? "").Trim(), bytes,
                        (o["Manufacturer"] as string ?? "").Trim(), (o["PartNumber"] as string ?? "").Trim(),
                        rated, running > 0 ? running : rated));
                    if (m.RamType.Length == 0) m.RamType = SmbiosType(Convert.ToInt32(o["SMBIOSMemoryType"] ?? 0));
                }
        m.RamInstalled = m.Sticks.Sum(s => s.Bytes);
        var speeds = m.Sticks.Where(s => s.RunningMTs > 0).Select(s => s.RunningMTs).ToList();
        m.RamMTs = speeds.Count > 0 ? speeds.Min() : 0;
    }

    [SupportedOSPlatform("macos")]
    static void ReadMac(MachineInfo m)
    {
        m.CpuName = MacNative.SysctlString("machdep.cpu.brand_string") ?? "";
        m.CpuCores = (int)(MacNative.SysctlLong("hw.physicalcpu") ?? 0);
        m.CpuThreads = (int)(MacNative.SysctlLong("hw.logicalcpu") ?? 0);
        m.CpuRatedMHz = (MacNative.SysctlLong("hw.cpufrequency_max") ?? 0) / 1e6; // Intel only
        m.RamInstalled = MacNative.SysctlLong("hw.memsize") ?? 0;
        m.UnifiedMemory = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64;
    }

    [SupportedOSPlatform("linux")]
    static void ReadLinux(MachineInfo m)
    {
        var cores = new HashSet<(string, string)>();
        int threads = 0;
        string phys = "0";
        foreach (var line in File.ReadLines("/proc/cpuinfo"))
        {
            int c = line.IndexOf(':');
            if (c < 0) continue;
            string k = line[..c].Trim(), v = line[(c + 1)..].Trim();
            if (k == "processor") threads++;
            else if (k == "model name" && m.CpuName.Length == 0) m.CpuName = v;
            else if (k == "physical id") phys = v;
            else if (k == "core id") cores.Add((phys, v));
        }
        m.CpuThreads = threads;
        m.CpuCores = cores.Count;
        try
        {
            string f = "/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq";
            if (File.Exists(f) && long.TryParse(File.ReadAllText(f).Trim(), out long khz)) m.CpuRatedMHz = khz / 1000.0;
        }
        catch { }
        // Memory type and speed live in SMBIOS tables that only root can read; leave them unknown.
    }
}

/// <summary>The words both widgets show in their MACHINE section, so Windows and macOS/Linux read the same.</summary>
public static class MachineText
{
    const string Sep = "  ·  ";

    public static string Cpu(Snapshot s)
    {
        var m = s.Machine;
        string name = m.CpuShort.Length > 0 ? m.CpuShort : "CPU";
        string cores = m.CpuCores > 0 ? $"{m.CpuCores} cores / {m.CpuThreads} threads" : $"{m.CpuThreads} threads";
        return name + Sep + cores;
    }

    /// <summary>Current clock, "3.92 GHz", or "" when the OS doesn't report one (Apple Silicon).</summary>
    public static string CpuClock(Snapshot s) => s.CpuMHz > 0 ? $"{s.CpuMHz / 1000:0.00} GHz" : "";

    public static string CpuTip(Snapshot s)
    {
        var m = s.Machine;
        return (m.CpuName.Length > 0 ? m.CpuName : "CPU") + "\n" +
               (m.CpuCores > 0 ? $"{m.CpuCores} cores, {m.CpuThreads} threads\n" : $"{m.CpuThreads} threads\n") +
               (s.CpuMHz > 0 ? $"Clock now {s.CpuMHz / 1000:0.00} GHz" : "Clock not reported by the OS") +
               // Windows reports the base clock as "max clock speed"; Linux cpuinfo_max_freq is the boost ceiling
               (m.CpuRatedMHz > 0 ? $"  ·  {(s.Platform == "linux" ? "max" : "base")} {m.CpuRatedMHz / 1000:0.00} GHz"
                : s.CpuBaseMHz > 0 ? $"  ·  base {s.CpuBaseMHz / 1000:0.00} GHz" : "");
    }

    static long RamSize(Snapshot s) => s.Machine.RamInstalled > 0 ? s.Machine.RamInstalled : s.RamTotal;

    public static string Ram(Snapshot s)
    {
        var m = s.Machine;
        string text = $"{RamSize(s) / Fmt.GiB:0} GB";
        if (m.RamLabel.Length > 0) text += " " + m.RamLabel;
        else if (m.UnifiedMemory) text += " unified";
        if (m.Sticks.Count > 1)
            text += Sep + (m.Sticks.All(x => x.Bytes == m.Sticks[0].Bytes)
                ? $"{m.Sticks.Count} × {m.Sticks[0].Bytes / Fmt.GiB:0} GB"
                : $"{m.Sticks.Count} modules");
        return text;
    }

    public static string RamTip(Snapshot s)
    {
        var m = s.Machine;
        var lines = new List<string> { $"{RamSize(s) / Fmt.GiB:0} GB installed" + (m.RamLabel.Length > 0 ? $", running as {m.RamLabel}" : "") };
        if (m.Sticks.Count > 0)
        {
            lines.Add("");
            foreach (var x in m.Sticks)
                lines.Add($"{x.Slot}  {x.Bytes / Fmt.GiB:0} GB  {x.Maker} {x.Part}".TrimEnd() +
                          (x.RatedMTs > 0 && x.RatedMTs != x.RunningMTs ? $"  ·  rated {x.RatedMTs}, running {x.RunningMTs}" : x.RunningMTs > 0 ? $"  ·  {x.RunningMTs}" : ""));
            var makers = m.Sticks.Select(x => x.Maker).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (makers.Count > 1) lines.Add($"\nModules from {makers.Count} different makers.");
        }
        else if (m.UnifiedMemory) lines.Add("Shared by the CPU and GPU.");
        else lines.Add("Memory type and speed: not reported by this OS without admin rights.");
        if (s.RamTotal > 0 && m.RamInstalled > 0) lines.Add($"\nUsable by the OS: {Fmt.GB(s.RamTotal)} GB");
        return string.Join("\n", lines);
    }

    public static string Gpu(Snapshot s)
    {
        string name = Regex.Replace(s.GpuName, @"^(NVIDIA|AMD)\s+", "").Trim();
        if (name.Length == 0) name = "GPU";
        return s.VramTotal > 0 ? name + Sep + $"{s.VramTotal / Fmt.GiB:0} GB" : name;
    }

    /// <summary>Used share of the drive, 0..100.</summary>
    public static double DriveUsedPct(DriveStat d) => d.Total > 0 ? 100.0 * (d.Total - d.Free) / d.Total : 0;

    /// <summary>0 normal, 2 under 10% free, 3 under 5% free.</summary>
    public static int DriveLevel(DriveStat d)
    {
        double free = d.Total > 0 ? 100.0 * d.Free / d.Total : 100;
        return free < 5 ? 3 : free < 10 ? 2 : 0;
    }

    public static string DriveRest(DriveStat d) => $" free of {Fmt.Bytes(d.Total)}";

    public static string DriveTip(Snapshot s, DriveStat d) =>
        $"{d.Name}  {Fmt.Bytes(d.Free)} free of {Fmt.Bytes(d.Total)}  ({100 - DriveUsedPct(d):0}% free)" +
        (d.HasPagefile ? (s.Platform == "windows" ? "\nHolds the page file." : "\nHolds swap.") : "");

    public static string FooterTip(Snapshot s) =>
        $"{s.ProcessCount} processes  ·  {s.ThreadCount:N0} threads  ·  this monitor uses {s.SelfCpuPct:0.0}% CPU";
}
