using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using KrisZone.Models;

namespace KrisZone.Settings
{
    internal static class SettingsManager
    {
        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "K-Zone");
        private static readonly string ConfigPath = Path.Combine(ConfigDir, "settings.json");

        public static AppSettings Current { get; private set; } = new();
        public static bool IsFirstRun { get; private set; }

        public static void Load()
        {
            try
            {
                if (File.Exists(ConfigPath))
                {
                    var json = File.ReadAllText(ConfigPath);
                    Current = JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                    IsFirstRun = false;
                    MigrateTemplates();
                }
                else
                {
                    Current = new AppSettings();
                    InitDefaultLayouts();
                    Save();
                    IsFirstRun = true;
                }
            }
            catch
            {
                Current = new AppSettings();
                InitDefaultLayouts();
                IsFirstRun = true;
            }
        }

        public static void Save()
        {
            Directory.CreateDirectory(ConfigDir);
            var json = JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }

        private static void MigrateTemplates()
        {
            // 구 템플릿 제거
            var obsolete = new[] { "2열", "3열", "2행" };
            Current.Layouts.RemoveAll(l => l.IsTemplate && obsolete.Contains(l.Name));

            // 새 템플릿 없으면 추가, 있으면 Grid 갱신
            var newDefaults = CreateRestoredTemplates();
            foreach (var fresh in newDefaults)
            {
                var existing = Current.Layouts.FirstOrDefault(x => x.IsTemplate && x.Name == fresh.Name);
                if (existing == null)
                {
                    fresh.IsTemplate = true;
                    Current.Layouts.Add(fresh);
                }
                else
                {
                    // 예전 버전에서 랜덤 Id로 저장된 템플릿을 고정 Id로 정리.
                    // 모니터 할당이 예전 Id를 참조 중이면 같이 재연결해야 끊기지 않음.
                    if (existing.Id != fresh.Id)
                    {
                        foreach (var mc in Current.MonitorConfigs.Where(c => c.LayoutId == existing.Id))
                            mc.LayoutId = fresh.Id;
                        existing.Id = fresh.Id;
                    }
                    existing.Grid  = fresh.Grid;
                    existing.Zones = fresh.Zones;
                }
            }

            // 같은 이름의 중복 템플릿 제거 (Grid 없는 것 우선 삭제)
            var duplicates = Current.Layouts
                .Where(l => l.IsTemplate)
                .GroupBy(l => l.Name)
                .Where(g => g.Count() > 1);
            foreach (var group in duplicates)
            {
                var ordered = group
                    .OrderBy(l => l.Grid?.Rows ?? 0)
                    .ThenBy(l => l.Zones?.Count ?? 0)
                    .ToList();
                var toRemove = ordered.First();
                var survivor = ordered.Last();

                // 제거되는 레이아웃을 모니터에 할당해둔 경우, 남는 레이아웃으로 재연결
                // (안 하면 MonitorConfig.LayoutId가 삭제된 Id를 가리켜 배치가 조용히 무시됨)
                foreach (var mc in Current.MonitorConfigs.Where(c => c.LayoutId == toRemove.Id))
                    mc.LayoutId = survivor.Id;

                Current.Layouts.Remove(toRemove);
            }

            RenamePriorityGrid();

            Save();
        }

        private const string PriorityGridName    = "우선순위 그리드";
        private const string PriorityGridOldName = "Priority Grid";
        private static readonly string RenameBackupPath = Path.Combine(ConfigDir, "settings.backup-1.2.5.json");

        // 1.2.5 까지 영어 이름으로 저장된 기본 템플릿을 한글 이름으로 바꾼다(Id 는 그대로).
        // ⚠ 위의 중복 정리보다 뒤에 있어야 한다. 이름이 겹치면 그 정리가 레이아웃을 지운다.
        //   같은 이유로 한글 이름이 이미 있으면 바꾸지 않는다(다음 실행 때 지워진다).
        // 여기서 난 예외를 밖으로 내보내면 Load()가 설정 전체를 기본값으로 되돌린다.
        // 이름 하나 때문에 그렇게 되면 안 되므로, 실패하면 옛 이름으로 두고 넘어간다.
        private static void RenamePriorityGrid()
        {
            try
            {
                var old = Current.Layouts.Where(l => l.IsTemplate && l.Name == PriorityGridOldName).ToList();
                if (old.Count != 1 || Current.Layouts.Any(l => l.Name == PriorityGridName)) return;

                // 이 시점의 파일은 아직 이번 실행이 손대기 전 내용이다(Save()는 맨 끝).
                if (!File.Exists(RenameBackupPath)) File.Copy(ConfigPath, RenameBackupPath);
                old[0].Name = PriorityGridName;
            }
            catch { }
        }

