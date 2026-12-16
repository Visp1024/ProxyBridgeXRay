using System;
using System.Collections.Generic;
using System.Linq;

namespace ProxyBridge.GUI.Services;

/// <summary>
/// Owns one <see cref="XRayService"/> (one xray process) per tunnel id.
/// Tunnels never share state: starting, stopping or a crash of one tunnel
/// does not touch the others.
/// </summary>
public sealed class XRayTunnelManager : IDisposable
{
    private readonly Dictionary<string, XRayService> _services = new();
    private readonly object _lock = new();

    public event Action<string>? LogReceived;
    public event Action<string>? TunnelStarted;
    public event Action<string, int>? TunnelStopped;   // tunnel id, exit code

    public bool Start(XRayTunnelConfig cfg, string xrayPath)
    {
        XRayService svc;
        lock (_lock)
        {
            if (!_services.TryGetValue(cfg.Id, out svc!))
            {
                svc = new XRayService();
                var id = cfg.Id;
                svc.LogReceived += msg => LogReceived?.Invoke(msg);
                svc.Started     += ()  => TunnelStarted?.Invoke(id);
                svc.Stopped     += code => TunnelStopped?.Invoke(id, code);
                _services[id] = svc;
            }
        }
        return svc.Start(cfg, xrayPath);
    }

    public void Stop(string tunnelId)
    {
        XRayService? svc;
        lock (_lock) _services.TryGetValue(tunnelId, out svc);
        svc?.Stop();
    }

    public void StopAll()
    {
        List<XRayService> all;
        lock (_lock) all = _services.Values.ToList();
        foreach (var svc in all) svc.Stop();
    }

    public bool IsRunning(string tunnelId)
    {
        lock (_lock)
            return _services.TryGetValue(tunnelId, out var svc) && svc.IsRunning;
    }

    public IReadOnlyCollection<string> RunningIds
    {
        get { lock (_lock) return _services.Where(kv => kv.Value.IsRunning).Select(kv => kv.Key).ToList(); }
    }

    public bool Restart(XRayTunnelConfig cfg, string xrayPath)
    {
        Stop(cfg.Id);
        return Start(cfg, xrayPath);
    }

    public void Remove(string tunnelId)
    {
        XRayService? svc;
        lock (_lock)
        {
            if (!_services.Remove(tunnelId, out svc)) return;
        }
        svc.Dispose();
    }

    public void Dispose()
    {
        List<XRayService> all;
        lock (_lock)
        {
            all = _services.Values.ToList();
            _services.Clear();
        }
        foreach (var svc in all)
        {
            try { svc.Dispose(); } catch { }
        }
    }
}
