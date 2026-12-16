using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia.Threading;
using ProxyBridge.GUI.Common;
using ProxyBridge.GUI.Services;
using ProxyBridge.GUI.Views;

namespace ProxyBridge.GUI.ViewModels;

public enum XRayTunnelState { Stopped, Running, Crashed }

/// <summary>One row of the XRay connections list.</summary>
public class XRayTunnelItem : ViewModelBase
{
    private XRayTunnelConfig _config;
    private XRayTunnelState _state = XRayTunnelState.Stopped;
    private int _exitCode;

    public XRayTunnelItem(XRayTunnelConfig config) => _config = config;

    public XRayTunnelConfig Config => _config;
    public string Id => _config.Id;
    public string Name => _config.Name;
    public string ServerDisplay => $"{_config.ServerAddress}:{_config.ServerPort}";
    public string PortsDisplay => $":{_config.LocalPort} / :{_config.HttpPort}";

    public XRayTunnelState State
    {
        get => _state;
        set
        {
            if (!SetProperty(ref _state, value)) return;
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsStopped));
            OnPropertyChanged(nameof(IsCrashed));
        }
    }

    public bool IsRunning => _state == XRayTunnelState.Running;
    public bool IsStopped => _state == XRayTunnelState.Stopped;
    public bool IsCrashed => _state == XRayTunnelState.Crashed;

    public int ExitCode
    {
        get => _exitCode;
        set => SetProperty(ref _exitCode, value);
    }

    public void Update(XRayTunnelConfig config)
    {
        _config = config;
        OnPropertyChanged(nameof(Config));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(ServerDisplay));
        OnPropertyChanged(nameof(PortsDisplay));
    }
}

// XRay tunnels: list, processes, managed proxy configs and status bar.
public partial class MainWindowViewModel
{
    private readonly XRayTunnelManager _tunnelManager = new();
    private readonly Dictionary<string, uint> _tunnelConfigIds = new();   // tunnel id -> proxy config id (active profile)
    private string _xRayPath = "";
    private bool _isAnyXRayRunning;
    private bool _isXRayCrashed;
    private string _xRayStatusText = "";
    private string _xRayStatusTooltip = "";

    public ObservableCollection<XRayTunnelItem> XRayTunnels { get; } = new();

    public ICommand ShowXRayTunnelsCommand { get; private set; } = null!;
    public ICommand StartAutoStartTunnelsCommand { get; private set; } = null!;
    public ICommand StopAllTunnelsCommand { get; private set; } = null!;

    public string XRayPath
    {
        get => _xRayPath;
        set
        {
            if (!SetProperty(ref _xRayPath, value ?? "")) return;
            SaveXRaySettings();
        }
    }

    public bool IsAnyXRayRunning
    {
        get => _isAnyXRayRunning;
        private set { if (SetProperty(ref _isAnyXRayRunning, value)) OnPropertyChanged(nameof(IsNoXRayRunning)); }
    }

    // Grey dot: nothing running and nothing crashed. Red dot: nothing running, something crashed.
    public bool IsNoXRayRunning => !_isAnyXRayRunning && !_isXRayCrashed;

    public bool IsXRayCrashed
    {
        get => _isXRayCrashed;
        private set { if (SetProperty(ref _isXRayCrashed, value)) OnPropertyChanged(nameof(IsNoXRayRunning)); }
    }

    public string XRayStatusText
    {
        get => _xRayStatusText;
        private set => SetProperty(ref _xRayStatusText, value);
    }

    public string XRayStatusTooltip
    {
        get => _xRayStatusTooltip;
        private set => SetProperty(ref _xRayStatusTooltip, value);
    }

    private IEnumerable<XRayTunnelConfig> TunnelConfigs => XRayTunnels.Select(i => i.Config);

    private XRayTunnelItem? FindTunnel(string id) => XRayTunnels.FirstOrDefault(t => t.Id == id);

    // ---- init / persistence ----

