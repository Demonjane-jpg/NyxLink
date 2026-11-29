using System.Runtime.InteropServices;

namespace BedMirror;

public static class CursorInfo
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int x,y; }
    [DllImport("user32.dll")] static extern bool GetPhysicalCursorPos(out POINT point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

    public static object Read(SunshineHost host)
    {
        var monitor=host.Monitors.FirstOrDefault(m=>m.Id==host.Selected);
        if(monitor==null||!GetPhysicalCursorPos(out var point))throw new InvalidOperationException("Cursor location unavailable.");
        double x=(double)(point.x-monitor.X)/monitor.Width,y=(double)(point.y-monitor.Y)/monitor.Height;
        return new { x,y,onMonitor=x>=0&&y>=0&&x<1&&y<1 };
    }

    public static object Park(SunshineHost host)
    {
        var monitor = host.Monitors.FirstOrDefault(m => m.Id == host.Selected);
        if (monitor != null)
        {
            // Move cursor to a neutral spot inside the active monitor (center-middle, clear of top/bottom player bars).
            // Staying inside the player window avoids WM_MOUSELEAVE, which on Disney+/Hulu leaves the TV-MA badge and dim scrim stuck.
            int targetX = monitor.X + monitor.Width / 2;
            int targetY = monitor.Y + (int)(monitor.Height * 0.45);
            SetCursorPos(targetX, targetY);
            return new { parked = true, mode = "neutral", x = targetX, y = targetY };
        }

        return new { parked = false };
    }
}
