using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LR2HelperG {

    internal readonly record struct DstValues(int DstY, int DstX);

    internal static class SkinCsvReader {

        // ──────────────────────────────────────────────
        // スキン CSV を読んで DST_Y / DST_X を計算
        //
        // LR2 スキン CSV の #DST_LINE 書式（タブ区切り）:
        //   #DST_LINE  num  time  x  y  w  h  acc  a  r  g  b  ...
        //   [0]        [1]  [2]   [3][4][5][6] ...
        //
        //   DST_Y = y + h = values[4] + values[6]
        //   DST_X = w     = values[5]
        // ──────────────────────────────────────────────
        public static DstValues? TryParse(string csvPath) {
            if (!File.Exists(csvPath)) return null;

            // LR2 スキンは Shift-JIS が標準。UTF-8 にフォールバック
            foreach (var enc in new[] { Encoding.GetEncoding(932), Encoding.UTF8 }) {
                try {
                    var r = ParseLines(File.ReadAllLines(csvPath, enc));
                    if (r.HasValue) return r;
                } catch { }
            }
            return null;
        }

        private static DstValues? ParseLines(string[] lines) {
            // #IF / #ENDIF の深さ追跡（条件ブロックを無視しない簡易実装）
            // DST_LINE が #IF の外にある場合もあるため、
            // 深さに関係なく最初の time=0 エントリを採用する
            foreach (var raw in lines) {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("//")) continue;
                if (!line.StartsWith("#DST_LINE", StringComparison.OrdinalIgnoreCase)) continue;

                // タブ優先、次にカンマで分割
                var sep  = line.IndexOf('\t') >= 0 ? '\t' : ',';
                var cols = line.Split(sep);

                // 最低 7 列が必要: [0]=#DST_LINE [1]=num [2]=time [3]=x [4]=y [5]=w [6]=h
                if (cols.Length < 7) continue;

                if (!int.TryParse(cols[2].Trim(), out int time) || time != 0) continue;
                if (!int.TryParse(cols[4].Trim(), out int y)) continue;
                if (!int.TryParse(cols[5].Trim(), out int w)) continue;
                if (!int.TryParse(cols[6].Trim(), out int h)) continue;

                int dstY = y + h;
                int dstX = w;

                if (dstY > 0 && dstX > 0) return new DstValues(dstY, dstX);
            }
            return null;
        }

        // ──────────────────────────────────────────────
        // LR2 インストールフォルダから #DST_LINE を含む CSV を列挙
        // ──────────────────────────────────────────────
        public static List<string> FindSkinCsvs(string lr2RootFolder, int maxDepth = 5) {
            var results = new List<string>();
            if (!Directory.Exists(lr2RootFolder)) return results;

            Scan(lr2RootFolder, results, 0, maxDepth);
            return results;
        }

        private static void Scan(string dir, List<string> results, int depth, int max) {
            if (depth > max) return;
            try {
                foreach (var f in Directory.EnumerateFiles(dir, "*.csv")) {
                    if (HasDstLine(f)) results.Add(f);
                }
                foreach (var sub in Directory.EnumerateDirectories(dir)) {
                    Scan(sub, results, depth + 1, max);
                }
            } catch { }
        }

        // 先頭 500 行を読んで #DST_LINE が含まれるか確認（高速スキャン用）
        private static bool HasDstLine(string path) {
            try {
                using var sr = new StreamReader(path, Encoding.GetEncoding(932),
                    detectEncodingFromByteOrderMarks: true);
                for (int i = 0; i < 500; i++) {
                    var line = sr.ReadLine();
                    if (line == null) break;
                    if (line.TrimStart().StartsWith("#DST_LINE",
                            StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            } catch { }
            return false;
        }
    }
}
