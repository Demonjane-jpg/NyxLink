using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;

namespace BedMirror;

public sealed record UpdateInfo(string Version, string DownloadUrl, string ReleaseUrl, string Notes);

public static class UpdateChecker
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/Demonjane-jpg/NyxLink/releases/latest";

    public static string CurrentVersion
    {
        get
        {
            var ver = Assembly.GetExecutingAssembly().GetName().Version;
            return ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "0.1.7";
        }
    }

    public static bool IsNewerVersion(string? latestTag, string? currentVersion)
    {
        if (string.IsNullOrWhiteSpace(latestTag) || string.IsNullOrWhiteSpace(currentVersion)) return false;
        var latestClean = NormalizeVersion(latestTag);
        var currentClean = NormalizeVersion(currentVersion);
        if (Version.TryParse(latestClean, out var latestVer) && Version.TryParse(currentClean, out var currentVer))
        {
            return latestVer > currentVer;
        }
        return false;
    }

    private static string NormalizeVersion(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V')) s = s[1..];
        var dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        var parts = s.Split('.');
        if (parts.Length == 1) return parts[0] + ".0.0";
        if (parts.Length == 2) return parts[0] + "." + parts[1] + ".0";
        return $"{parts[0]}.{parts[1]}.{parts[2]}";
    }

    public static async Task<UpdateInfo?> CheckForUpdateAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NyxLink-Windows/" + CurrentVersion);
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            var json = await http.GetStringAsync(LatestReleaseApiUrl, cancellationToken);
            var root = JsonNode.Parse(json)?.AsObject();
            if (root == null) return null;

            var tag = root["tag_name"]?.GetValue<string>() ?? "";
            if (!IsNewerVersion(tag, CurrentVersion)) return null;

            var releaseUrl = root["html_url"]?.GetValue<string>() ?? "https://github.com/Demonjane-jpg/NyxLink/releases/latest";
            var notes = root["body"]?.GetValue<string>() ?? "";
            var downloadUrl = releaseUrl;

            if (root["assets"] is JsonArray assets)
            {
                foreach (var item in assets)
                {
                    var name = item?["name"]?.GetValue<string>() ?? "";
                    var url = item?["browser_download_url"]?.GetValue<string>() ?? "";
                    if (name.Equals("NyxLink-Windows.zip", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(url))
                    {
                        downloadUrl = url;
                        break;
                    }
                }
            }

            return new UpdateInfo(tag, downloadUrl, releaseUrl, notes);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> DownloadUpdateAsync(UpdateInfo info, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!info.DownloadUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true });
            return null;
        }

        var downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        Directory.CreateDirectory(downloadsDir);
        var safeTag = string.Concat(info.Version.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-'));
        var targetPath = Path.Combine(downloadsDir, $"NyxLink-Windows-{safeTag}.zip");
        var tempPath = targetPath + ".downloading";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NyxLink-Windows/" + CurrentVersion);
        using var response = await http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var local = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long downloaded = 0;
            int read;
            int lastPercent = -1;
            while ((read = await remote.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                if (totalBytes > 0)
                {
                    var pct = (int)(downloaded * 100 / totalBytes);
                    if (pct != lastPercent)
                    {
                        lastPercent = pct;
                        progress?.Report(pct);
                    }
                }
            }
        }

        File.Move(tempPath, targetPath, overwrite: true);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{targetPath}\"") { UseShellExecute = true });
        }
        catch { }

        return targetPath;
    }

    public static async Task<bool> DownloadAndApplyInPlaceAsync(UpdateInfo info, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!info.DownloadUrl.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(info.ReleaseUrl) { UseShellExecute = true });
            return false;
        }

        var installDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var exePath = Environment.ProcessPath ?? Path.Combine(installDir, "NyxLink-Windows.exe");
        var zipPath = Path.Combine(Path.GetTempPath(), $"NyxLink-Update-{Guid.NewGuid():N}.zip");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NyxLink-Windows/" + CurrentVersion);
        using var response = await http.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? -1L;
        await using (var remote = await response.Content.ReadAsStreamAsync(cancellationToken))
        await using (var local = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            var buffer = new byte[81920];
            long downloaded = 0;
            int read;
            int lastPercent = -1;
            while ((read = await remote.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await local.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                downloaded += read;
                if (totalBytes > 0)
                {
                    var pct = (int)(downloaded * 100 / totalBytes);
                    if (pct != lastPercent)
                    {
                        lastPercent = pct;
                        progress?.Report(pct);
                    }
                }
            }
        }

        var psScriptPath = Path.Combine(Path.GetTempPath(), $"nyxlink-apply-{Guid.NewGuid():N}.ps1");
        var script = $$"""
            $ErrorActionPreference = 'SilentlyContinue'
            $pidToWait = {{Environment.ProcessId}}
            for ($i = 0; $i -lt 40; $i++) {
                if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 250
            }
            Get-Process -Name 'NyxLink-Windows','sunshine' -ErrorAction SilentlyContinue | Stop-Process -Force
            Start-Sleep -Milliseconds 500
            Expand-Archive -LiteralPath '{{zipPath.Replace("'", "''")}}' -DestinationPath '{{installDir.Replace("'", "''")}}' -Force
            Remove-Item -LiteralPath '{{zipPath.Replace("'", "''")}}' -Force
            Start-Process -FilePath '{{exePath.Replace("'", "''")}}' -WorkingDirectory '{{installDir.Replace("'", "''")}}'
            Remove-Item -LiteralPath $MyInvocation.MyCommand.Path -Force
            """;
        File.WriteAllText(psScriptPath, script);

        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{psScriptPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
        return true;
    }
}
