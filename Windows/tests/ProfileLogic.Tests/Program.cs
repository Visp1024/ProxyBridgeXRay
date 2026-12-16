using System;
using System.Collections.Generic;
using System.Linq;
using ProxyBridge.GUI.Services;

// Plain-assert test runner for the pure profile logic in ProfileManager.
// Run with: dotnet run --project Windows/tests/ProfileLogic.Tests

int failed = 0;

void Check(bool condition, string name)
{
    if (condition)
    {
        Console.WriteLine($"  PASS  {name}");
    }
    else
    {
        Console.WriteLine($"  FAIL  {name}");
        failed++;
    }
}

ProxyProfile MakeProfile(params (uint id, string type)[] configs) => new()
{
    ProxyConfigs = configs.Select(c => new ProxyConfigEntry
    {
        Id = c.id, Type = c.type, Host = "127.0.0.1", Port = "1080"
    }).ToList()
};

Console.WriteLine("NormalizeIds");
{
    // Session native ids (7, 9) must become stable sequential ids (1, 2),
    // and rules must be remapped to follow the config they pointed at.
    var profile = MakeProfile((7, "HTTP"), (9, "SOCKS5"));
    profile.ProxyRules.Add(new ProxyRuleConfig { ProcessName = "game.exe", Action = "PROXY", ProxyConfigId = 9 });
    ProfileManager.NormalizeIds(profile);

    Check(profile.ProxyConfigs[0].Id == 1, "first config renumbered to 1");
    Check(profile.ProxyConfigs[1].Id == 2, "second config renumbered to 2");
    Check(profile.ProxyRules[0].ProxyConfigId == 2, "rule follows its config to the new id");
}
{
    // A dangling reference cannot survive a save: it becomes 0 (visible), never
    // an id that accidentally collides with another config after renumbering.
    var profile = MakeProfile((1, "HTTP"), (3, "SOCKS5"));
    profile.ProxyRules.Add(new ProxyRuleConfig { ProcessName = "game.exe", Action = "PROXY", ProxyConfigId = 2 });
    ProfileManager.NormalizeIds(profile);

    Check(profile.ProxyRules[0].ProxyConfigId == 0, "dangling rule reference saved as 0");
}

Console.WriteLine("ResolveRuleProxyConfigId");
var idMap = new Dictionary<uint, uint> { [1] = 10, [3] = 11 };
var configs = new (uint Id, string Type)[] { (10, "HTTP"), (11, "SOCKS5") };
{
    uint resolved = ProfileManager.ResolveRuleProxyConfigId(
        savedId: 3, fullConeUdp: false, action: "PROXY", idMap, configs, out var warning);
    Check(resolved == 11, "valid reference maps straight through");
    Check(warning == null, "no warning for a valid reference");
}
{
    // The MK1 case: rule saved with an id that no longer exists, FullConeUdp on.
    // Full cone only works over SOCKS5, so a single SOCKS5 config is an
    // unambiguous repair target.
    uint resolved = ProfileManager.ResolveRuleProxyConfigId(
        savedId: 2, fullConeUdp: true, action: "PROXY", idMap, configs, out var warning);
    Check(resolved == 11, "dangling full-cone rule re-linked to the only SOCKS5 config");
    Check(warning != null, "repair is reported, not silent");
}
{
    // Dangling, not full cone, two candidate configs: ambiguous — must fail
    // loudly with 0 rather than guess.
    uint resolved = ProfileManager.ResolveRuleProxyConfigId(
        savedId: 2, fullConeUdp: false, action: "PROXY", idMap, configs, out var warning);
    Check(resolved == 0, "ambiguous dangling reference resolves to 0");
    Check(warning != null, "ambiguous dangling reference is reported");
}
{
    // Dangling with exactly one config overall: unambiguous, take it.
    var oneMap = new Dictionary<uint, uint> { [1] = 10 };
    var oneConfig = new (uint Id, string Type)[] { (10, "HTTP") };
    uint resolved = ProfileManager.ResolveRuleProxyConfigId(
        savedId: 5, fullConeUdp: false, action: "PROXY", oneMap, oneConfig, out var warning);
    Check(resolved == 10, "dangling reference re-linked to the only config");
    Check(warning != null, "repair is reported, not silent");
}
{
    // Non-PROXY rules never reference a config.
    uint resolved = ProfileManager.ResolveRuleProxyConfigId(
        savedId: 2, fullConeUdp: false, action: "BLOCK", idMap, configs, out var warning);
    Check(resolved == 0, "non-PROXY rule resolves to 0");
    Check(warning == null, "non-PROXY rule produces no warning");
}
{
    // PROXY rule saved with 0 (legacy profiles): treat as dangling and repair.
    uint resolved = ProfileManager.ResolveRuleProxyConfigId(
        savedId: 0, fullConeUdp: true, action: "PROXY", idMap, configs, out var warning);
    Check(resolved == 11, "legacy PROXY rule with id 0 re-linked via full-cone repair");
}