    private void InitXRayTunnels()
    {
        ShowXRayTunnelsCommand = new RelayCommand(async () =>
        {
            try { await ShowXRayTunnelsWindowAsync(); }
            catch (Exception ex) { QueueActivityLog($"XRay connections window failed: {ex.Message}"); }
        });
        StartAutoStartTunnelsCommand = new RelayCommand(async () =>
        {
            try { await StartAutoStartTunnelsAsync(interactive: true); }
            catch (Exception ex) { QueueActivityLog($"XRay start failed: {ex.Message}"); }
        });
        StopAllTunnelsCommand = new RelayCommand(() =>
        {
            foreach (var t in XRayTunnels.Where(t => t.State != XRayTunnelState.Stopped).ToList())
                StopTunnel(t.Id);
        });

        _tunnelManager.LogReceived += msg =>
        {
            lock (_activityLogLock)
                _pendingActivityLogs.Add($"[{DateTime.Now:HH:mm:ss}] {msg}\n");
        };
        _tunnelManager.TunnelStopped += (id, code) => Dispatcher.UIThread.Post(() =>
        {
            var item = FindTunnel(id);
            // Intentional stops set State=Stopped first; a restart leaves the
            // tunnel running again. Anything else is a crash.
            if (item == null || item.State != XRayTunnelState.Running || _tunnelManager.IsRunning(id)) return;
            item.ExitCode = code;
            item.State = XRayTunnelState.Crashed;
            UpdateXRayStatus();
        });

        ProxyConfig.NameResolver = pc => XRayTunnelLogic.TunnelDisplayName(pc.Type, pc.Host, pc.Port, TunnelConfigs);
        UpdateXRayStatus();
    }

    private void LoadXRaySettings(AppSettings settings)
    {
        if (XRayTunnelLogic.Migrate(settings))
        {
            XRayTunnelLogic.MirrorLegacy(settings);
            _settingsService.SaveSettings(settings);
            QueueActivityLog("XRay: settings migrated to the connections list");
        }

        _xRayPath = settings.XRayPath ?? "";
        OnPropertyChanged(nameof(XRayPath));
        XRayTunnels.Clear();
        foreach (var t in settings.XRayTunnels)
            XRayTunnels.Add(new XRayTunnelItem(t));
        UpdateXRayStatus();
    }

    private void SaveXRaySettings()
    {
        var settings = _settingsService.LoadSettings();
        settings.XRayTunnels = XRayTunnels.Select(t => t.Config.Clone()).ToList();
        settings.XRayPath = _xRayPath;
        XRayTunnelLogic.MirrorLegacy(settings);
        _settingsService.SaveSettings(settings);
    }

    // ---- managed proxy configs ----

    // Each tunnel is exposed to the routing core as SOCKS5 127.0.0.1:LocalPort.
    // The config stays registered while the tunnel is stopped: deleting it would
    // strand every rule that references it.
    private void EnsureTunnelProxyConfig(XRayTunnelConfig cfg)
    {
        if (_proxyService == null) return;
        if (!ushort.TryParse(cfg.LocalPort, out var port)) return;

        ProxyConfig? managed = null;
        if (_tunnelConfigIds.TryGetValue(cfg.Id, out var knownId))
            managed = ProxyConfigs.FirstOrDefault(p => p.Id == knownId);
        managed ??= FindLoopbackRecord(cfg.LocalPort);

        if (managed != null)
        {
            _tunnelConfigIds[cfg.Id] = managed.Id;
            if (managed.Port != cfg.LocalPort)
            {
                try { _proxyService.EditProxyConfig(managed.Id, managed.Type, managed.Host, port, managed.Username, managed.Password); }
                catch (Exception ex) { QueueActivityLog($"XRay [{cfg.Name}]: could not update proxy config port ({ex.Message})"); }
                managed.Port = cfg.LocalPort;
                SaveCurrentProfileAsync();
            }
            return;
        }

        try
        {
            uint nativeId = _proxyService.AddProxyConfig("SOCKS5", XRayTunnelLogic.LoopbackHost, port, "", "");
            if (nativeId == 0) return;
            _tunnelConfigIds[cfg.Id] = nativeId;
            ProxyConfigs.Add(new ProxyConfig { Id = nativeId, Type = "SOCKS5", Host = XRayTunnelLogic.LoopbackHost, Port = cfg.LocalPort });
            SaveCurrentProfileAsync();
        }
        catch (Exception ex)
        {
            QueueActivityLog($"XRay [{cfg.Name}]: could not register proxy config with routing core ({ex.Message})");
        }
    }

    private ProxyConfig? FindLoopbackRecord(string port) => ProxyConfigs.FirstOrDefault(p =>
        p.Host == XRayTunnelLogic.LoopbackHost && p.Port == port &&
        string.Equals(p.Type, "SOCKS5", StringComparison.OrdinalIgnoreCase));

    private ProxyConfig? TunnelRecord(XRayTunnelConfig cfg) =>
        _tunnelConfigIds.TryGetValue(cfg.Id, out var id)
            ? ProxyConfigs.FirstOrDefault(p => p.Id == id) ?? FindLoopbackRecord(cfg.LocalPort)
            : FindLoopbackRecord(cfg.LocalPort);

