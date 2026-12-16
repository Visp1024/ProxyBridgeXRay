using System;
using System.Collections.Generic;
using System.Linq;

namespace ProxyBridge.GUI.Services;

public enum XRayStatusKind { None, Running, Crashed }

public enum TunnelDeleteAction { Block, Direct, Redirect }

public enum XRayPortError { None, InvalidSocks, InvalidHttp, SameAsSocks, SocksTaken, HttpTaken }

/// <summary>
/// Pure (UI- and core-free) logic for the XRay tunnel list: settings migration,
/// port allocation/validation, display names and .pbprofile edits.
/// </summary>
public static class XRayTunnelLogic
{
    // Converts the pre-4.2 single XRay config into the first tunnel of the list.
    // Runs only while the list is empty, so an already-migrated list always wins.
    public static bool Migrate(AppSettings s)
    {
        if (s.XRayTunnels.Count > 0) return false;
        var legacy = s.XRay;
        if (legacy == null || string.IsNullOrWhiteSpace(legacy.ServerAddress)) return false;

        var t = new XRayTunnelConfig();
        CopyXRay(legacy, t);
        t.Name = !string.IsNullOrWhiteSpace(legacy.Sni) ? legacy.Sni.Trim() : legacy.ServerAddress.Trim();
        t.XRayPath = "";
        s.XRayTunnels.Add(t);

        if (string.IsNullOrWhiteSpace(s.XRayPath) && !string.IsNullOrWhiteSpace(legacy.XRayPath))
            s.XRayPath = legacy.XRayPath;
        return true;
    }

    // Keeps AppSettings.XRay as a copy of the first tunnel so a rollback to
    // 4.1.x still finds a working single-tunnel config.
    public static void MirrorLegacy(AppSettings s)
    {
        if (s.XRayTunnels.Count == 0) { s.XRay = null; return; }
        var mirror = new XRayConfig();
        CopyXRay(s.XRayTunnels[0], mirror);
        mirror.XRayPath = s.XRayPath;
        s.XRay = mirror;
    }

    public const string LoopbackHost = "127.0.0.1";
    private const int FirstSocksPort = 10808;

    // First (socks, socks+1) pair starting at 10808 with step 2 where neither
    // port is used by a tunnel or reserved by a profile's 127.0.0.1 record.
    public static (string Socks, string Http) NextFreePorts(
        IEnumerable<XRayTunnelConfig> tunnels, IReadOnlySet<int> reservedPorts)
    {
        var used = UsedPorts(tunnels, exceptTunnelId: null);
        used.UnionWith(reservedPorts);
        for (int p = FirstSocksPort; p < 65535; p += 2)
            if (!used.Contains(p) && !used.Contains(p + 1))
                return (p.ToString(), (p + 1).ToString());
        return ("", "");
    }

    // reservedPorts: ports of 127.0.0.1 proxy records in all profiles, minus the
    // candidate's own current LocalPort (the caller collects them).
    public static XRayPortError ValidatePorts(
        XRayTunnelConfig candidate, IEnumerable<XRayTunnelConfig> allTunnels, IReadOnlySet<int> reservedPorts)
    {
        if (!TryPort(candidate.LocalPort, out int socks)) return XRayPortError.InvalidSocks;
        if (!TryPort(candidate.HttpPort,  out int http))  return XRayPortError.InvalidHttp;
        if (socks == http) return XRayPortError.SameAsSocks;

        var used = UsedPorts(allTunnels, candidate.Id);
        if (used.Contains(socks) || reservedPorts.Contains(socks)) return XRayPortError.SocksTaken;
        if (used.Contains(http)  || reservedPorts.Contains(http))  return XRayPortError.HttpTaken;
        return XRayPortError.None;
    }

    // Loopback proxy-record ports that a tunnel must not take. Both of `own`'s
    // current ports are excluded: its own SOCKS/HTTP records are not a conflict.
    public static HashSet<int> ReservedPorts(
        IEnumerable<(string Type, string Host, string Port)> records, XRayTunnelConfig? own)
    {
        var ports = new HashSet<int>();
        foreach (var (_, host, port) in records)
            if (host == LoopbackHost && TryPort(port, out int p)) ports.Add(p);
        if (own != null)
        {
            if (TryPort(own.LocalPort, out int s)) ports.Remove(s);
            if (TryPort(own.HttpPort,  out int h)) ports.Remove(h);
        }
        return ports;
    }

    // Status bar summary: running tunnels win; otherwise crashed ones are shown.
    public static (XRayStatusKind Kind, List<string> Names) SummarizeStatus(
        IEnumerable<(string Name, bool Running, bool Crashed)> tunnels)
    {
        var list = tunnels.ToList();
        var running = list.Where(t => t.Running).Select(t => t.Name).ToList();
        if (running.Count > 0) return (XRayStatusKind.Running, running);
        var crashed = list.Where(t => t.Crashed).Select(t => t.Name).ToList();
        return crashed.Count > 0 ? (XRayStatusKind.Crashed, crashed) : (XRayStatusKind.None, new List<string>());
    }

