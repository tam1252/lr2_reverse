using System;
using System.Runtime.InteropServices;

namespace LR2HelperG {

    // ──────────────────────────────────────────────────
    // ゲージタイプ定義
    // ──────────────────────────────────────────────────
    internal enum GaugeType {
        Easy   = 0,
        Normal = 1,
        Hard   = 2,
        ExHard = 3,
        Type4  = 4,
        Type5  = 5,
    }

    // ──────────────────────────────────────────────────
    // ゲージグラフデータ
    // ──────────────────────────────────────────────────
    internal sealed class GaugeGraphData {
        /// <summary>graphs[gauge_type][0..999] — 記録なし = 空配列</summary>
        public int[][] Graphs { get; }

        /// <summary>データが存在するゲージ種別の最初のもの</summary>
        public GaugeType? PrimaryType { get; }

        public GaugeGraphData(int[][] graphs) {
            Graphs = graphs;
            for (int t = 0; t < graphs.Length; t++) {
                if (graphs[t].Length > 0) {
                    PrimaryType = (GaugeType)t;
                    break;
                }
            }
        }

        public static readonly GaugeGraphData Empty =
            new GaugeGraphData(new int[GaugeGraphReader.GAUGE_TYPES][]
                .Also(a => { for (int i = 0; i < a.Length; i++) a[i] = Array.Empty<int>(); }));

        /// <summary>指定ゲージの最後の記録値（0未満なら未記録）</summary>
        public int LastValue(GaugeType type) {
            var g = Graphs[(int)type];
            for (int i = g.Length - 1; i >= 0; i--)
                if (g[i] > 0) return g[i];
            return -1;
        }

        /// <summary>記録された全ゲージのうち最後の値が取れる最初のもの</summary>
        public (GaugeType type, int value)? BestLast() {
            for (int t = 0; t < Graphs.Length; t++) {
                int v = LastValue((GaugeType)t);
                if (v >= 0) return ((GaugeType)t, v);
            }
            return null;
        }
    }

    // ──────────────────────────────────────────────────
    // LR2GAS.dll のゲージグラフを ReadProcessMemory で読み取る
    //
    // LR2GAS.dll の逆アセンブル解析:
    //   ImageBase = 0x10000000
    //   .data VMA  = 0x10080000
    //   std::vector<GaugeEntry>:
    //     begin ptr @ 0x10080828  (DLL_BASE + 0x80828)
    //     end   ptr @ 0x1008082C  (DLL_BASE + 0x8082C)
    //
    //   GaugeEntry (0xFE8 = 4072 バイト):
    //     [+0x00] int type        (0..5)
    //     [+0x04] int pad[17]     (未使用/未解析)
    //     [+0x48] int graph[1000] (ゲージ値の推移)
    // ──────────────────────────────────────────────────
    internal static class GaugeGraphReader {

        public const int GAUGE_TYPES = 6;

        private const int VEC_BEGIN_OFF    = 0x80828;   // DLL_BASE からのオフセット
        private const int VEC_END_OFF      = 0x8082C;

        private const int ENTRY_SIZE       = 0xFE8;     // 4072 bytes
        private const int ENTRY_GRAPH_OFF  = 0x48;      // graph[1000] の開始オフセット
        private const int GRAPH_POINTS     = 1000;

        /// <summary>
        /// LR2body プロセスから LR2GAS.dll のゲージデータを読み取る。
        /// DLL がロードされていなければ null を返す。
        /// </summary>
        public static GaugeGraphData? TryRead(IntPtr processHandle, int pid) {
            var dllBase = ModuleFinder.FindModuleBase(pid, "LR2GAS.dll");
            if (dllBase == IntPtr.Zero) return null;

            int beginPtr = ReadI32(processHandle, dllBase + VEC_BEGIN_OFF);
            int endPtr   = ReadI32(processHandle, dllBase + VEC_END_OFF);

            if (beginPtr == 0 || beginPtr >= endPtr) return null;

            int entryCount = (endPtr - beginPtr) / ENTRY_SIZE;
            if (entryCount <= 0 || entryCount > GAUGE_TYPES) return null;

            var graphs = new int[GAUGE_TYPES][];
            for (int i = 0; i < GAUGE_TYPES; i++) graphs[i] = Array.Empty<int>();

            var graphBuf = new byte[GRAPH_POINTS * 4];

            for (int i = 0; i < entryCount; i++) {
                var entryAddr = (IntPtr)(beginPtr + i * ENTRY_SIZE);

                int type = ReadI32(processHandle, entryAddr);
                if ((uint)type >= GAUGE_TYPES) continue;

                Win32.ReadProcessMemory(processHandle,
                    entryAddr + ENTRY_GRAPH_OFF, graphBuf, graphBuf.Length, out _);

                var graph = new int[GRAPH_POINTS];
                for (int j = 0; j < GRAPH_POINTS; j++)
                    graph[j] = BitConverter.ToInt32(graphBuf, j * 4);

                graphs[type] = graph;
            }

            return new GaugeGraphData(graphs);
        }

        private static int ReadI32(IntPtr handle, IntPtr absAddr) {
            var buf = new byte[4];
            Win32.ReadProcessMemory(handle, absAddr, buf, 4, out _);
            return BitConverter.ToInt32(buf, 0);
        }
    }

    // ──────────────────────────────────────────────────
    // CreateToolhelp32Snapshot でモジュールベースアドレスを取得
    // ──────────────────────────────────────────────────
    internal static class ModuleFinder {

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll")]
        private static extern bool Module32First(IntPtr hSnapshot, ref MODULEENTRY32 lpme);

        [DllImport("kernel32.dll")]
        private static extern bool Module32Next(IntPtr hSnapshot, ref MODULEENTRY32 lpme);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        private struct MODULEENTRY32 {
            public uint  dwSize;
            public uint  th32ModuleID;
            public uint  th32ProcessID;
            public uint  GlblcntUsage;
            public uint  ProccntUsage;
            public IntPtr modBaseAddr;
            public uint  modBaseSize;
            public IntPtr hModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
        }

        private const uint TH32CS_SNAPMODULE   = 0x00000008;
        private const uint TH32CS_SNAPMODULE32 = 0x00000010;

        /// <summary>指定プロセス内の DLL ベースアドレスを返す。見つからなければ Zero。</summary>
        public static IntPtr FindModuleBase(int pid, string dllName) {
            IntPtr snap = CreateToolhelp32Snapshot(
                TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, (uint)pid);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return IntPtr.Zero;

            try {
                var entry = new MODULEENTRY32 {
                    dwSize = (uint)Marshal.SizeOf<MODULEENTRY32>(),
                };
                if (!Module32First(snap, ref entry)) return IntPtr.Zero;

                do {
                    if (string.Equals(entry.szModule, dllName,
                            StringComparison.OrdinalIgnoreCase))
                        return entry.modBaseAddr;
                } while (Module32Next(snap, ref entry));
            } finally {
                Win32.CloseHandle(snap);
            }
            return IntPtr.Zero;
        }
    }

    // ──────────────────────────────────────────────────
    // ユーティリティ拡張
    // ──────────────────────────────────────────────────
    internal static class ArrayExtensions {
        public static T[] Also<T>(this T[] arr, Action<T[]> action) {
            action(arr);
            return arr;
        }
    }
}