Console.WriteLine("XRayTunnelLogic.Migrate");
{   // Migrate_LegacySingleXRay_BecomesOneTunnel
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "de.example.com", Sni = "www.microsoft.com",
        LocalPort = "10808", HttpPort = "10809", AutoStartXRay = true, XRayPath = @"C:\x\xray.exe", XudpProxyUDP443 = "skip" } };
    Check(XRayTunnelLogic.Migrate(s), "migrate reports change");
    Check(s.XRayTunnels.Count == 1, "one tunnel created");
    var t = s.XRayTunnels[0];
    Check(t.Name == "www.microsoft.com", "name from SNI");
    Check(t.ServerAddress == "de.example.com", "server kept");
    Check(t.LocalPort == "10808" && t.HttpPort == "10809", "ports kept");
    Check(t.AutoStartXRay && t.XudpProxyUDP443 == "skip", "autostart and xudp kept");
    Check(s.XRayPath == @"C:\x\xray.exe", "xray path moved to app level");
    Check(!string.IsNullOrEmpty(t.Id), "tunnel has id");
}
{   // Migrate_LegacyWithoutSni_NameFromAddress
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "1.2.3.4" } };
    XRayTunnelLogic.Migrate(s);
    Check(s.XRayTunnels.Count == 1 && s.XRayTunnels[0].Name == "1.2.3.4", "name falls back to address");
}
{   // Migrate_EmptyLegacy_NoTunnel
    var s = new AppSettings { XRay = new XRayConfig() };
    Check(!XRayTunnelLogic.Migrate(s) && s.XRayTunnels.Count == 0, "empty legacy config creates nothing");
}
{   // Migrate_NullLegacy_NoTunnel
    var s = new AppSettings { XRay = null };
    Check(!XRayTunnelLogic.Migrate(s) && s.XRayTunnels.Count == 0, "missing legacy config creates nothing");
}
{   // Migrate_AlreadyMigrated_Untouched
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "x" } };
    s.XRayTunnels.Add(new XRayTunnelConfig { Name = "DE", ServerAddress = "de" });
    Check(!XRayTunnelLogic.Migrate(s) && s.XRayTunnels.Count == 1 && s.XRayTunnels[0].Name == "DE", "existing list wins");
}
{   // MirrorLegacy_WritesFirstTunnel
    var s = new AppSettings { XRayPath = @"C:\x\xray.exe" };
    s.XRayTunnels.Add(new XRayTunnelConfig { Name = "DE", ServerAddress = "de", LocalPort = "10810" });
    s.XRayTunnels.Add(new XRayTunnelConfig { Name = "US", ServerAddress = "us" });
    XRayTunnelLogic.MirrorLegacy(s);
    Check(s.XRay!.ServerAddress == "de" && s.XRay.LocalPort == "10810" && s.XRay.XRayPath == @"C:\x\xray.exe", "legacy mirror = first tunnel");
    Check(s.XRay.GetType() == typeof(XRayConfig), "mirror is a plain XRayConfig");
}
{   // MirrorLegacy_EmptyList_Null
    var s = new AppSettings { XRay = new XRayConfig { ServerAddress = "old" } };
    XRayTunnelLogic.MirrorLegacy(s);
    Check(s.XRay == null, "no tunnels -> legacy mirror cleared");
}
{   // Json_RoundTrip_KeepsTunnels
    var s = new AppSettings { XRayPath = "p" }; s.XRayTunnels.Add(new XRayTunnelConfig { Id = "abc", Name = "DE", LocalPort = "10810" });
    var json = System.Text.Json.JsonSerializer.Serialize(s, AppSettingsContext.Default.AppSettings);
    var back = System.Text.Json.JsonSerializer.Deserialize(json, AppSettingsContext.Default.AppSettings)!;
    Check(back.XRayTunnels[0].Id == "abc" && back.XRayTunnels[0].Name == "DE" && back.XRayTunnels[0].LocalPort == "10810" && back.XRayPath == "p", "tunnels survive json round trip");
}
{   // Clone_IsDeepAndKeepsId
    var t = new XRayTunnelConfig { Id = "abc", Name = "DE", LocalPort = "1" };
    var c = t.Clone(); c.LocalPort = "2";
    Check(c.Id == "abc" && c.Name == "DE" && t.LocalPort == "1", "clone copies fields and is independent");
}

