using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProxyBridge.GUI.Services;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(XRayConfig))]
[JsonSerializable(typeof(XRayTunnelConfig))]
[JsonSerializable(typeof(List<XRayTunnelConfig>))]
internal partial class AppSettingsContext : JsonSerializerContext
{
}

public class SettingsService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ProxyBridgeXRay",
        "settings.json");

    public AppSettings LoadSettings()
    {
        var json = AtomicFileHelper.SafeReadFile(SettingsPath);
        if (json == null)
        {
            return new AppSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize(json, AppSettingsContext.Default.AppSettings);
            return settings ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, AppSettingsContext.Default.AppSettings);
        AtomicFileHelper.AtomicWrite(SettingsPath, json);
    }

    public void SetStartupWithWindows(bool enable)
    {
        const string taskName = "ProxyBridgeXRay";

        try
        {
            var exePath = Environment.ProcessPath;
            if (exePath == null) return;

            if (enable)
            {
                // Adding in registy in  Software\Microsoft\Windows\CurrentVersion\Run is not possible or bad idea
                // app need admin permisison to run with registy not posible or uac at startup whicih is bad idea
                // Possible solution - Windows Service - Have no experience developing serice and its too much work for simple startup load
                // Solution 2 - Task schedule - implemented
                var arguments = $"/Create /F /TN \"{taskName}\" /TR \"\\\"{exePath}\\\" --minimized\" /SC ONLOGON /RL HIGHEST";

                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var process = System.Diagnostics.Process.Start(startInfo);
                process?.WaitForExit();
            }
            else
            {
                var arguments = $"/Delete /F /TN \"{taskName}\"";

                var startInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var process = System.Diagnostics.Process.Start(startInfo);
                process?.WaitForExit();
            }
        }
        catch
        {
        }
    }

    public bool IsStartupEnabled()
    {
        const string taskName = "ProxyBridgeXRay";

        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = $"/Query /TN \"{taskName}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using var process = System.Diagnostics.Process.Start(startInfo);
            if (process == null) return false;

            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

public class AppSettings
{
    public bool StartWithWindows { get; set; } = false;
    public string ActiveProfileName { get; set; } = ProfileManager.DefaultProfileName;

    // XRay VLESS+Reality tunnels — global, profile-independent.
    public List<XRayTunnelConfig> XRayTunnels { get; set; } = new();

    // One xray binary for all tunnels.
    public string XRayPath { get; set; } = "";

    // Pre-4.2 single tunnel. Read once for migration, then written on every
    // save as a mirror of the first tunnel so a rollback to 4.1.x keeps working.
    public XRayConfig? XRay { get; set; }
}