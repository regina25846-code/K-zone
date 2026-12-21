using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace KrisZone
{
    // «살아 있음» 기록기 (2026-12-22 신설, PND-0478).
    //
    // 배경: 밖에서 강제로 끝나면 exit.log에는 "종료 기록 없이 사라졌다"만 남고 '언제' 사라졌는지는
    // 알 수 없었다(다시 켠 시각만 남는다). 그래서 5분마다 alive.txt 한 줄을 '덮어쓴다'.
    // 다음 실행 때 ExitLogger가 이 줄을 읽어 마지막 생존 시각·가동 시간·켠 주체를 같이 남긴다.
    //
    // 지키는 것:
    //  - 파일은 늘 한 줄이다(이어 쓰지 않는다).
    //  - 타이머는 스레드풀에서 돈다. UI 스레드는 이 일을 기다리지 않는다.
    //  - 스레드풀에서 예외가 새면 앱이 통째로 죽으므로 WriteOnce는 어떤 예외도 밖으로 내보내지 않는다.
    //  - 세션을 연 인스턴스만 쓴다. 중복 실행으로 물러나는 인스턴스는 Start를 불러도 아무 일이 없다.
    internal static class AliveRecorder
    {
        /// <summary>이 실행 인자로 켜면 기록을 하지 않는다(부하 비교 시험용).</summary>
        public const string OffSwitch = "--no-alive";

        private const string Unknown = "모름";
        private static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(5);

        private static Timer? _timer;
        private static int _writing;
        private static string _hookStatus = Unknown;
        private static string? _launcher;   // 켠 주체는 실행 중에 안 바뀌므로 처음 한 번만 알아낸다

        private static string AlivePath => Path.Combine(ExitLogger.Dir, "alive.txt");

        /// <summary>기록 시작. 곧바로 한 번 쓰고, 그 뒤로 5분마다 덮어쓴다.</summary>
        public static void Start(string hookStatus, TimeSpan? interval = null)
        {
            if (!ExitLogger.IsSessionOpen || _timer != null) return;
            _hookStatus = Clean(hookStatus);
            _timer = new Timer(_ => WriteOnce(), null, TimeSpan.Zero, interval ?? DefaultInterval);
        }

        public static void Stop()
        {
            _timer?.Dispose();
            _timer = null;
        }

        /// <summary>
        /// 직전 실행(pid + 시작시각이 모두 같은 실행)의 마지막 생존 기록을 exit.log에 덧붙일 글로 돌려준다.
        /// </summary>
        public static string DescribeLast(int pid, long startTicks)
        {
            const string none = " | 마지막 생존 기록 없음";
            try
            {
                if (!File.Exists(AlivePath)) return none;
                var parts = File.ReadAllText(AlivePath).Trim().Split(" | ");
                var f = new Dictionary<string, string>();
                foreach (var part in parts)
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0) f[part[..eq]] = part[(eq + 1)..];
                }
                // 다른 실행의 기록(기록을 끄고 켠 판 등)을 직전 실행의 것으로 읽으면 안 된다.
                if (!f.TryGetValue("pid", out var p) || p != pid.ToString(CultureInfo.InvariantCulture)) return none;
                if (!f.TryGetValue("시작틱", out var t) || t != startTicks.ToString(CultureInfo.InvariantCulture)) return none;

                string Get(string key) => f.TryGetValue(key, out var v) ? v : Unknown;
                // 이 줄을 쓴 직후 새 실행이 alive.txt를 덮어쓰므로, 메모리 같은 나머지 값도 여기 옮겨 둔다.
                return $" | 마지막 생존={parts[0]} | 가동={Get("가동")} | 켠 주체={Get("켠 주체")}" +
                       $" | 메모리={Get("메모리")} | 핸들={Get("핸들")} | GDI={Get("GDI")} | USER={Get("USER")} | 훅={Get("훅")}";
            }
            catch { return none; }
        }

        // ── 쓰기 ─────────────────────────────────────────────────────────────

        private static void WriteOnce()
        {
            // 앞 번 쓰기가 아직 안 끝났으면(디스크가 멈춘 경우 등) 이번 번은 건너뛴다.
            if (Interlocked.Exchange(ref _writing, 1) == 1) return;
            try
            {
                var line = BuildLine();
                Directory.CreateDirectory(ExitLogger.Dir);
                // 임시 파일에 다 쓴 뒤 이름을 바꿔 끼운다 — 쓰는 도중에 죽어도 앞 기록이 반쪽이 안 된다.
                var tmp = AlivePath + ".tmp";
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write,
                           FileShare.Read, 4096, FileOptions.WriteThrough))
                {
                    var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                File.Move(tmp, AlivePath, overwrite: true);
            }
            catch { }
            finally { Volatile.Write(ref _writing, 0); }
        }

        private static string BuildLine()
        {
            using var self = Process.GetCurrentProcess();
            var start = self.StartTime;
            var up = DateTime.UtcNow - start.ToUniversalTime();
            if (up < TimeSpan.Zero) up = TimeSpan.Zero;   // 부팅 직후 윈도우가 시계를 맞추면 음수가 될 수 있다
            _launcher ??= Clean(Probe(DetectLauncher));

            return string.Join(" | ",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                $"pid={Environment.ProcessId}",
                $"시작={start.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}",
                $"시작틱={start.Ticks.ToString(CultureInfo.InvariantCulture)}",
                $"가동={up.Days}일 {up.Hours:00}:{up.Minutes:00}:{up.Seconds:00}",
                $"메모리={Probe(MemoryText)}",
                $"핸들={Probe(HandleText)}",
                $"GDI={Probe(() => GuiText(0))}",
                $"USER={Probe(() => GuiText(1))}",
                $"훅={_hookStatus}",
                $"켠 주체={_launcher}");
        }

        // 값 하나를 못 얻어도 나머지는 남긴다.
        private static string Probe(Func<string> read)
        {
            try { return read(); } catch { return Unknown; }
        }

        // 칸 구분 기호와 줄바꿈이 값에 섞이면 한 줄 형식이 깨진다.
        private static string Clean(string s) =>
            s.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ').Trim();

        private static string MemoryText()
        {
            var c = new PROCESS_MEMORY_COUNTERS_EX { cb = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS_EX>() };
            if (!K32GetProcessMemoryInfo(GetCurrentProcess(), ref c, c.cb)) return Unknown;
            return string.Create(CultureInfo.InvariantCulture,
                $"{c.WorkingSetSize / 1048576.0:0.0}MB(전용 {c.PrivateUsage / 1048576.0:0.0}MB)");
        }

        private static string HandleText() =>
            GetProcessHandleCount(GetCurrentProcess(), out uint n)
                ? n.ToString(CultureInfo.InvariantCulture) : Unknown;

        private static string GuiText(uint kind) =>
            GetGuiResources(GetCurrentProcess(), kind).ToString(CultureInfo.InvariantCulture);

        // ── 켠 주체 ───────────────────────────────────────────────────────────

        internal readonly record struct ProcEntry(int Pid, int ParentPid, long CreateTime, string Name);

        /// <summary>
        /// 목록에서 부모 이름을 고른다. 윈도우는 pid를 재사용하므로, 부모 pid 자리에 있는 프로세스가
        /// 나보다 늦게 시작했으면 진짜 부모가 아니라 그 번호를 물려받은 남이다.
        /// </summary>
        internal static string PickLauncher(IReadOnlyList<ProcEntry> all, int selfPid, int schedulerPid)
        {
            ProcEntry? self = null, parent = null;
            foreach (var e in all) if (e.Pid == selfPid) self = e;
            if (self == null) return Unknown;
            foreach (var e in all) if (e.Pid == self.Value.ParentPid) parent = e;
            if (self.Value.ParentPid <= 0 || parent == null || parent.Value.CreateTime > self.Value.CreateTime
                || string.IsNullOrEmpty(parent.Value.Name))
                return Unknown;
            return schedulerPid > 0 && parent.Value.Pid == schedulerPid
                ? $"{parent.Value.Name}(작업 스케줄러)"
                : parent.Value.Name;
        }

        private static string DetectLauncher() =>
            PickLauncher(SnapshotProcesses(), Environment.ProcessId, SchedulerPid());

        // Process.StartTime은 상대 프로세스를 열 권한이 있어야 한다. 작업 스케줄러처럼 SYSTEM으로 도는
        // 부모는 일반 권한에서 거부될 수 있어, 권한이 필요 없는 전체 목록 조회 한 번으로 이름·부모·시작시각을 얻는다.
        // 아래 자리 값은 64비트 SYSTEM_PROCESS_INFORMATION 기준이다(이 앱은 x64로만 빌드한다).
        private static List<ProcEntry> SnapshotProcesses()
        {
            var list = new List<ProcEntry>();
            if (IntPtr.Size != 8) return list;
            int size = 1 << 20;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQuerySystemInformation(5, buf, size, out int needed);
                    if (status == unchecked((int)0xC0000004))   // STATUS_INFO_LENGTH_MISMATCH
                    {
                        size = Math.Max(size * 2, needed + (1 << 16));
                        continue;
                    }
                    if (status != 0) return list;

                    IntPtr p = buf;
                    while (true)
                    {
                        int next = Marshal.ReadInt32(p, 0);
                        int nameBytes = (ushort)Marshal.ReadInt16(p, 56);
                        IntPtr namePtr = Marshal.ReadIntPtr(p, 64);
                        string name = namePtr == IntPtr.Zero || nameBytes == 0
                            ? "" : Marshal.PtrToStringUni(namePtr, nameBytes / 2) ?? "";
                        list.Add(new ProcEntry(
                            (int)Marshal.ReadInt64(p, 80), (int)Marshal.ReadInt64(p, 88),
                            Marshal.ReadInt64(p, 32), name));
                        if (next == 0) return list;
                        p += next;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return list;
        }

        // 작업 스케줄러 서비스가 도는 프로세스 번호. 못 얻으면 0(그때는 svchost.exe 까지만 남는다).
        private static int SchedulerPid()
        {
            IntPtr scm = IntPtr.Zero, svc = IntPtr.Zero;
            try
            {
                scm = OpenSCManager(null, null, 0x0001);          // SC_MANAGER_CONNECT
                if (scm == IntPtr.Zero) return 0;
                svc = OpenService(scm, "Schedule", 0x0004);       // SERVICE_QUERY_STATUS
                if (svc == IntPtr.Zero) return 0;
                var st = new int[9];                              // SERVICE_STATUS_PROCESS
                return QueryServiceStatusEx(svc, 0, st, st.Length * 4, out _) ? st[7] : 0;
            }
            catch { return 0; }
            finally
            {
                if (svc != IntPtr.Zero) CloseServiceHandle(svc);
                if (scm != IntPtr.Zero) CloseServiceHandle(scm);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_MEMORY_COUNTERS_EX
        {
            public uint cb;
            public uint PageFaultCount;
            public nuint PeakWorkingSetSize;
            public nuint WorkingSetSize;
            public nuint QuotaPeakPagedPoolUsage;
            public nuint QuotaPagedPoolUsage;
            public nuint QuotaPeakNonPagedPoolUsage;
            public nuint QuotaNonPagedPoolUsage;
            public nuint PagefileUsage;
            public nuint PeakPagefileUsage;
            public nuint PrivateUsage;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool K32GetProcessMemoryInfo(IntPtr h, ref PROCESS_MEMORY_COUNTERS_EX c, uint cb);
        [DllImport("kernel32.dll")] private static extern bool GetProcessHandleCount(IntPtr h, out uint count);
        [DllImport("user32.dll")] private static extern uint GetGuiResources(IntPtr h, uint flags);
        [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int cls, IntPtr buf, int len, out int needed);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenSCManagerW")] private static extern IntPtr OpenSCManager(string? machine, string? db, uint access);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "OpenServiceW")] private static extern IntPtr OpenService(IntPtr scm, string name, uint access);
        [DllImport("advapi32.dll")] private static extern bool QueryServiceStatusEx(IntPtr svc, int level, [Out] int[] buf, int size, out int needed);
        [DllImport("advapi32.dll")] private static extern bool CloseServiceHandle(IntPtr h);
    }
}