    public static string? TunnelDisplayName(string type, string host, string port, IEnumerable<XRayTunnelConfig> tunnels)
    {
        if (!string.Equals(type, "SOCKS5", StringComparison.OrdinalIgnoreCase) || host != LoopbackHost) return null;
        var t = tunnels.FirstOrDefault(x => x.LocalPort == port);
        return t == null ? null : $"XRay · {t.Name} (:{port})";
    }

    public static string NameFromVless(string url, string sni, string address)
    {
        int hash = url.IndexOf('#');
        if (hash >= 0)
        {
            var raw = url[(hash + 1)..];
            string name;
            try { name = Uri.UnescapeDataString(raw).Trim(); } catch { name = raw.Trim(); }
            if (name.Length > 0) return name;
        }
        return !string.IsNullOrWhiteSpace(sni) ? sni.Trim() : address.Trim();
    }

    // ---- .pbprofile operations (a tunnel's record is SOCKS5 127.0.0.1:<LocalPort>) ----

    public static ProxyConfigEntry? FindTunnelRecord(ProxyProfile p, string port) =>
        p.ProxyConfigs.FirstOrDefault(c =>
            string.Equals(c.Type, "SOCKS5", StringComparison.OrdinalIgnoreCase) &&
            c.Host == LoopbackHost && c.Port == port);

    public static bool RetargetPort(ProxyProfile p, string oldPort, string newPort)
    {
        var rec = FindTunnelRecord(p, oldPort);
        if (rec == null || oldPort == newPort) return false;
        rec.Port = newPort;
        return true;
    }

    public static int CountRulesForPort(ProxyProfile p, string port)
    {
        var rec = FindTunnelRecord(p, port);
        return rec == null ? 0 : p.ProxyRules.Count(r => r.Action == "PROXY" && r.ProxyConfigId == rec.Id);
    }

    // Re-points (or blocks / sends direct) every rule that uses the deleted
    // tunnel's record, then removes the record.
    public static bool ApplyTunnelDelete(ProxyProfile p, string port, TunnelDeleteAction action, string? redirectPort)
    {
        var rec = FindTunnelRecord(p, port);
        if (rec == null) return false;

        uint redirectId = 0;
        if (action == TunnelDeleteAction.Redirect)
        {
            if (string.IsNullOrEmpty(redirectPort) || redirectPort == port)
                throw new ArgumentException("redirect needs another tunnel's port", nameof(redirectPort));
            var target = FindTunnelRecord(p, redirectPort);
            if (target == null)
            {
                target = new ProxyConfigEntry
                {
                    Id = p.ProxyConfigs.Count == 0 ? 1 : p.ProxyConfigs.Max(c => c.Id) + 1,
                    Type = "SOCKS5", Host = LoopbackHost, Port = redirectPort
                };
                p.ProxyConfigs.Add(target);
            }
            redirectId = target.Id;
        }

        foreach (var r in p.ProxyRules.Where(r => r.Action == "PROXY" && r.ProxyConfigId == rec.Id))
        {
            switch (action)
            {
                case TunnelDeleteAction.Redirect:
                    r.ProxyConfigId = redirectId;
                    break;
                default:
                    r.Action = action == TunnelDeleteAction.Block ? "BLOCK" : "DIRECT";
                    r.ProxyConfigId = 0;
                    r.FullConeUdp = false;
                    break;
            }
        }

        p.ProxyConfigs.Remove(rec);
        return true;
    }

    private static bool TryPort(string s, out int port) =>
        int.TryParse(s?.Trim(), out port) && port >= 1 && port <= 65535;

    private static HashSet<int> UsedPorts(IEnumerable<XRayTunnelConfig> tunnels, string? exceptTunnelId)
    {
        var used = new HashSet<int>();
        foreach (var t in tunnels)
        {
            if (exceptTunnelId != null && t.Id == exceptTunnelId) continue;
            if (TryPort(t.LocalPort, out int a)) used.Add(a);
            if (TryPort(t.HttpPort,  out int b)) used.Add(b);
        }
        return used;
    }

    private static void CopyXRay(XRayConfig from, XRayConfig to)
    {
        to.ServerAddress   = from.ServerAddress;
        to.ServerPort      = from.ServerPort;
        to.Uuid            = from.Uuid;
        to.Flow            = from.Flow;
        to.Sni             = from.Sni;
        to.Fingerprint     = from.Fingerprint;
        to.PublicKey       = from.PublicKey;
        to.ShortId         = from.ShortId;
        to.SpiderX         = from.SpiderX;
        to.LocalPort       = from.LocalPort;
        to.HttpPort        = from.HttpPort;
        to.XRayPath        = from.XRayPath;
        to.AutoStartXRay   = from.AutoStartXRay;
        to.XudpEnabled     = from.XudpEnabled;
        to.XudpProxyUDP443 = from.XudpProxyUDP443;
    }
}
