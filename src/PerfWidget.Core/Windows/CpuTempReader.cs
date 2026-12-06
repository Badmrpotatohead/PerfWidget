using System;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net.Http;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PerfWidget;

/// <summary>
/// CPU temperature. Windows has no driver-free way to read Ryzen temps, so this reads LibreHardwareMonitor
/// while that app is running: first its Remote Web Server (http://127.0.0.1:8085/data.json, what current
/// versions offer), then the old WMI sensors (versions before 0.9.5). Returns null otherwise; retries every minute.
/// </summary>
[SupportedOSPlatform("windows")]
sealed class CpuTempReader
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(600) };
    static readonly Regex Number = new(@"-?\d+(?:[.,]\d+)?", RegexOptions.Compiled);

    long nextTry;
    double? last;
    public string? Source { get; private set; }

    public double? Read()
    {
        long now = Stopwatch.GetTimestamp();
        if (now < nextTry) return last;

        double? v = null;
        string? src = null;
        try { v = ReadWeb(); if (v != null) src = "LibreHardwareMonitor"; } catch { }
        if (v == null)
        {
            try { v = ReadWmi(); if (v != null) src = "LibreHardwareMonitor"; } catch { }
        }
        last = v;
        Source = src;
        nextTry = now + Stopwatch.Frequency * (v != null ? 3 : 60);
        return last;
    }

    static double? ReadWmi()
    {
        using var searcher = new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
            "SELECT Identifier, Name, Value FROM Sensor WHERE SensorType='Temperature'");
        double? best = null, any = null;
        foreach (ManagementBaseObject mo in searcher.Get())
        {
            using (mo)
            {
                string id = (mo["Identifier"] as string ?? "").ToLowerInvariant();
                string name = mo["Name"] as string ?? "";
                if (!id.Contains("cpu")) continue;
                double v = Convert.ToDouble(mo["Value"]);
                if (v <= 0 || v > 125) continue;
                if (name.Contains("Tctl") || name.Contains("Tdie") || name.Contains("Package")) best = Math.Max(best ?? 0, v);
                any = Math.Max(any ?? 0, v);
            }
        }
        return best ?? any;
    }

    static double? ReadWeb()
    {
        string json = Http.GetStringAsync("http://127.0.0.1:8085/data.json").GetAwaiter().GetResult();
        using var doc = JsonDocument.Parse(json);
        double? best = null, any = null;
        Walk(doc.RootElement, false, false, ref best, ref any);
        return best ?? any;
    }

    // data.json is a tree: machine > hardware (CPU has a cpu icon) > "Temperatures" > sensor leaves with "Value": "52.4 °C".
    static void Walk(JsonElement n, bool inCpu, bool inTemps, ref double? best, ref double? any)
    {
        if (n.ValueKind != JsonValueKind.Object) return;
        string text = n.TryGetProperty("Text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() ?? "" : "";
        string icon = n.TryGetProperty("ImageURL", out var im) && im.ValueKind == JsonValueKind.String ? im.GetString() ?? "" : "";
        if (icon.Contains("cpu", StringComparison.OrdinalIgnoreCase)) inCpu = true;
        else if (icon.Length > 0 && icon.Contains("icon", StringComparison.OrdinalIgnoreCase) && !icon.Contains("temperature", StringComparison.OrdinalIgnoreCase)
                 && !icon.Contains("transparent", StringComparison.OrdinalIgnoreCase)) inCpu = false;
        if (text == "Temperatures") inTemps = true;

        bool hasKids = n.TryGetProperty("Children", out var kids) && kids.ValueKind == JsonValueKind.Array && kids.GetArrayLength() > 0;
        if (!hasKids && inCpu && inTemps && n.TryGetProperty("Value", out var val) && val.ValueKind == JsonValueKind.String)
        {
            string s = val.GetString() ?? "";
            if (s.Contains('C') && Number.Match(s) is { Success: true } m
                && double.TryParse(m.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0 && d <= 125)
            {
                if (text.Contains("Tctl") || text.Contains("Tdie") || text.Contains("Package") || text.Contains("Core Max"))
                    best = Math.Max(best ?? 0, d);
                any = Math.Max(any ?? 0, d);
            }
        }
        if (hasKids) foreach (var c in kids.EnumerateArray()) Walk(c, inCpu, inTemps, ref best, ref any);
    }
}
