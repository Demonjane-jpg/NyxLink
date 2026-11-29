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

    private static string EdgeSmoothFixMarkerPath() => HostConfig.FilePath("edge-smooth-drm-fix.txt");

    public static bool IsEdgeHardwareAccelerationEnabled(string? localStatePath = null)
    {
        if (localStatePath == null)
        {
            try
            {
                if (File.Exists(EdgeSmoothFixMarkerPath()) && File.ReadAllText(EdgeSmoothFixMarkerPath()).Trim() == "active")
                {
                    return false;
                }
            }
            catch { }
        }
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

        if (restartBrowser)
        {
            // Keep GPU hardware acceleration ON in Local State so 4K60 YouTube never lags on CPU,
            // and use ANGLE OpenGL + disable protected DirectComposition video overlays on launch so
            // Netflix/Disney+/Hulu/Discord never go black.
            SetHardwareAccelerationInLocalState(path, enabled: true);
            try
            {
                Directory.CreateDirectory(HostConfig.Data);
                File.WriteAllText(EdgeSmoothFixMarkerPath(), enabled ? "off" : "active");
            }
            catch { }

            var edgeExe = FindEdgeExecutable();
            if (edgeExe != null)
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = edgeExe,
                    UseShellExecute = false
                };
                if (!enabled)
                {
                    startInfo.ArgumentList.Add("--use-angle=gl");
                    startInfo.ArgumentList.Add("--disable-direct-composition-video-overlays");
                    startInfo.ArgumentList.Add("--disable-features=HardwareSecureDecryption,HardwareSecureDecryptionExperiment");
                }
                startInfo.ArgumentList.Add("--restore-last-session");
                if (!string.IsNullOrWhiteSpace(openUrl))
                {
                    startInfo.ArgumentList.Add(openUrl);
                }
                Process.Start(startInfo);
                restarted = true;
            }
        }
        else
        {
            SetHardwareAccelerationInLocalState(path, enabled);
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

    // ---- Additional Browsers (Chrome, Brave, Opera, Opera GX, Vivaldi, Firefox) ----
    // Kept strictly separate from the Edge implementation above so Edge behavior is never altered.

    public sealed record BrowserTarget(string Id, string Name, string ProcessName, string[] ExeCandidates, string LocalStatePath, bool IsFirefox = false);

    private static BrowserTarget[] OtherBrowserCatalog()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

        return
        [
            new BrowserTarget(
                "chrome", "Google Chrome", "chrome",
                [
                    Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                    Path.Combine(local, @"Google\Chrome\Application\chrome.exe")
                ],
                Path.Combine(local, @"Google\Chrome\User Data\Local State")
            ),
            new BrowserTarget(
                "brave", "Brave", "brave",
                [
                    Path.Combine(pf, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                    Path.Combine(pf86, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                    Path.Combine(local, @"BraveSoftware\Brave-Browser\Application\brave.exe")
                ],
                Path.Combine(local, @"BraveSoftware\Brave-Browser\User Data\Local State")
            ),
            new BrowserTarget(
                "opera", "Opera", "opera",
                [
                    Path.Combine(local, @"Programs\Opera\opera.exe"),
                    Path.Combine(pf, @"Opera\opera.exe")
                ],
                Path.Combine(roaming, @"Opera Software\Opera Stable\Local State")
            ),
            new BrowserTarget(
                "operagx", "Opera GX", "opera",
                [
                    Path.Combine(local, @"Programs\Opera GX\opera.exe"),
                    Path.Combine(pf, @"Opera GX\opera.exe")
                ],
                Path.Combine(roaming, @"Opera Software\Opera GX Stable\Local State")
            ),
            new BrowserTarget(
                "vivaldi", "Vivaldi", "vivaldi",
                [
                    Path.Combine(local, @"Vivaldi\Application\vivaldi.exe"),
                    Path.Combine(pf, @"Vivaldi\Application\vivaldi.exe")
                ],
                Path.Combine(local, @"Vivaldi\User Data\Local State")
            ),
            new BrowserTarget(
                "firefox", "Mozilla Firefox", "firefox",
                [
                    Path.Combine(pf, @"Mozilla Firefox\firefox.exe"),
                    Path.Combine(pf86, @"Mozilla Firefox\firefox.exe")
                ],
                Path.Combine(roaming, @"Mozilla\Firefox\Profiles"),
                IsFirefox: true
            )
        ];
    }

    public static List<BrowserTarget> GetOtherInstalledBrowsers()
    {
        var result = new List<BrowserTarget>();
        foreach (var b in OtherBrowserCatalog())
        {
            if (b.ExeCandidates.Any(File.Exists) || (b.IsFirefox ? Directory.Exists(b.LocalStatePath) : File.Exists(b.LocalStatePath)))
            {
                result.Add(b);
            }
        }
        return result;
    }

    public static bool IsFirefoxHardwareAccelerationEnabled(string profilesRoot)
    {
        if (!Directory.Exists(profilesRoot)) return true;
        try
        {
            var profiles = Directory.GetDirectories(profilesRoot);
            if (profiles.Length == 0) return true;
            foreach (var dir in profiles)
            {
                var userJs = Path.Combine(dir, "user.js");
                if (File.Exists(userJs))
                {
                    var text = File.ReadAllText(userJs);
                    if (text.Contains("user_pref(\"layers.acceleration.disabled\", true);", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
            }
            return true;
        }
        catch
        {
            return true;
        }
    }

    public static bool SetFirefoxHardwareAccelerationInProfiles(string profilesRoot, bool enabled)
    {
        if (!Directory.Exists(profilesRoot)) return false;
        var updatedAny = false;
        const string markerStart = "// NyxLink Hardware Acceleration Setting";
        var prefLine = enabled
            ? "user_pref(\"layers.acceleration.disabled\", false);"
            : "user_pref(\"layers.acceleration.disabled\", true);";

        foreach (var dir in Directory.GetDirectories(profilesRoot))
        {
            var userJs = Path.Combine(dir, "user.js");
            var lines = File.Exists(userJs) ? File.ReadAllLines(userJs).ToList() : new List<string>();
            lines.RemoveAll(l => l.Contains("layers.acceleration.disabled", StringComparison.OrdinalIgnoreCase) || l.Trim() == markerStart);
            lines.Add(markerStart);
            lines.Add(prefLine);
            File.WriteAllLines(userJs, lines);
            updatedAny = true;
        }
        return updatedAny;
    }

    public static bool IsBrowserHardwareAccelerationEnabled(BrowserTarget browser)
    {
        return browser.IsFirefox
            ? IsFirefoxHardwareAccelerationEnabled(browser.LocalStatePath)
            : IsEdgeHardwareAccelerationEnabled(browser.LocalStatePath);
    }

    public static object[] GetOtherBrowsersStatus()
    {
        return GetOtherInstalledBrowsers().Select(b => (object)new
        {
            id = b.Id,
            name = b.Name,
            hwAccelEnabled = IsBrowserHardwareAccelerationEnabled(b),
            running = Process.GetProcessesByName(b.ProcessName).Length > 0
        }).ToArray();
    }

    public static object SetBrowserHardwareAcceleration(string browserId, bool enabled, bool restartBrowser = true)
    {
        var target = OtherBrowserCatalog().FirstOrDefault(b => b.Id.Equals(browserId, StringComparison.OrdinalIgnoreCase));
        if (target == null) return new { success = false, error = "Unsupported browser: " + browserId };

        var wasRunning = Process.GetProcessesByName(target.ProcessName).Length > 0;
        var shouldRestart = restartBrowser && wasRunning;

        if (wasRunning)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(target.ProcessName))
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                }

                var deadline = Environment.TickCount64 + 2500;
                while (Environment.TickCount64 < deadline)
                {
                    if (Process.GetProcessesByName(target.ProcessName).Length == 0) break;
                    Thread.Sleep(150);
                }

                foreach (var p in Process.GetProcessesByName(target.ProcessName))
                {
                    try { p.Kill(entireProcessTree: true); } catch { }
                }

                Thread.Sleep(350);
            }
            catch { }
        }

        if (target.IsFirefox)
        {
            SetFirefoxHardwareAccelerationInProfiles(target.LocalStatePath, enabled);
        }
        else
        {
            // Keep GPU acceleration ON so YouTube stays smooth, and apply OpenGL ANGLE + disable protected overlays on restart
            SetHardwareAccelerationInLocalState(target.LocalStatePath, restartBrowser ? true : enabled);
        }

        var restarted = false;
        if (shouldRestart)
        {
            var exe = target.ExeCandidates.FirstOrDefault(File.Exists);
            if (exe != null)
            {
                var startInfo = new ProcessStartInfo { FileName = exe, UseShellExecute = false };
                if (!target.IsFirefox)
                {
                    if (!enabled)
                    {
                        startInfo.ArgumentList.Add("--use-angle=gl");
                        startInfo.ArgumentList.Add("--disable-direct-composition-video-overlays");
                        startInfo.ArgumentList.Add("--disable-features=HardwareSecureDecryption,HardwareSecureDecryptionExperiment");
                    }
                    startInfo.ArgumentList.Add("--restore-last-session");
                }
                Process.Start(startInfo);
                restarted = true;
            }
        }

        return new
        {
            success = true,
            id = target.Id,
            name = target.Name,
            hwAccelEnabled = enabled,
            restarted
        };
    }

    public static object SetAllOtherBrowsersHardwareAcceleration(bool enabled, bool restartRunningOnly = true)
    {
        var installed = GetOtherInstalledBrowsers();
        var updatedNames = new List<string>();
        foreach (var b in installed)
        {
            SetBrowserHardwareAcceleration(b.Id, enabled, restartBrowser: restartRunningOnly);
            updatedNames.Add(b.Name);
        }
        return new
        {
            success = true,
            hwAccelEnabled = enabled,
            updated = updatedNames.ToArray()
        };
    }
}