    // Called when the routing core has (re)built its proxy configs: at startup
    // and after a profile switch.
    private void EnsureAllTunnelProxyConfigs()
    {
        _tunnelConfigIds.Clear();
        foreach (var t in XRayTunnels)
            EnsureTunnelProxyConfig(t.Config);
        RefreshXRayNames();
    }

    // Rules and proxy dropdowns show tunnels as "XRay · Name (:port)".
    private void RefreshXRayNames()
    {
        foreach (var pc in ProxyConfigs)
            pc.RaiseDisplayNameChanged();
        foreach (var rule in ProxyRules.Where(r => r.Action == "PROXY" && r.ProxyConfigId > 0))
            rule.ProxyConfigDisplay = ProxyConfigs.FirstOrDefault(p => p.Id == rule.ProxyConfigId)?.DisplayName ?? "";
    }

    // ---- start / stop ----

    private async Task<bool> EnsureXRayBinaryAsync(bool interactive)
    {
        if (XRayService.FindXRayExecutable(_xRayPath) != null) return true;
        if (!interactive || _mainWindow == null) return false;

        var downloadWindow = new XRayDownloadWindow();
        var downloadVm = new XRayDownloadViewModel();
        downloadWindow.DataContext = downloadVm;
        await downloadWindow.ShowDialog(_mainWindow);
        if (downloadVm.DownloadedPath == null) return false;   // cancelled or failed

        XRayPath = downloadVm.DownloadedPath;
        return true;
    }

    public async Task<bool> StartTunnelAsync(string id)
    {
        var item = FindTunnel(id);
        if (item == null) return false;
        if (_tunnelManager.IsRunning(id)) return true;
        if (!await EnsureXRayBinaryAsync(interactive: true)) return false;
        return StartTunnelCore(item);
    }

    private bool StartTunnelCore(XRayTunnelItem item)
    {
        bool ok;
        try { ok = _tunnelManager.Start(item.Config, _xRayPath); }
        catch (Exception ex)
        {
            QueueActivityLog($"XRay [{item.Name}] start failed: {ex.Message}");
            ok = false;
        }

        item.ExitCode = ok ? 0 : -1;
        item.State = ok ? XRayTunnelState.Running : XRayTunnelState.Crashed;
        if (ok) EnsureTunnelProxyConfig(item.Config);
        UpdateXRayStatus();
        return ok;
    }

    public void StopTunnel(string id)
    {
        var item = FindTunnel(id);
        if (item == null) return;
        item.State = XRayTunnelState.Stopped;   // before Stop: the exit event must not read as a crash
        try { _tunnelManager.Stop(id); }
        catch (Exception ex) { QueueActivityLog($"XRay [{item.Name}] stop failed: {ex.Message}"); }
        UpdateXRayStatus();
    }

    private static bool IsStartable(XRayTunnelConfig c) =>
        !string.IsNullOrWhiteSpace(c.ServerAddress) &&
        !string.IsNullOrWhiteSpace(c.Uuid) &&
        !string.IsNullOrWhiteSpace(c.PublicKey);

    private async Task StartAutoStartTunnelsAsync(bool interactive)
    {
        var targets = XRayTunnels
            .Where(t => t.Config.AutoStartXRay && IsStartable(t.Config) && !_tunnelManager.IsRunning(t.Id))
            .ToList();
        if (targets.Count == 0) return;

        if (!await EnsureXRayBinaryAsync(interactive))
        {
            QueueActivityLog("XRay auto-start skipped: binary not found");
            return;
        }

        // Each tunnel independently: one failing does not stop the others.
        foreach (var t in targets)
            StartTunnelCore(t);
    }

    private async Task AutoStartTunnelsOnLaunchAsync()
    {
        await Task.Delay(800);
        await Dispatcher.UIThread.InvokeAsync(() => StartAutoStartTunnelsAsync(interactive: false));
    }

    // ---- add / edit / delete ----

    // Ports of 127.0.0.1 proxy records in the active profile and every saved
    // profile, minus the current ports of `exceptTunnelId` (its own records).
    public IReadOnlySet<int> ReservedProfilePorts(string? exceptTunnelId)
    {
        var records = new List<(string, string, string)>();
        foreach (var pc in ProxyConfigs) records.Add((pc.Type, pc.Host, pc.Port));
        foreach (var name in ProfileManager.GetProfileNames().Where(n => n != _activeProfileName))
            foreach (var pc in ProfileManager.LoadProfile(name).ProxyConfigs)
                records.Add((pc.Type, pc.Host, pc.Port));

        var own = exceptTunnelId != null ? FindTunnel(exceptTunnelId)?.Config : null;
        return XRayTunnelLogic.ReservedPorts(records, own);
    }

