using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace LR2HelperG {

    internal sealed record LR2State(
        bool Playing,
        double GreenNumber,
        int Lanecover,
        double Bpm,
        int Hispeed,
        int Scrollspeed,
        int GaugePct = -1,
        GaugeType? GaugeKind = null,
        GaugeGraphData? Gauge = null,
        string Debug = ""
    ) {
        public static readonly LR2State Idle = new(false, 0, 0, 0, 0, 0);
    }

    internal sealed class LR2Process : IDisposable {

        // LR2body 互換プロセス名一覧
        private static readonly string[] ProcessNames = {
            "LR2body", "LRHbody",
            "LR2body_FS10", "LRHbody_FS10",
            "LR2body_FS9.1", "LRHbody_FS9.1",
        };

        // メモリ読み取りで使うオフセット（baseAddr 相対）
        // 参考: chisaka-kr/LR2Helper greenvalue.cs
        private const int OFF_HISPEED        = 0x00000;
        private const int OFF_LANECOVER      = 0x00020;
        private const int OFF_HISPEED_OPTION = 0x00048;
        private const int OFF_SCROLLSPEED    = 0x00098;
        private const int OFF_BPM            = 0x97950;  // double
        private const int OFF_BPM_POWER      = 0x9FCE0;  // double
        private const int OFF_SCENE          = 0x23DB4;

        // baseAddr 捕捉用コードインジェクションのオフセット（prog_baseAddr 相対）
        private const int HOOK_SITE   = 0xE796;
        private const int HOOK_RETURN = 0xE79B;   // HOOK_SITE + 5

        private IntPtr _handle;
        private int    _pid;
        private IntPtr _progBase;   // LR2body.exe モジュールベース
        private IntPtr _baseAddr;   // HISPEED 構造体ポインタ（動的に捕捉）
        private IntPtr _asmBuf;     // LR2 プロセス内に確保した実行コードバッファ
        private IntPtr _regBuf;     // LR2 プロセス内に確保したデータバッファ（捕捉値格納）

        private GaugeGraphData? _lastGaugeData;
        private int             _gaugeTick;

        private volatile bool _disposed;
        private Thread? _thread;

        public event Action<string>?   StatusChanged;
        public event Action<LR2State>? StateUpdated;
        /// <summary>LR2 検出時に発火。LR2 インストールフォルダを渡す</summary>
        public event Action<string>?   Lr2FolderDetected;

        public int DstY { get; set; } = 482;
        public int DstX { get; set; } = 288;

        public void Start() {
            _thread = new Thread(Loop) {
                IsBackground = true,
                Name = "LR2ProcessLoop",
            };
            _thread.Start();
        }

        private void Loop() {
            while (!_disposed) {
                try {
                    var proc = FindProcess();
                    if (proc == null) {
                        Status("LR2body.exe 起動を待機中...");
                        Thread.Sleep(2000);
                        continue;
                    }

                    Attach(proc);
                } catch (Exception ex) {
                    Status($"エラー: {ex.Message}");
                }

                Detach();
                if (!_disposed) Thread.Sleep(3000);
            }
        }

        private void Attach(Process proc) {
            _pid     = proc.Id;
            _handle  = Win32.OpenProcess(Win32.PROCESS_ALL_ACCESS, false, _pid);

            if (_handle == IntPtr.Zero) {
                Status("LR2body へのアクセス失敗。管理者権限で実行を試してください。");
                Thread.Sleep(3000);
                return;
            }

            _progBase = proc.MainModule!.BaseAddress;
            Status($"LR2body 検出 (pid={_pid}, base=0x{_progBase.ToInt32():X8})");

            // LR2 インストールフォルダを通知（スキン CSV 自動検索用）
            var lr2Folder = Path.GetDirectoryName(proc.MainModule.FileName) ?? "";
            if (!string.IsNullOrEmpty(lr2Folder))
                Lr2FolderDetected?.Invoke(lr2Folder);

            if (!InjectHook()) {
                Status("コードインジェクション失敗");
                return;
            }

            Status("楽曲選択画面を開いてください（baseAddr 待機中）...");
            if (!WaitForBaseAddr(seconds: 90)) {
                Status("baseAddr 取得タイムアウト。再試行します。");
                return;
            }

            Status($"接続完了 (baseAddr=0x{_baseAddr.ToInt32():X8})");
            WorkLoop();
        }

        // ──────────────────────────────────────────────
        // コードインジェクション
        // ──────────────────────────────────────────────

        private bool InjectHook() {
            // LR2 プロセス内にコードバッファを確保（実行権限付き）
            _asmBuf = Win32.VirtualAllocEx(_handle, IntPtr.Zero, 256,
                Win32.MEM_COMMIT | Win32.MEM_RESERVE, Win32.PAGE_EXECUTE_READWRITE);
            if (_asmBuf == IntPtr.Zero) return false;

            // LR2 プロセス内にデータバッファを確保（baseAddr 格納用）
            _regBuf = Win32.VirtualAllocEx(_handle, IntPtr.Zero, 4,
                Win32.MEM_COMMIT | Win32.MEM_RESERVE, Win32.PAGE_READWRITE);
            if (_regBuf == IntPtr.Zero) return false;

            int asmInt    = _asmBuf.ToInt32();
            int regInt    = _regBuf.ToInt32();
            int retAddr   = _progBase.ToInt32() + HOOK_RETURN;

            // ──────────────────────────────────────────
            // フックコード（x86 機械語）を構築
            //
            //  +00  mov ebx, 1            BB 01000000    (5)
            //  +05  cmp eax, 100000       3D A0860100    (5)
            //  +10  jl  near retAddr      0F8C rrrrrrrr  (6)
            //  +16  cmp eax, 2000000      3D 80841E00    (5)
            //  +21  jg  near retAddr      0F8F rrrrrrrr  (6)
            //  +27  mov [regBuf], eax     A3 xxxxxxxx    (5)
            //  +32  jmp near retAddr      E9 rrrrrrrr    (5)
            //  合計 37 バイト
            //
            // ※ mov ebx,1 は LR2 の元の命令を復元するためのもの
            // ──────────────────────────────────────────
            var code = new byte[37];
            int p = 0;

            // mov ebx, 1
            code[p++] = 0xBB;
            WriteI32(code, p, 1); p += 4;

            // cmp eax, 100000
            code[p++] = 0x3D;
            WriteI32(code, p, 100000); p += 4;

            // jl near retAddr  (次命令 asmInt+16)
            code[p++] = 0x0F; code[p++] = 0x8C;
            WriteI32(code, p, retAddr - (asmInt + 16)); p += 4;

            // cmp eax, 2000000
            code[p++] = 0x3D;
            WriteI32(code, p, 2000000); p += 4;

            // jg near retAddr  (次命令 asmInt+27)
            code[p++] = 0x0F; code[p++] = 0x8F;
            WriteI32(code, p, retAddr - (asmInt + 27)); p += 4;

            // mov [regBuf], eax
            code[p++] = 0xA3;
            WriteI32(code, p, regInt); p += 4;

            // jmp near retAddr  (次命令 asmInt+37)
            code[p++] = 0xE9;
            WriteI32(code, p, retAddr - (asmInt + 37)); p += 4;

            if (!WriteMem(_asmBuf, code)) return false;

            // フックサイト (prog_base + HOOK_SITE) に jmp asmBuf を書き込む
            int hookSite = _progBase.ToInt32() + HOOK_SITE;
            Win32.VirtualProtectEx(_handle, (IntPtr)hookSite, 5,
                Win32.PAGE_EXECUTE_READWRITE, out _);

            var jmp = new byte[5];
            jmp[0] = 0xE9;
            WriteI32(jmp, 1, asmInt - (hookSite + 5));

            return WriteMem((IntPtr)hookSite, jmp);
        }

        private bool WaitForBaseAddr(int seconds) {
            for (int i = 0; i < seconds; i++) {
                if (_disposed || !IsAlive()) return false;
                int v = ReadI32(_regBuf);
                if (v > 0) {
                    _baseAddr = (IntPtr)v;
                    return true;
                }
                Thread.Sleep(1000);
            }
            return false;
        }

        // ──────────────────────────────────────────────
        // メインワークループ
        // ──────────────────────────────────────────────

        private void WorkLoop() {
            while (!_disposed && IsAlive()) {
                try {
                    var scene = ReadI32(Offset(OFF_SCENE));
                    if (scene == 4) {
                        // ゲージデータは ~0.5秒ごとに更新（ReadProcessMemory のコスト削減）
                        if (_gaugeTick++ % 30 == 0)
                            _lastGaugeData = GaugeGraphReader.TryRead(_handle, _pid);
                        StateUpdated?.Invoke(BuildState(_lastGaugeData));
                    } else {
                        _lastGaugeData = null;
                        _gaugeTick     = 0;
                        StateUpdated?.Invoke(LR2State.Idle);
                    }
                } catch {
                    // 一時的なエラーは無視して継続
                }
                Thread.Sleep(16);   // ~60fps
            }
            Status("LR2body プロセス終了を検出");
        }

        private LR2State BuildState(GaugeGraphData? gauge) {
            int hispeed      = ReadI32(Offset(OFF_HISPEED));
            int lanecover    = ReadI32(Offset(OFF_LANECOVER));
            int hispeedOpt   = ReadI32(Offset(OFF_HISPEED_OPTION));
            int scrollspeed  = ReadI32(Offset(OFF_SCROLLSPEED));
            double bpm       = ReadF64(Offset(OFF_BPM));
            double bpmPower  = ReadF64(Offset(OFF_BPM_POWER));

            double calBpm = CalcBpm(bpm, bpmPower, hispeedOpt);
            double green  = CalcGreen(hispeed, scrollspeed, calBpm, lanecover);

            int gaugePct        = -1;
            GaugeType? gaugeKind = null;
            if (gauge != null) {
                var best = gauge.BestLast();
                if (best.HasValue) {
                    gaugePct  = best.Value.value;
                    gaugeKind = best.Value.type;
                }
            }

            return new LR2State(
                Playing:     true,
                GreenNumber: green,
                Lanecover:   lanecover,
                Bpm:         bpm,
                Hispeed:     hispeed,
                Scrollspeed: scrollspeed,
                GaugePct:    gaugePct,
                GaugeKind:   gaugeKind,
                Gauge:       gauge,
                Debug:       $"HS:{hispeed} SC:{scrollspeed} B:{(int)bpm}"
            );
        }

        // ──────────────────────────────────────────────
        // 緑数字計算
        // 式: 10 × (2173/725 × 1000) × DST_Y / (HISPEED × SCROLLSPEED)
        //      × (150 / BPM) × (1 - LANECOVER/100)
        // ──────────────────────────────────────────────

        private static double CalcBpm(double bpm, double bpmPower, int opt) {
            double v = opt is > 0 and < 4 ? bpmPower * (int)bpm :
                       opt == 4            ? 150.0 :
                                             (int)bpm;
            return v <= 0 ? 150.0 : v;
        }

        private double CalcGreen(int hispeed, int scrollspeed, double calBpm, int lanecover) {
            if (hispeed <= 0 || scrollspeed <= 0 || calBpm <= 0) return 0;
            return 10.0 * (2173.0 / 725.0 * 1000.0) * DstY
                   / (hispeed * scrollspeed)
                   * (150.0 / calBpm)
                   * (1.0 - lanecover / 100.0);
        }

        // ──────────────────────────────────────────────
        // ヘルパーメソッド
        // ──────────────────────────────────────────────

        private IntPtr Offset(int off) => (IntPtr)(_baseAddr.ToInt32() + off);

        private int ReadI32(IntPtr addr) {
            var buf = new byte[4];
            Win32.ReadProcessMemory(_handle, addr, buf, 4, out _);
            return BitConverter.ToInt32(buf, 0);
        }

        private double ReadF64(IntPtr addr) {
            var buf = new byte[8];
            Win32.ReadProcessMemory(_handle, addr, buf, 8, out _);
            return BitConverter.ToDouble(buf, 0);
        }

        private bool WriteMem(IntPtr addr, byte[] data) {
            return Win32.WriteProcessMemory(_handle, addr, data, data.Length, out _);
        }

        private bool IsAlive() {
            if (_handle == IntPtr.Zero || _pid == 0) return false;
            try { return !Process.GetProcessById(_pid).HasExited; }
            catch { return false; }
        }

        private void Detach() {
            // asmBuf / regBuf は LR2 が実行中の間解放しない（クラッシュ防止）
            if (_handle != IntPtr.Zero) {
                Win32.CloseHandle(_handle);
                _handle = IntPtr.Zero;
            }
            _baseAddr = IntPtr.Zero;
            _pid = 0;
        }

        private static Process? FindProcess() {
            foreach (var name in ProcessNames) {
                var procs = Process.GetProcessesByName(name);
                if (procs.Length > 0) return procs[0];
            }
            return null;
        }

        private static void WriteI32(byte[] buf, int off, int val) {
            buf[off]     = (byte)(val);
            buf[off + 1] = (byte)(val >> 8);
            buf[off + 2] = (byte)(val >> 16);
            buf[off + 3] = (byte)(val >> 24);
        }

        private void Status(string msg) => StatusChanged?.Invoke(msg);

        public void Dispose() {
            _disposed = true;
            Detach();
        }
    }
}
