using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;

namespace BedMirror;

public sealed record OpenWindowInfo(long Hwnd, string Title, string ProcessName);

public static class SystemTools
{
    private const int SW_RESTORE = 9;
    private const int MAX_CLIPBOARD_LENGTH = 262144;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("powrprof.dll", SetLastError = true)] static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public static string GetMacAddressForIp(string? ipText)
    {
        try
        {
            IPAddress? target = null;
            if (!string.IsNullOrWhiteSpace(ipText)) IPAddress.TryParse(ipText.Trim(), out target);

            NetworkInterface? fallback = null;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                var macBytes = nic.GetPhysicalAddress().GetAddressBytes();
                if (macBytes.Length != 6) continue;
                fallback ??= nic;
                if (target != null && nic.GetIPProperties().UnicastAddresses.Any(u => u.Address.Equals(target)))
                {
                    return FormatMac(macBytes);
                }
            }
            return fallback != null ? FormatMac(fallback.GetPhysicalAddress().GetAddressBytes()) : "";
        }
        catch (Exception ex)
        {
            Diagnostics.Log("GetMacAddressForIp: " + ex.Message);
            return "";
        }
    }

    public static string FormatMac(byte[] bytes)
    {
        if (bytes == null || bytes.Length != 6) return "";
        return string.Join(":", bytes.Select(b => b.ToString("X2")));
    }

    public static object ExecutePowerAction(string? action)
    {
        var normalized = (action ?? "").Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "lock":
                AudioControl.Command("lock");
                return new { success = true, action = "lock" };
            case "sleep":
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400);
                    try { SetSuspendState(false, false, false); }
                    catch (Exception ex) { Diagnostics.Log("Sleep failed: " + ex.Message); }
                });
                return new { success = true, action = "sleep" };
            case "shutdown":
                _ = Task.Run(async () =>
                {
                    await Task.Delay(400);
                    try
                    {
                        Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 3")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                    }
                    catch (Exception ex) { Diagnostics.Log("Shutdown failed: " + ex.Message); }
                });
                return new { success = true, action = "shutdown" };
            default:
                throw new ArgumentException("Unsupported power action: " + action);
        }
    }

    public static string GetClipboardText()
    {
        string result = "";
        RunOnStaThread(() =>
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText() ?? "";
                result = text.Length > MAX_CLIPBOARD_LENGTH ? text[..MAX_CLIPBOARD_LENGTH] : text;
            }
        });
        return result;
    }

    public static void SetClipboardText(string text)
    {
        var safe = text ?? "";
        if (safe.Length > MAX_CLIPBOARD_LENGTH) safe = safe[..MAX_CLIPBOARD_LENGTH];
        RunOnStaThread(() =>
        {
            if (safe.Length == 0) Clipboard.Clear();
            else Clipboard.SetText(safe);
        });
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(2000);
        if (error != null) Diagnostics.Log("Clipboard STA error: " + error.Message);
    }

    public static List<OpenWindowInfo> ListOpenWindows()
    {
        var results = new List<OpenWindowInfo>();
        var currentPid = (uint)Environment.ProcessId;

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            int len = GetWindowTextLength(hWnd);
            if (len <= 0) return true;

            var sb = new StringBuilder(len + 1);
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrEmpty(title)) return true;
            if (title.Equals("Program Manager", StringComparison.OrdinalIgnoreCase)) return true;

            GetWindowThreadProcessId(hWnd, out var pid);
            if (pid == 0 || pid == currentPid) return true;

            string procName = "";
            try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }
            if (procName.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
                procName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) && title.Length < 2)
            {
                return true;
            }

            results.Add(new OpenWindowInfo(hWnd.ToInt64(), title, procName));
            return results.Count < 40;
        }, IntPtr.Zero);

        return results;
    }

    public static bool FocusWindow(long hwndValue)
    {
        if (hwndValue == 0) return false;
        var hWnd = new IntPtr(hwndValue);
        if (IsIconic(hWnd)) ShowWindow(hWnd, SW_RESTORE);
        BringWindowToTop(hWnd);
        return SetForegroundWindow(hWnd);
    }
}