    public XRayPortError ValidateTunnelPorts(XRayTunnelConfig cfg) =>
        XRayTunnelLogic.ValidatePorts(cfg, TunnelConfigs, ReservedProfilePorts(cfg.Id));

    public (string Socks, string Http) NextFreeTunnelPorts() =>
        XRayTunnelLogic.NextFreePorts(TunnelConfigs, ReservedProfilePorts(null));

    private static bool NeedsRestart(XRayTunnelConfig a, XRayTunnelConfig b) =>
        a.ServerAddress != b.ServerAddress || a.ServerPort != b.ServerPort || a.Uuid != b.Uuid ||
        a.Flow != b.Flow || a.Sni != b.Sni || a.Fingerprint != b.Fingerprint ||
        a.PublicKey != b.PublicKey || a.ShortId != b.ShortId || a.SpiderX != b.SpiderX ||
        a.LocalPort != b.LocalPort || a.HttpPort != b.HttpPort ||
        a.XudpEnabled != b.XudpEnabled || a.XudpProxyUDP443 != b.XudpProxyUDP443;

    // Adds a new tunnel or updates the one with the same Id.
    public void SaveTunnel(XRayTunnelConfig cfg)
    {
        var item = FindTunnel(cfg.Id);
        if (item == null)
        {
            XRayTunnels.Add(new XRayTunnelItem(cfg));
            EnsureTunnelProxyConfig(cfg);
            SaveXRaySettings();
            RefreshXRayNames();
            UpdateXRayStatus();
            return;
        }

        var old = item.Config;
        if (old.LocalPort != cfg.LocalPort)
            RetargetTunnelPort(old, cfg.LocalPort);

        bool restart = _tunnelManager.IsRunning(cfg.Id) && NeedsRestart(old, cfg);
        item.Update(cfg);
        if (restart)
        {
            bool ok;
            try { ok = _tunnelManager.Restart(cfg, _xRayPath); }
            catch (Exception ex) { QueueActivityLog($"XRay [{cfg.Name}] restart failed: {ex.Message}"); ok = false; }
            item.ExitCode = ok ? 0 : -1;
            item.State = ok ? XRayTunnelState.Running : XRayTunnelState.Crashed;
        }

        EnsureTunnelProxyConfig(cfg);
        SaveXRaySettings();
        RefreshXRayNames();
        UpdateXRayStatus();
    }

    // Moves the tunnel's proxy record to the new port in the active profile
    // (routing core) and in every other saved profile, so no rule loses it.
    private void RetargetTunnelPort(XRayTunnelConfig old, string newPort)
    {
        var rec = TunnelRecord(old);
        if (rec != null && ushort.TryParse(newPort, out var port))
        {
            try { _proxyService?.EditProxyConfig(rec.Id, rec.Type, rec.Host, port, rec.Username, rec.Password); }
            catch (Exception ex) { QueueActivityLog($"XRay [{old.Name}]: could not update proxy config port ({ex.Message})"); }
            rec.Port = newPort;
            _tunnelConfigIds[old.Id] = rec.Id;
            SaveCurrentProfile();
        }

        foreach (var name in ProfileManager.GetProfileNames().Where(n => n != _activeProfileName))
        {
            var profile = ProfileManager.LoadProfile(name);
            if (XRayTunnelLogic.RetargetPort(profile, old.LocalPort, newPort))
                ProfileManager.SaveProfile(name, profile);
        }
    }

    public IReadOnlyList<(string Profile, int Rules)> RulesReferencingTunnel(string id)
    {
        var item = FindTunnel(id);
        if (item == null) return Array.Empty<(string, int)>();

        var result = new List<(string, int)>();
        var rec = TunnelRecord(item.Config);
        int active = rec == null ? 0 : ProxyRules.Count(r => r.Action == "PROXY" && r.ProxyConfigId == rec.Id);
        if (active > 0) result.Add((_activeProfileName, active));

        foreach (var name in ProfileManager.GetProfileNames().Where(n => n != _activeProfileName))
        {
            int n = XRayTunnelLogic.CountRulesForPort(ProfileManager.LoadProfile(name), item.Config.LocalPort);
            if (n > 0) result.Add((name, n));
        }
        return result;
    }

