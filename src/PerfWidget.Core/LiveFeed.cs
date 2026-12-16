using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace PerfWidget;

/// <summary>
/// Machine-readable live snapshot for other tools (Orbit, scripts, Claude).
/// The running widget rewrites live.json in the data dir (see AppPaths) every 2 s (atomic replace).
/// Readers should treat the file as stale when "t" is older than ~10 s (widget closed).
/// Schema is versioned by "v"; fields are only ever added within a version.
/// </summary>
public static class LiveFeed
{
    public const int SchemaVersion = 1;
    public const int IntervalSec = 2;
    public static string FilePath => AppPaths.LiveFeedFile;

    /// <summary>Who writes the feed: "widget" (the window) or "sampler" (the hidden process Orbit runs).</summary>
    public static string Writer = "widget";

    static DateTime lastWrite = DateTime.MinValue;

    public static void MaybeWrite(Snapshot s, string? cpuTempSource)
    {
        if ((s.Time - lastWrite).TotalSeconds < IntervalSec - 0.1) return;
        lastWrite = s.Time;
        try
        {
            string path = FilePath, tmp = path + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(tmp, Json(s, cpuTempSource));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    static double R(double v, int digits = 1) => Math.Round(v, digits);

    public static byte[] Json(Snapshot s, string? cpuTempSource)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteNumber("v", SchemaVersion);
            w.WriteString("t", s.Time.ToUniversalTime().ToString("o"));
            w.WriteNumber("intervalSec", IntervalSec);
            w.WriteString("source", "PerfWidget");
            w.WriteString("platform", s.Platform);
            w.WriteNumber("pid", Environment.ProcessId);
            w.WriteString("exe", Environment.ProcessPath);
            w.WriteString("writer", Writer);

            // verdict = worst warning, or all clear (notes stay in "issues" with severity 1)
            var top = s.Warnings.FirstOrDefault();
            w.WriteStartObject("verdict");
            w.WriteNumber("severity", top?.Severity ?? 0);
            w.WriteString("title", top?.Title ?? "All clear");
            w.WriteString("detail", top?.Detail ?? "");
            w.WriteString("bottleneck", s.Bottleneck);
            w.WriteEndObject();

            w.WriteStartArray("issues");
            foreach (var i in s.Issues)
            {
                w.WriteStartObject();
                w.WriteNumber("severity", i.Severity);
                w.WriteString("resource", i.Resource);
                w.WriteString("title", i.Title);
                w.WriteString("detail", i.Detail);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            // hardware, read once at startup (0 / "" = the OS doesn't say)
            var m = s.Machine;
            w.WriteStartObject("machine");
            w.WriteString("cpuName", m.CpuName);
            w.WriteNumber("cpuCores", m.CpuCores);
            w.WriteNumber("cpuThreads", m.CpuThreads);
            w.WriteNumber("cpuRatedMhz", R(m.CpuRatedMHz, 0));
            w.WriteNumber("ramInstalledBytes", m.RamInstalled);
            w.WriteString("ramType", m.RamType);
            w.WriteNumber("ramMts", m.RamMTs);
            // last restart (sleep doesn't reset it); null when unknown
            if (m.BootTimeUtc != default)
            {
                w.WriteString("bootTimeUtc", m.BootTimeUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture));
                w.WriteNumber("uptimeSeconds", (long)m.Uptime.TotalSeconds);
            }
            else { w.WriteNull("bootTimeUtc"); w.WriteNull("uptimeSeconds"); }
            w.WriteStartArray("ramSticks");
            foreach (var st in m.Sticks)
            {
                w.WriteStartObject();
                w.WriteString("slot", st.Slot);
                w.WriteNumber("bytes", st.Bytes);
                w.WriteString("maker", st.Maker);
                w.WriteString("part", st.Part);
                w.WriteNumber("ratedMts", st.RatedMTs);
                w.WriteNumber("runningMts", st.RunningMTs);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();

            w.WriteStartObject("cpu");
            w.WriteNumber("pct", R(s.CpuPct));
            w.WriteNumber("logical", s.LogicalCpus);
            w.WriteNumber("mhz", R(s.CpuMHz, 0));
            w.WriteNumber("baseMhz", R(s.CpuBaseMHz, 0));
            w.WriteNumber("perfLimitPct", R(s.CpuPerfLimit));
            if (s.CpuTemp is double ct) w.WriteNumber("tempC", R(ct)); else w.WriteNull("tempC");
            w.WriteString("tempSource", cpuTempSource);
            if (s.ThermalLevel is int tl) w.WriteNumber("thermalLevel", tl); else w.WriteNull("thermalLevel");
            Opt(w, "stallPct", s.CpuStallPct);
            w.WriteNumber("processes", s.ProcessCount);
            w.WriteNumber("threads", s.ThreadCount);
            w.WriteEndObject();

            w.WriteStartObject("memory");
            w.WriteNumber("totalBytes", s.RamTotal);
            w.WriteNumber("usedBytes", s.RamUsed);
            w.WriteNumber("pct", s.RamTotal > 0 ? R(100.0 * s.RamUsed / s.RamTotal) : 0);
            w.WriteNumber("cacheBytes", s.Cache);
            w.WriteNumber("commitBytes", s.CommitTotal);
            w.WriteNumber("commitLimitBytes", s.CommitLimit);
            w.WriteNumber("pagefileTotalBytes", s.PagefileTotal);
            w.WriteNumber("pagefileUsedBytes", s.PagefileUsed);
            w.WriteNumber("pagingInBps", R(s.PagesInBps, 0));
            w.WriteNumber("pagingOutBps", R(s.PagesOutBps, 0));
            w.WriteNumber("compressedBytes", s.Compressed);
            if (s.MemoryPressure is int mp) w.WriteNumber("pressure", mp); else w.WriteNull("pressure");
            Opt(w, "memStallPct", s.MemStallPct);
            Opt(w, "ioStallPct", s.IoStallPct);
            w.WriteEndObject();

            w.WriteStartObject("gpu");
            w.WriteString("name", s.GpuName);
            w.WriteNumber("pct", R(s.GpuPct));
            w.WriteNumber("vramUsedBytes", s.VramUsed);
            w.WriteNumber("vramTotalBytes", s.VramTotal);
            Opt(w, "tempC", s.GpuTemp);
            Opt(w, "slowdownTempC", s.GpuSlowdownTemp);
            Opt(w, "powerW", s.GpuPowerW);
            Opt(w, "powerLimitW", s.GpuPowerLimitW);
            Opt(w, "clockMhz", s.GpuClockMHz);
            Opt(w, "maxClockMhz", s.GpuMaxClockMHz);
            Opt(w, "fanPct", s.GpuFanPct);
            w.WriteString("throttle", GpuSensors.Describe(s.GpuThrottleReasons & GpuSensors.BadThrottle));
            w.WriteEndObject();

            w.WriteStartObject("net");
            w.WriteBoolean("link", s.NetLink);
            w.WriteBoolean("online", s.NetOnline);
            w.WriteString("adapter", s.NetName);
            w.WriteString("kind", s.NetKind);
            w.WriteNumber("downBps", R(s.NetDownBps, 0));
            w.WriteNumber("upBps", R(s.NetUpBps, 0));
            w.WriteNumber("linkBps", R(s.NetLinkBps, 0));
            if (s.NetLatencyMs is int lat) w.WriteNumber("latencyMs", lat); else w.WriteNull("latencyMs");
            if (s.NetDnsMs is int dns) w.WriteNumber("dnsMs", dns); else w.WriteNull("dnsMs");
            w.WriteEndObject();

            w.WriteStartArray("disks");
            foreach (var d in s.Disks)
            {
                w.WriteStartObject();
                w.WriteString("name", d.Name);
                w.WriteNumber("busyPct", R(d.BusyPct));
                w.WriteNumber("bps", R(d.Bps, 0));
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteStartArray("drives");
            foreach (var d in s.Drives)
            {
                w.WriteStartObject();
                w.WriteString("name", d.Name);
                w.WriteNumber("freeBytes", d.Free);
                w.WriteNumber("totalBytes", d.Total);
                w.WriteBoolean("hasPagefile", d.HasPagefile);
                w.WriteEndObject();
            }
            w.WriteEndArray();

            // apps that matter: top by RAM, CPU, GPU and I/O, merged, capped at 20
            var apps = s.Groups.OrderByDescending(g => g.Ram).Take(10)
                .Concat(s.Groups.OrderByDescending(g => g.CpuPct).Take(8))
                .Concat(s.Groups.OrderByDescending(g => g.GpuPct).Take(4))
                .Concat(s.Groups.OrderByDescending(g => g.IoBps).Take(4))
                .Distinct().OrderByDescending(g => g.Ram).Take(20);
            w.WriteStartArray("apps");
            foreach (var g in apps)
            {
                w.WriteStartObject();
                w.WriteString("name", g.Name);
                w.WriteNumber("processes", g.Members.Count);
                w.WriteNumber("cpuPct", R(g.CpuPct));
                w.WriteNumber("maxThreadPct", R(g.MaxThreadPct));
                w.WriteNumber("ramBytes", g.Ram);
                w.WriteNumber("commitBytes", g.Commit);
                w.WriteNumber("gpuPct", R(g.GpuPct));
                w.WriteNumber("vramBytes", g.Vram);
                w.WriteNumber("ioBps", R(g.IoBps, 0));
                w.WriteEndObject();
            }
            w.WriteEndArray();

            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    static void Opt(Utf8JsonWriter w, string name, double? v)
    {
        if (v is double d) w.WriteNumber(name, R(d)); else w.WriteNull(name);
    }
}
