using System;
using System.Collections.Generic;
using System.Linq;
using KrisZone.Models;
using KrisZone.Settings;

namespace KrisZone
{
    // 레이아웃 지우기 — 지우기 전에 보여줄 글과, 지우면서 모니터 배정을 비우는 일.
    internal static class LayoutRemoval
    {
        // shownName: 확인창에 보일 이름(긴 이름은 부르는 쪽에서 이미 줄여 온다).
        public static string ConfirmBody(ZoneLayout layout, string shownName)
        {
            bool restored = SettingsManager.IsRestoredOnLaunch(layout);
            string? where = UsedBy(layout);

            if (where == null)
                return restored
                    ? $"\"{shownName}\" 레이아웃을 지웁니다. 기본 레이아웃이라 다음 실행 때 다시 나타납니다."
                    : $"\"{shownName}\" 레이아웃을 지웁니다. 되돌릴 수 없습니다.";

            string head = $"\"{shownName}\" 레이아웃은 {where}에 쓰이고 있습니다.\n지우면 그 모니터 정렬이 꺼집니다.";
            return restored
                ? head + "\n기본 레이아웃이라 다음 실행 때 다시 나타나지만, 모니터에는 다시 적용해야 합니다."
                : head + " 되돌릴 수 없습니다.";
        }

        // 레이아웃을 지우고, 그것을 쓰던 모니터는 «배정 없음»으로 되돌린다.
        // 다른 레이아웃으로 자동으로 이어 주지 않는다. 배정을 남겨 두면 기본 템플릿이
        // 다음 실행 때 같은 Id 로 되살아나면서 정렬이 말없이 다시 켜진다.
        public static void Remove(ZoneLayout layout)
        {
            SettingsManager.Current.Layouts.Remove(layout);
            foreach (var cfg in SettingsManager.Current.MonitorConfigs.Where(c => c.LayoutId == layout.Id))
                cfg.LayoutId = Guid.Empty;
            SettingsManager.Save();
        }

        // "모니터 1, 2" · "지금 연결되지 않은 모니터" · 둘 다면 이어 붙인다. 안 쓰이면 null.
        private static string? UsedBy(ZoneLayout layout)
        {
            var numbers = new List<int>();
            bool detached = false;
            foreach (var cfg in SettingsManager.Current.MonitorConfigs.Where(c => c.LayoutId == layout.Id))
            {
                var monitor = MonitorManager.Monitors.Find(m => m.Id == cfg.MonitorId);
                if (monitor == null) detached = true;
                else numbers.Add(monitor.Number);
            }

            const string Detached = "지금 연결되지 않은 모니터";
            if (numbers.Count == 0) return detached ? Detached : null;
            string attached = "모니터 " + string.Join(", ", numbers.Distinct().OrderBy(n => n));
            return detached ? $"{attached}, 그리고 {Detached}" : attached;
        }
    }
}