    public void DeleteTunnel(string id, TunnelDeleteAction action, string? redirectTunnelId)
    {
        var item = FindTunnel(id);
        if (item == null) return;
        var redirect = action == TunnelDeleteAction.Redirect && redirectTunnelId != null ? FindTunnel(redirectTunnelId) : null;
        if (action == TunnelDeleteAction.Redirect && (redirect == null || redirect.Id == id))
        {
            QueueActivityLog($"XRay: cannot delete '{item.Name}' — redirect target not found");
            return;
        }

        // Active profile: through the routing core.
        var rec = TunnelRecord(item.Config);
        if (rec != null)
        {
            ProxyConfig? target = null;
            if (redirect != null)
            {
                EnsureTunnelProxyConfig(redirect.Config);
                target = TunnelRecord(redirect.Config);
            }

            foreach (var rule in ProxyRules.Where(r => r.Action == "PROXY" && r.ProxyConfigId == rec.Id).ToList())
            {
                if (target != null)
                {
                    rule.ProxyConfigId = target.Id;
                }
                else
                {
                    rule.Action = action == TunnelDeleteAction.Block ? "BLOCK" : "DIRECT";
                    rule.ProxyConfigId = 0;
                    if (rule.FullConeUdp)
                    {
                        rule.FullConeUdp = false;
                        _proxyService?.SetRuleFullCone(rule.RuleId, false);
                    }
                }
                rule.ProxyConfigDisplay = target?.DisplayName ?? "";
                _proxyService?.EditRule(rule.RuleId, rule.ProcessName, rule.TargetHosts, rule.TargetPorts,
                                        rule.Protocol, rule.Action, rule.ProxyConfigId);
            }

            _proxyService?.DeleteProxyConfig(rec.Id);
            ProxyConfigs.Remove(rec);
            SaveCurrentProfile();
        }

        // Other profiles: edit the files.
        foreach (var name in ProfileManager.GetProfileNames().Where(n => n != _activeProfileName))
        {
            var profile = ProfileManager.LoadProfile(name);
            if (XRayTunnelLogic.ApplyTunnelDelete(profile, item.Config.LocalPort, action, redirect?.Config.LocalPort))
                ProfileManager.SaveProfile(name, profile);
        }

        item.State = XRayTunnelState.Stopped;
        _tunnelManager.Remove(id);
        _tunnelConfigIds.Remove(id);
        XRayTunnels.Remove(item);
        SaveXRaySettings();
        RefreshXRayNames();
        UpdateXRayStatus();
        QueueActivityLog($"XRay: connection '{item.Name}' deleted");
    }

    // ---- status bar ----

    private void UpdateXRayStatus()
    {
        var running = XRayTunnels.Where(t => t.State == XRayTunnelState.Running).ToList();
        var (kind, names) = XRayTunnelLogic.SummarizeStatus(
            XRayTunnels.Select(t => (t.Name, t.IsRunning, t.IsCrashed)));
        IsAnyXRayRunning = kind == XRayStatusKind.Running;
        IsXRayCrashed = kind == XRayStatusKind.Crashed;

        XRayStatusText = kind switch
        {
            XRayStatusKind.Crashed => string.Format(_loc.XRayStatusCrashed, string.Join(", ", names)),
            XRayStatusKind.None => _loc.XRayStatusStopped,
            _ when running.Count == 1 => string.Format(_loc.XRayStatusOne, running[0].Name, running[0].Config.LocalPort, running[0].Config.HttpPort),
            _ => string.Format(_loc.XRayStatusMany, running.Count, XRayTunnels.Count, string.Join(", ", names)),
        };

        XRayStatusTooltip = XRayTunnels.Count == 0
            ? _loc.XRayTipNone
            : string.Join("\n", XRayTunnels.Select(t => t.State switch
            {
                XRayTunnelState.Running => string.Format(_loc.XRayTipRunning, t.Name, t.Config.LocalPort, t.Config.HttpPort),
                XRayTunnelState.Crashed => string.Format(_loc.XRayTipCrashed, t.Name, t.ExitCode),
                _ => string.Format(_loc.XRayTipStopped, t.Name),
            }));
    }

    private async Task ShowXRayTunnelsWindowAsync()
    {
        if (_mainWindow == null) return;
        var window = new XRayTunnelsWindow { DataContext = new XRayTunnelsViewModel(this) };
        await window.ShowDialog(_mainWindow);
    }
}
