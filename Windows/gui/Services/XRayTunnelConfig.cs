using System;

namespace ProxyBridge.GUI.Services;

/// <summary>
/// One XRay VLESS+REALITY tunnel (typically one country). Each tunnel runs its
/// own xray process with its own local SOCKS5/HTTP ports and is exposed to the
/// routing rules as a managed SOCKS5 proxy config on 127.0.0.1:LocalPort.
/// </summary>
public class XRayTunnelConfig : XRayConfig
{
    public string Id   { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";

    public XRayTunnelConfig Clone() => (XRayTunnelConfig)MemberwiseClone();
}