        // MigrateTemplates()가 되살리는 기본 템플릿 3종의 단일 출처.
        // 여기서 새로 만든 이름/구성이 곧 "지워도 다음 실행 때 다시 나타나는" 대상이 된다.
        private static ZoneLayout[] CreateRestoredTemplates() =>
            new[] { Create49Inch(), Create27InchPivot(), Create16InchZeusLab() };

        // 이 레이아웃을 지워도 다음 실행 때 MigrateTemplates()가 되살리는지 여부.
        // 판별은 이름 기준이다 — MigrateTemplates 자체가 이름으로 매칭하기 때문에,
        // 고정 Guid로 판별하면 형이 이름을 바꿔둔 템플릿을 오판한다.
        public static bool IsRestoredOnLaunch(ZoneLayout layout) =>
            layout != null && layout.IsTemplate &&
            CreateRestoredTemplates().Any(t => t.Name == layout.Name);

        private static void InitDefaultLayouts()
        {
            var defaults = new[]
            {
                CreateGridLayout(2, 2, "2x2 그리드"),
                CreateGridLayout(2, 3, "3x2 그리드"),
                CreatePriorityGrid(),
                Create49Inch(),
                Create27InchPivot(),
                Create16InchZeusLab(),
            };
            foreach (var l in defaults) l.IsTemplate = true;
            Current.Layouts.AddRange(defaults);
        }

        // 기본 템플릿은 고정 Id 사용: 매 실행마다 새 Guid를 발급하면
        // 삭제 후 재생성되거나 마이그레이션될 때마다 MonitorConfig.LayoutId 참조가 끊어짐
        private static readonly Guid Id49Inch       = new("A1B2C3D4-0001-4E5F-8A9B-000000000001");
        private static readonly Guid Id27InchPivot  = new("A1B2C3D4-0001-4E5F-8A9B-000000000002");
        private static readonly Guid Id16InchZeus   = new("A1B2C3D4-0001-4E5F-8A9B-000000000003");

        private static ZoneLayout Create49Inch()
        {
            var grid = new GridMeta
            {
                Rows = 2, Columns = 5,
                RowPercents    = new List<int> { 5007, 4993 },
                ColumnPercents = new List<int> { 3720, 3615, 993, 939, 733 },
                CellChildMap   = new List<int> { 0, 1, 2, 3, 5, 0, 1, 2, 4, 6 },
            };
            return new ZoneLayout
            {
                Id    = Id49Inch,
                Name  = "49인치",
                Type  = LayoutType.Grid,
                Grid  = grid,
                Zones = new List<ZoneRect>
                {
                    new(0.0000, 0.0000, 0.3720, 1.0000),
                    new(0.3720, 0.0000, 0.3615, 1.0000),
                    new(0.7335, 0.0000, 0.0993, 1.0000),
                    new(0.8328, 0.0000, 0.0939, 0.5007),
                    new(0.8328, 0.5007, 0.0939, 0.4993),
                    new(0.9267, 0.0000, 0.0733, 0.5007),
                    new(0.9267, 0.5007, 0.0733, 0.4993),
                }
            };
        }

        private static ZoneLayout Create27InchPivot()
        {
            var grid = new GridMeta
            {
                Rows = 3, Columns = 2,
                RowPercents    = new List<int> { 3188, 3309, 3503 },
                ColumnPercents = new List<int> { 5000, 5000 },
                CellChildMap   = new List<int> { 0, 0, 1, 2, 3, 3 },
            };
            return new ZoneLayout
            {
                Id    = Id27InchPivot,
                Name  = "27인치 피벗",
                Type  = LayoutType.Grid,
                Grid  = grid,
                Zones = new List<ZoneRect>
                {
                    new(0.0000, 0.0000, 1.0000, 0.3188),
                    new(0.0000, 0.3188, 0.5000, 0.3309),
                    new(0.5000, 0.3188, 0.5000, 0.3309),
                    new(0.0000, 0.6497, 1.0000, 0.3503),
                }
            };
        }

