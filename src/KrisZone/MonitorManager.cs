using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using KrisZone.Models;

namespace KrisZone
{
    public class MonitorInfo
    {
        public IntPtr Handle { get; set; }
        public string Id { get; set; } = "";
        public int Number { get; set; }   // 화면에 보이는 번호(1부터) — Refresh()가 매긴다
        public string DisplayName { get; set; } = "";
        public System.Windows.Rect Bounds { get; set; }   // logical px
        public System.Windows.Rect WorkArea { get; set; }
        public double ScaleFactor { get; set; } = 1.0;
    }

    public static class MonitorManager
    {
        public static List<MonitorInfo> Monitors { get; private set; } = new();

        public static void Refresh()
        {
            _found.Clear();
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, Callback, IntPtr.Zero);

            // 번호는 여기서 한 번만 매긴다: 왼쪽→오른쪽, 왼쪽 끝이 같으면 위→아래.
            // 윈도우가 알려주는 순서는 화면 배치와 무관해서 그대로 쓰면 안 된다.
            // 정렬은 실제 픽셀 위치로 한다 — Bounds 는 배율로 나눈 값이라 배율이 다른
            // 모니터가 섞이면 오른쪽 모니터의 X 가 더 작게 나올 수 있다.
            Monitors.Clear();
            foreach (var (_, _, title, info) in _found.OrderBy(f => f.Left).ThenBy(f => f.Top))
            {
                info.Number = Monitors.Count + 1;
                info.DisplayName = $"모니터 {info.Number}  {title}";
                Monitors.Add(info);
            }
        }

        private static readonly List<(int Left, int Top, string Title, MonitorInfo Info)> _found = new();

        private static bool Callback(IntPtr hMonitor, IntPtr hdc, ref NativeMethods.RECT rect, IntPtr data)
        {
            var mi = new NativeMethods.MONITORINFOEX { cbSize = (uint)Marshal.SizeOf<NativeMethods.MONITORINFOEX>() };
            if (NativeMethods.GetMonitorInfo(hMonitor, ref mi))
            {
                GetDpiForMonitor(hMonitor, 0, out uint dpiX, out _);
                double scale = dpiX > 0 ? dpiX / 96.0 : 1.0;

                var r = mi.rcMonitor;
                var w = mi.rcWork;
                int physW = r.Right - r.Left;
                int physH = r.Bottom - r.Top;
                string modelName = GetMonitorModel(mi.szDevice);
                string title = string.IsNullOrEmpty(modelName)
                    ? $"({physW}×{physH})"
                    : $"{modelName}  ({physW}×{physH})";

                _found.Add((r.Left, r.Top, title, new MonitorInfo
                {
                    Handle = hMonitor,
                    Id = mi.szDevice,
                    Bounds = new System.Windows.Rect(r.Left / scale, r.Top / scale, physW / scale, physH / scale),
                    WorkArea = new System.Windows.Rect(w.Left / scale, w.Top / scale, (w.Right - w.Left) / scale, (w.Bottom - w.Top) / scale),
                    ScaleFactor = scale
                }));
            }
            return true;
        }

        public static MonitorInfo? GetMonitorFromPoint(int x, int y)
        {
            var pt = new NativeMethods.POINT { X = x, Y = y };
            var hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
            return Monitors.Find(m => m.Handle == hMon);
        }

        public static MonitorInfo? GetMonitorFromWindow(IntPtr hwnd)
        {
            var hMon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            return Monitors.Find(m => m.Handle == hMon);
        }

        private static string GetMonitorModel(string deviceName)
        {
            try
            {
                var dd = new NativeMethods.DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
                if (NativeMethods.EnumDisplayDevices(deviceName, 0, ref dd, 0))
                    return dd.DeviceString.Trim();
            }
            catch { }
            return "";
        }

        [DllImport("Shcore.dll")] private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);
    }
}
