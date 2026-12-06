using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace PerfWidget;

/// <summary>
/// Internet health: how fast traffic moves (summed over every adapter that has a gateway, because a PC with
/// Ethernet and Wi-Fi both up can send traffic over either), whether the internet actually answers (a short TCP
/// connect to public resolver addresses), and how long a name lookup takes. The probes run off the sampling thread
/// every 10 s, every 4 s while down. No data is sent: connections are opened and closed.
/// Works on every OS because it only uses System.Net.NetworkInformation.
/// </summary>
public sealed class NetSampler : IDisposable
{
    static readonly string[] Probes = { "1.1.1.1", "8.8.8.8", "9.9.9.9" };

    List<NetworkInterface> nics = new();
    long nicStamp = long.MinValue;
    readonly Dictionary<string, (long Rx, long Tx)> prev = new();
    long lastStamp;

    // written by the probe task, read by the sampling thread
    volatile bool online = true;
    volatile int latencyMs = -1;
    volatile int dnsMs = -1;
    int dnsSlow;
    int fails;
    long probeStamp = long.MinValue;
    int probing;
    readonly CancellationTokenSource cts = new();

    public void Fill(Snapshot s)
    {
        if (nicStamp == long.MinValue || Stopwatch.GetElapsedTime(nicStamp).TotalSeconds >= 10
            || nics.Any(n => { try { return n.OperationalStatus != OperationalStatus.Up; } catch { return true; } }))
        {
            nics = Pick();
            nicStamp = Stopwatch.GetTimestamp();
        }

        if (nics.Count == 0)
        {
            // no adapter with a gateway: nothing can reach the internet
            prev.Clear(); lastStamp = 0;
            s.NetLink = false; s.NetOnline = false;
            s.NetName = ""; s.NetKind = "";
            StartProbe(force: true);
            return;
        }

        s.NetLink = true;
        s.NetName = string.Join(" + ", nics.Select(n => n.Name));
        s.NetKind = string.Join(" + ", nics.Select(Kind).Distinct());
        s.NetLinkBps = nics.Max(n => Math.Max(0, n.Speed));

        long now = Stopwatch.GetTimestamp();
        double dt = lastStamp == 0 ? 0 : Stopwatch.GetElapsedTime(lastStamp, now).TotalSeconds;
        double down = 0, up = 0;
        var next = new Dictionary<string, (long, long)>();
        foreach (var n in nics)
        {
            try
            {
                var st = n.GetIPv4Statistics();
                long rx = st.BytesReceived, tx = st.BytesSent;
                if (dt > 0.2 && prev.TryGetValue(n.Id, out var p))
                {
                    down += Math.Max(0, (rx - p.Rx) / dt);
                    up += Math.Max(0, (tx - p.Tx) / dt);
                }
                next[n.Id] = (rx, tx);
            }
            catch { }
        }
        prev.Clear();
        foreach (var kv in next) prev[kv.Key] = kv.Value;
        lastStamp = now;
        s.NetDownBps = down;
        s.NetUpBps = up;

        StartProbe(force: false);
        s.NetOnline = online;
        s.NetLatencyMs = latencyMs >= 0 ? latencyMs : null;
        s.NetDnsMs = dnsMs >= 0 ? dnsMs : null;
        s.NetDnsSlow = dnsSlow >= 2;
    }

    static string Kind(NetworkInterface n) => n.NetworkInterfaceType switch
    {
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet => "Ethernet",
        var t => t.ToString(),
    };

    /// <summary>Adapters that can carry internet traffic: up, not loopback/tunnel, with an IPv4 gateway.</summary>
    static List<NetworkInterface> Pick()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType != NetworkInterfaceType.Loopback
                    && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .Where(n =>
                {
                    try
                    {
                        return n.GetIPProperties().GatewayAddresses.Any(g =>
                            g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any));
                    }
                    catch { return false; }
                })
                .OrderByDescending(n => n.Speed)
                .ToList();
        }
        catch { return new List<NetworkInterface>(); }
    }

    void StartProbe(bool force)
    {
        double every = online ? 10 : 4;
        if (!force && probeStamp != long.MinValue && Stopwatch.GetElapsedTime(probeStamp).TotalSeconds < every) return;
        if (Interlocked.Exchange(ref probing, 1) == 1) return;
        probeStamp = Stopwatch.GetTimestamp();
        bool haveLink = nics.Count > 0;
        _ = Task.Run(async () =>
        {
            try
            {
                int best = -1;
                foreach (var host in Probes)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    try
                    {
                        using var c = new TcpClient();
                        using var to = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
                        to.CancelAfter(2000);
                        await c.ConnectAsync(host, 443, to.Token).ConfigureAwait(false);
                        best = (int)Math.Round(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
                        break;
                    }
                    catch { }
                }
                if (best >= 0)
                {
                    // Name lookup speed through the system resolver, with a random name so nothing is cached.
                    // A slow resolver (dead VPN adapter first in line, bad DNS server) makes half the web "not load".
                    long d0 = Stopwatch.GetTimestamp();
                    try { await System.Net.Dns.GetHostAddressesAsync($"pw{Random.Shared.Next():x}.cloudflare.com", cts.Token).ConfigureAwait(false); }
                    catch { }
                    int dms = (int)Math.Round(Stopwatch.GetElapsedTime(d0).TotalMilliseconds);
                    dnsMs = dms;
                    dnsSlow = dms >= 500 ? dnsSlow + 1 : 0;
                    fails = 0; latencyMs = best; online = true;
                }
                else if (++fails >= 2 || !haveLink) { latencyMs = -1; online = false; }
            }
            catch { }
            finally { Interlocked.Exchange(ref probing, 0); }
        });
    }

    public void Dispose() => cts.Cancel();
}