Console.WriteLine("XRayTunnelLogic ports & names");
{
    XRayTunnelConfig T(string id, string sp, string hp) => new() { Id = id, Name = id, LocalPort = sp, HttpPort = hp };
    var none = new HashSet<int>();
    Check(XRayTunnelLogic.NextFreePorts(Array.Empty<XRayTunnelConfig>(), none) == ("10808", "10809"), "NextFreePorts_Empty_Default");
    Check(XRayTunnelLogic.NextFreePorts(new[] { T("a","10808","10809") }, none) == ("10810", "10811"), "NextFreePorts_SkipsUsedPair");
    Check(XRayTunnelLogic.NextFreePorts(new[] { T("a","10808","10809") }, new HashSet<int>{10811}) == ("10812", "10813"), "NextFreePorts_SkipsReservedProfilePort");
    Check(XRayTunnelLogic.NextFreePorts(new[] { T("a","10810","10809") }, none) == ("10812", "10813"), "NextFreePorts_PairNeedsBothFree");

    var all = new[] { T("a","10808","10809"), T("b","10810","10811") };
    Check(XRayTunnelLogic.ValidatePorts(T("b","10810","10811"), all, none) == XRayPortError.None, "ValidatePorts_OwnPortsOk");
    Check(XRayTunnelLogic.ValidatePorts(T("b","10808","10811"), all, none) == XRayPortError.SocksTaken, "ValidatePorts_SocksOfOtherTunnel");
    Check(XRayTunnelLogic.ValidatePorts(T("b","10810","10808"), all, none) == XRayPortError.HttpTaken, "ValidatePorts_HttpCollidesWithOtherSocks");
    Check(XRayTunnelLogic.ValidatePorts(T("b","10810","10810"), all, none) == XRayPortError.SameAsSocks, "ValidatePorts_SameAsSocks");
    Check(XRayTunnelLogic.ValidatePorts(T("b","70000","10811"), all, none) == XRayPortError.InvalidSocks, "ValidatePorts_InvalidSocks");
    Check(XRayTunnelLogic.ValidatePorts(T("b","10810","x"), all, none) == XRayPortError.InvalidHttp, "ValidatePorts_InvalidHttp");
    Check(XRayTunnelLogic.ValidatePorts(T("c","10900","10901"), all, new HashSet<int>{10900}) == XRayPortError.SocksTaken, "ValidatePorts_ReservedByProfileRecord");
    Check(XRayTunnelLogic.ValidatePorts(T("c","10900","10901"), all, new HashSet<int>{10901}) == XRayPortError.HttpTaken, "ValidatePorts_HttpReservedByProfileRecord");

    Check(XRayTunnelLogic.TunnelDisplayName("SOCKS5","127.0.0.1","10810", all) == "XRay · b (:10810)", "DisplayName_Tunnel");
    Check(XRayTunnelLogic.TunnelDisplayName("socks5","127.0.0.1","10810", all) == "XRay · b (:10810)", "DisplayName_TypeCaseInsensitive");
    Check(XRayTunnelLogic.TunnelDisplayName("HTTP","127.0.0.1","10810", all) == null, "DisplayName_HttpNotTunnel");
    Check(XRayTunnelLogic.TunnelDisplayName("SOCKS5","192.168.1.5","10810", all) == null, "DisplayName_OtherHost");
    Check(XRayTunnelLogic.TunnelDisplayName("SOCKS5","127.0.0.1","10811", all) == null, "DisplayName_HttpPortIsNotTunnel");

    Check(XRayTunnelLogic.NameFromVless("vless://u@h:443?sni=s#%F0%9F%87%A9%F0%9F%87%AA%20Germany","s","h") == "🇩🇪 Germany", "NameFromVless_EncodedFragment");
    Check(XRayTunnelLogic.NameFromVless("vless://u@h:443?sni=s","s","h") == "s", "NameFromVless_NoFragment_Sni");
    Check(XRayTunnelLogic.NameFromVless("vless://u@h:443#","","h") == "h", "NameFromVless_EmptyFragment_Address");
    Check(XRayTunnelLogic.NameFromVless("vless://u@h:443#%E0%A4%A","","h") == "%E0%A4%A", "NameFromVless_BrokenEscape_RawText");
}