        private static ZoneLayout Create16InchZeusLab() => new ZoneLayout
        {
            Id   = Id16InchZeus,
            Name = "16인치 제우스랩",
            Type = LayoutType.Grid,
            Grid = new GridMeta
            {
                Rows = 1, Columns = 1,
                RowPercents    = new List<int> { 10000 },
                ColumnPercents = new List<int> { 10000 },
                CellChildMap   = new List<int> { 0 },
            },
            Zones = new System.Collections.Generic.List<ZoneRect>
            {
                new(0.0, 0.0, 1.0, 1.0),
            }
        };

        private const int M = 10000;

        private static List<int> EvenPercents(int count) =>
            Enumerable.Range(0, count)
                .Select(i => ((M * (i + 1)) / count) - ((M * i) / count))
                .ToList();

        private static ZoneLayout CreateGridLayout(int rows, int cols, string name)
        {
            var rowP = EvenPercents(rows);
            var colP = EvenPercents(cols);

            var cellMap = new List<int>(rows * cols);
            int idx = 0;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                    cellMap.Add(idx++);

            var meta = new GridMeta { Rows = rows, Columns = cols, RowPercents = rowP, ColumnPercents = colP, CellChildMap = cellMap };
            var zones = GridMetaToZoneRects(meta, rows, cols, rowP, colP, cellMap);
            return new ZoneLayout { Name = name, Type = LayoutType.Grid, Grid = meta, Zones = zones };
        }

        private static ZoneLayout CreatePriorityGrid()
        {
            // 2행 2열 CellChildMap: 왼쪽 열 전체=0, 오른쪽 위=1, 오른쪽 아래=2
            // rows=2, cols=2  cellMap=[0,1,0,2]
            var rowP = EvenPercents(2);
            var colP = new List<int> { 5000, 5000 };
            var cellMap = new List<int> { 0, 1, 0, 2 };
            var meta = new GridMeta { Rows = 2, Columns = 2, RowPercents = rowP, ColumnPercents = colP, CellChildMap = cellMap };

            // 수동 ZoneRect (left half + top-right + bottom-right)
            var zones = new List<ZoneRect>
            {
                new(0,   0,   0.5, 1.0),
                new(0.5, 0,   0.5, 0.5),
                new(0.5, 0.5, 0.5, 0.5),
            };
            return new ZoneLayout { Name = PriorityGridName, Type = LayoutType.Grid, Grid = meta, Zones = zones };
        }

        private static List<ZoneRect> GridMetaToZoneRects(GridMeta meta, int rows, int cols,
            List<int> rowP, List<int> colP, List<int> cellMap)
        {
            // PrefixSum
            var rowPfx = new List<int>(rows + 1); rowPfx.Add(0);
            int s = 0; foreach (var v in rowP) { s += v; rowPfx.Add(s); }
            var colPfx = new List<int>(cols + 1); colPfx.Add(0);
            s = 0; foreach (var v in colP) { s += v; colPfx.Add(s); }

            int zoneCount = cellMap.Max() + 1;
            var zoneLeft   = Enumerable.Repeat(int.MaxValue, zoneCount).ToList();
            var zoneRight  = Enumerable.Repeat(0, zoneCount).ToList();
            var zoneTop    = Enumerable.Repeat(int.MaxValue, zoneCount).ToList();
            var zoneBottom = Enumerable.Repeat(0, zoneCount).ToList();

            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    int zi = cellMap[r * cols + c];
                    zoneLeft[zi]   = Math.Min(zoneLeft[zi],   colPfx[c]);
                    zoneRight[zi]  = Math.Max(zoneRight[zi],  colPfx[c + 1]);
                    zoneTop[zi]    = Math.Min(zoneTop[zi],    rowPfx[r]);
                    zoneBottom[zi] = Math.Max(zoneBottom[zi], rowPfx[r + 1]);
                }

            return Enumerable.Range(0, zoneCount).Select(zi =>
                new ZoneRect(zoneLeft[zi] / (double)M, zoneTop[zi] / (double)M,
                    (zoneRight[zi]  - zoneLeft[zi])  / (double)M,
                    (zoneBottom[zi] - zoneTop[zi])   / (double)M)).ToList();
        }
    }
}
