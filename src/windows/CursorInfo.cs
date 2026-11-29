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
        var other = host.Monitors.FirstOrDefault(m => m.Id != host.Selected);
        if (other != null)
        {
            int targetX = other.X + other.Width / 2;
            int targetY = other.Y + other.Height / 2;
            SetCursorPos(targetX, targetY);
            return new { parked = true, mode = "secondary", x = targetX, y = targetY };
        }

        if (monitor != null)
        {
            int targetX = monitor.X + monitor.Width - 1;
            int targetY = monitor.Y + monitor.Height / 2;
            SetCursorPos(targetX, targetY);
            return new { parked = true, mode = "edge", x = targetX, y = targetY };
        }

        return new { parked = false };
    }
}
