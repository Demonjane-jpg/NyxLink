using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BedMirror;

public static class CinemaMode
{
    private static readonly string[] BrowserCandidates =
    [
        // Prefer Microsoft Edge (Bing) since user mainly uses Bing / Edge
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
        // Chrome fallback
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Google\Chrome\Application\chrome.exe"),
        // Brave fallback
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"BraveSoftware\Brave-Browser\Application\brave.exe")
    ];

    public static string? FindBrowserExecutable()
    {
        foreach (var path in BrowserCandidates)
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public static string? FindEdgeExecutable()
    {
        foreach (var path in BrowserCandidates)
        {
            if (path.Contains("msedge.exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path)) return path;
        }
        return null;
    }

    public static string GetEdgeLocalStatePath()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\User Data\Local State");
    }

    public static bool IsEdgeHardwareAccelerationEnabled(string? localStatePath = null)
    {
        var path = localStatePath ?? GetEdgeLocalStatePath();
        if (!File.Exists(path)) return true;
        try
        {
            var raw = File.ReadAllText(path);
            var root = JsonNode.Parse(raw)?.AsObject();
            if (root == null) return true;
            if (root["hardware_acceleration_mode"] is JsonObject hw && hw["enabled"] is JsonValue val && val.TryGetValue<bool>(out var enabled))
            {
                return enabled;
            }
            return true;
        }
        catch
        {
            return true;
        }
    }

    public static bool SetHardwareAccelerationInLocalState(string localStatePath, bool enabled)
    {
        var dir = Path.GetDirectoryName(localStatePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        JsonObject root;
        if (File.Exists(localStatePath))
        {
            try
            {
                root = JsonNode.Parse(File.ReadAllText(localStatePath))?.AsObject() ?? new JsonObject();
            }
            catch
            {
                root = new JsonObject();
            }
        }
        else
        {
            root = new JsonObject();
        }

        if (root["hardware_acceleration_mode"] is not JsonObject hw)
        {
            hw = new JsonObject();
            root["hardware_acceleration_mode"] = hw;
        }
        hw["enabled"] = enabled;
        root["hardware_acceleration_mode_previous"] = enabled;

        var tempPath = localStatePath + ".nyxlink.tmp";
        File.WriteAllText(tempPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        File.Move(tempPath, localStatePath, overwrite: true);
        return true;
    }

    public static object SetEdgeHardwareAcceleration(bool enabled, bool restartBrowser = true, string? localStatePath = null, string? openUrl = null)
    {
        var path = localStatePath ?? GetEdgeLocalStatePath();
        var restarted = false;

        if (restartBrowser)
        {
            try
            {
                var procs = Process.GetProcessesByName("msedge");
                foreach (var p in procs)
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                }

                var deadline = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < deadline)
                {
                    if (Process.GetProcessesByName("msedge").Length == 0) break;
                    Thread.Sleep(150);
                }

                // Terminate any remaining Edge background/Startup Boost processes so Local State is not overwritten
                foreach (var p in Process.GetProcessesByName("msedge"))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                }

                Thread.Sleep(350);
            }
            catch { }
        }

        SetHardwareAccelerationInLocalState(path, enabled);

        if (restartBrowser)
        {
            var edgeExe = FindEdgeExecutable();
            if (edgeExe != null)
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = edgeExe,
                    UseShellExecute = false
                };
                startInfo.ArgumentList.Add("--restore-last-session");
                if (!string.IsNullOrWhiteSpace(openUrl))
                {
                    startInfo.ArgumentList.Add(openUrl);
                }
                Process.Start(startInfo);
                restarted = true;
            }
        }

        return new
        {
            success = true,
            edgeHwAccelEnabled = enabled,
            restarted
        };
    }

    public static string GetCinemaProfileDirectory()
    {
        return Path.Combine(HostConfig.Data, "CinemaProfile");
    }

    public static void EnsureCinemaProfileConfigured()
    {
        var profileDir = GetCinemaProfileDirectory();
        Directory.CreateDirectory(profileDir);

        var localStatePath = Path.Combine(profileDir, "Local State");
        SetHardwareAccelerationInLocalState(localStatePath, enabled: false);
    }

    public static string ResolveUrl(string? serviceOrUrl)
    {
        if (string.IsNullOrWhiteSpace(serviceOrUrl)) return "https://www.bing.com";
        var trimmed = serviceOrUrl.Trim();
        return trimmed.ToLowerInvariant() switch
        {
            "netflix" => "https://www.netflix.com",
            "disney" or "disneyplus" or "disney+" => "https://www.disneyplus.com",
            "crunchyroll" => "https://www.crunchyroll.com",
            "bing" => "https://www.bing.com",
            "youtube" => "https://www.youtube.com",
            "hulu" => "https://www.hulu.com",
            "prime" or "primevideo" or "amazon" => "https://www.amazon.com/gp/video/storefront",
            _ => trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? trimmed
                : "https://www.bing.com/search?q=" + Uri.EscapeDataString(trimmed)
        };
    }

    public static Process? Launch(string? serviceOrUrl)
    {
        var edgeExe = FindEdgeExecutable();
        var targetUrl = ResolveUrl(serviceOrUrl);

        // Prefer the user's real preinstalled Microsoft Edge profile (keeps dark mode, bookmarks, and logins)
        if (edgeExe != null)
        {
            if (IsEdgeHardwareAccelerationEnabled())
            {
                // Disable graphics acceleration in real Edge and restart with existing tabs + targetUrl
                SetEdgeHardwareAcceleration(enabled: false, restartBrowser: true, openUrl: targetUrl);
                return Process.GetProcessesByName("msedge").FirstOrDefault();
            }

            var edgeStart = new ProcessStartInfo
            {
                FileName = edgeExe,
                UseShellExecute = false
            };
            edgeStart.ArgumentList.Add(targetUrl);
            return Process.Start(edgeStart);
        }

        // Fallback for non-Edge browsers
        var browser = FindBrowserExecutable();
        if (browser == null) return null;

        var startInfo = new ProcessStartInfo
        {
            FileName = browser,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(targetUrl);
        return Process.Start(startInfo);
    }

    public static object GuideInfo()
    {
        var browser = FindBrowserExecutable();
        var browserName = browser != null && browser.Contains("msedge", StringComparison.OrdinalIgnoreCase)
            ? "Microsoft Edge (Bing)"
            : (browser != null && browser.Contains("chrome", StringComparison.OrdinalIgnoreCase) ? "Google Chrome" : "Web Browser");

        return new
        {
            browser = browserName,
            edgeInstructions = new[]
            {
                "1. In Microsoft Edge, click '...' (top right) → Settings (or enter edge://settings/system)",
                "2. Click 'System and performance' on the left menu",
                "3. Under 'System', turn OFF 'Use graphics acceleration when available'",
                "4. Click 'Restart' to apply"
            },
            chromeInstructions = new[]
            {
                "1. In Chrome, click '...' → Settings → System (or enter chrome://settings/system)",
                "2. Turn OFF 'Use graphics acceleration when available'",
                "3. Click 'Relaunch' to apply"
            },
            explanation = "Windows hardware DRM automatically blacks out video overlays when hardware-accelerated video decode is enabled. Turning it off allows direct desktop capture with full audio and video."
        };
    }
}
