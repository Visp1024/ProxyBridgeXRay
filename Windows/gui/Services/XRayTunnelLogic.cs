using System;
using System.Collections.Generic;
using System.Linq;

namespace ProxyBridge.GUI.Services;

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
