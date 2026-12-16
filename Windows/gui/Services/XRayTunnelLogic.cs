using System;
using System.Collections.Generic;
using System.Linq;

namespace ProxyBridge.GUI.Services;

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
