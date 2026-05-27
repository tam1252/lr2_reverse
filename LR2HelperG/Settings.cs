using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LR2HelperG {

    internal sealed class Settings {
        public int  DstY        { get; set; } = 482;
        public int  DstX        { get; set; } = 288;
        public int  WindowX     { get; set; } = 10;
        public int  WindowY     { get; set; } = 300;
        public double Opacity   { get; set; } = 0.85;
        public string SkinCsvPath { get; set; } = "";

        // ──────────────────────────────────────────────
        // 永続化
        // ──────────────────────────────────────────────

        private static string ConfigPath =>
            Path.Combine(AppContext.BaseDirectory, "lr2helperg.json");

        private static readonly JsonSerializerOptions _opts = new() {
            WriteIndented = true,
        };

        public static Settings Load() {
            try {
                if (File.Exists(ConfigPath)) {
                    var json = File.ReadAllText(ConfigPath);
                    return JsonSerializer.Deserialize<Settings>(json, _opts) ?? new Settings();
                }
            } catch { }
            return new Settings();
        }

        public void Save() {
            try {
                File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this, _opts));
            } catch { }
        }
    }
}