Console.WriteLine("XRayTunnelLogic profile operations");
{
    ProxyProfile P() => new()
    {
        ProxyConfigs = new()
        {
            new ProxyConfigEntry { Id = 1, Type = "SOCKS5", Host = "127.0.0.1", Port = "10808" },
            new ProxyConfigEntry { Id = 2, Type = "SOCKS5", Host = "127.0.0.1", Port = "10810" },
        },
        ProxyRules = new()
        {
            new ProxyRuleConfig { ProcessName = "a.exe", Action = "PROXY", ProxyConfigId = 1, FullConeUdp = true },
            new ProxyRuleConfig { ProcessName = "b.exe", Action = "PROXY", ProxyConfigId = 1 },
            new ProxyRuleConfig { ProcessName = "c.exe", Action = "PROXY", ProxyConfigId = 2 },
            new ProxyRuleConfig { ProcessName = "d.exe", Action = "DIRECT" },
        }
    };

    var p = P();
    Check(XRayTunnelLogic.CountRulesForPort(p, "10808") == 2, "CountRules_OnlyProxyRulesOfRecord");
    Check(XRayTunnelLogic.CountRulesForPort(p, "12345") == 0, "CountRules_NoRecord_Zero");
    Check(XRayTunnelLogic.FindTunnelRecord(p, "10810")?.Id == 2, "FindTunnelRecord_ByPort");

    p = P();
    Check(XRayTunnelLogic.RetargetPort(p, "10808", "10820") && p.ProxyConfigs[0].Port == "10820" && p.ProxyRules[0].ProxyConfigId == 1, "RetargetPort_KeepsRuleLinks");
    Check(!XRayTunnelLogic.RetargetPort(p, "11111", "10830"), "RetargetPort_NoRecord_NoChange");

    p = P();
    Check(XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Block, null), "Delete_Block_ReportsChange");
    Check(p.ProxyRules.Take(2).All(r => r.Action == "BLOCK" && r.ProxyConfigId == 0 && !r.FullConeUdp), "Delete_Block");
    Check(p.ProxyConfigs.All(c => c.Port != "10808") && p.ProxyRules[2].ProxyConfigId == 2 && p.ProxyRules[3].Action == "DIRECT", "Delete_RemovesRecord_OtherRulesIntact");

    p = P();
    XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Direct, null);
    Check(p.ProxyRules.Take(2).All(r => r.Action == "DIRECT" && r.ProxyConfigId == 0), "Delete_Direct");

    p = P();
    XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Redirect, "10810");
    Check(p.ProxyRules.Take(2).All(r => r.Action == "PROXY" && r.ProxyConfigId == 2) && p.ProxyRules[0].FullConeUdp, "Delete_Redirect_ExistingRecord_KeepsFullCone");

    p = P();
    XRayTunnelLogic.ApplyTunnelDelete(p, "10808", TunnelDeleteAction.Redirect, "10812");
    var added = XRayTunnelLogic.FindTunnelRecord(p, "10812");
    Check(added != null && added.Id == 3 && p.ProxyRules[0].ProxyConfigId == 3 && p.ProxyRules[1].ProxyConfigId == 3, "Delete_Redirect_AddsMissingRecord");

    Check(!XRayTunnelLogic.ApplyTunnelDelete(new ProxyProfile(), "10808", TunnelDeleteAction.Block, null), "Delete_NoRecord_NoChange");
}

Console.WriteLine("XRayTunnelLogic review fixes");
{   // ReservedPorts_ExcludesBothOwnPorts (HTTP record on the tunnel's own HTTP port must not block saving it)
    var own = new XRayTunnelConfig { Id = "a", LocalPort = "10808", HttpPort = "10809" };
    var recs = new[] { ("SOCKS5", "127.0.0.1", "10808"), ("HTTP", "127.0.0.1", "10809"), ("SOCKS5", "127.0.0.1", "10900"), ("SOCKS5", "10.0.0.1", "10901") };
    var r = XRayTunnelLogic.ReservedPorts(recs, own);
    Check(!r.Contains(10808) && !r.Contains(10809), "ReservedPorts_ExcludesBothOwnPorts");
    Check(r.Contains(10900) && !r.Contains(10901), "ReservedPorts_OtherLoopbackOnly");
    Check(XRayTunnelLogic.ReservedPorts(recs, null).Contains(10809), "ReservedPorts_NoOwner_AllLoopback");
    Check(XRayTunnelLogic.ValidatePorts(own, new[] { own }, r) == XRayPortError.None, "ValidatePorts_MigratedTunnelWithHttpRecord_Ok");
}
{   // SummarizeStatus: running wins, else crashed is reported, else none
    var s1 = XRayTunnelLogic.SummarizeStatus(new[] { ("DE", false, true), ("NL", true, false) });
    Check(s1.Kind == XRayStatusKind.Running && s1.Names.SequenceEqual(new[] { "NL" }), "SummarizeStatus_RunningWins");
    var s2 = XRayTunnelLogic.SummarizeStatus(new[] { ("DE", false, true), ("US", false, false) });
    Check(s2.Kind == XRayStatusKind.Crashed && s2.Names.SequenceEqual(new[] { "DE" }), "SummarizeStatus_CrashedVisible");
    var s3 = XRayTunnelLogic.SummarizeStatus(new[] { ("US", false, false) });
    Check(s3.Kind == XRayStatusKind.None && s3.Names.Count == 0, "SummarizeStatus_AllStopped");
}

Console.WriteLine(failed == 0 ? "\nAll tests passed." : $"\n{failed} test(s) FAILED.");
return failed == 0 ? 0 : 1;
