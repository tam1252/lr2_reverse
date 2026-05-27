using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace LR2HelperG {

    internal sealed class OverlayForm : Form {

        private readonly Label      _greenLabel;
        private readonly Label      _subLabel;
        private readonly Label      _statusLabel;
        private readonly PictureBox _gaugeGraph;
        private Point               _dragOffset;
        private bool                _dragging;
        private readonly Settings   _settings;
        private string              _lr2Folder = "";

        public OverlayForm(Settings settings) {
            _settings = settings;

            FormBorderStyle = FormBorderStyle.None;
            BackColor       = Color.Black;
            Opacity         = settings.Opacity;
            TopMost         = true;
            ShowInTaskbar   = false;
            StartPosition   = FormStartPosition.Manual;
            Location        = new Point(settings.WindowX, settings.WindowY);
            Size            = new Size(140, 114);
            Cursor          = Cursors.SizeAll;

            _greenLabel = new Label {
                ForeColor = Color.Lime,
                Font      = new Font("Consolas", 30, FontStyle.Bold),
                Text      = "---",
                AutoSize  = false,
                Size      = new Size(140, 50),
                Location  = new Point(0, 4),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent,
            };

            _subLabel = new Label {
                ForeColor = Color.Silver,
                Font      = new Font("Consolas", 9),
                Text      = "",
                AutoSize  = false,
                Size      = new Size(140, 16),
                Location  = new Point(0, 52),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent,
            };

            _statusLabel = new Label {
                ForeColor = Color.DimGray,
                Font      = new Font("Consolas", 7),
                Text      = "LR2 待機中",
                AutoSize  = false,
                Size      = new Size(140, 12),
                Location  = new Point(0, 68),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent,
            };

            _gaugeGraph = new PictureBox {
                Location  = new Point(2, 83),
                Size      = new Size(136, 28),
                BackColor = Color.FromArgb(20, 20, 20),
            };

            Controls.AddRange(new Control[] { _greenLabel, _subLabel, _statusLabel, _gaugeGraph });
            BuildContextMenu();

            foreach (Control c in Controls) {
                c.MouseDown += OnMouseDown;
                c.MouseMove += OnMouseMove;
                c.MouseUp   += OnMouseUp;
            }
            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            MouseUp   += OnMouseUp;
        }

        // ──────────────────────────────────────────────
        // コンテキストメニュー
        // ──────────────────────────────────────────────

        private void BuildContextMenu() {
            var menu = new ContextMenuStrip();

            // スキン CSV 関連
            menu.Items.Add("スキン CSV を自動検索…", null, OnAutoDetectSkin);
            menu.Items.Add("スキン CSV をファイルから選択…", null, OnSelectSkinCsvFile);
            if (!string.IsNullOrEmpty(_settings.SkinCsvPath))
                menu.Items.Add($"現在: {Path.GetFileName(_settings.SkinCsvPath)}",
                    null, (_, _) => { })
                    .Enabled = false;

            menu.Items.Add(new ToolStripSeparator());

            // 手動で DST 値を上書き
            menu.Items.Add("DST_Y / DST_X を手動設定…", null, OnConfigureDst);
            menu.Items.Add("透明度設定…", null, OnConfigureOpacity);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("終了", null, (_, _) => Application.Exit());

            ContextMenuStrip = menu;
        }

        // ──────────────────────────────────────────────
        // 外部から呼ばれるメソッド
        // ──────────────────────────────────────────────

        /// <summary>LR2 検出時に LR2 インストールフォルダを受け取る</summary>
        public void SetLr2Folder(string folder) {
            _lr2Folder = folder;
            InvokeIfNeeded(BuildContextMenu);   // メニューを更新

            // 前回保存したスキン CSV があれば自動適用
            if (!string.IsNullOrEmpty(_settings.SkinCsvPath) &&
                File.Exists(_settings.SkinCsvPath)) {
                ApplyCsvPath(_settings.SkinCsvPath, silent: true);
            }
        }

        public void UpdatePlaying(LR2State state) {
            InvokeIfNeeded(() => {
                _greenLabel.ForeColor = Color.Lime;
                _greenLabel.Text  = state.GreenNumber > 0
                    ? $"{(int)state.GreenNumber}" : "---";
                _subLabel.Text    = $"LC:{state.Lanecover}%  HS:{state.Hispeed / 10.0:F1}";
                var gaugeStr = state.GaugePct >= 0
                    ? $"  {GaugePrefix(state.GaugeKind)}:{state.GaugePct}%"
                    : "";
                _statusLabel.Text = $"BPM:{(int)state.Bpm}{gaugeStr}";
                DrawGaugeGraph(state.Gauge);
            });
        }

        private static string GaugePrefix(GaugeType? t) => t switch {
            GaugeType.Easy   => "E",
            GaugeType.Normal => "N",
            GaugeType.Hard   => "H",
            GaugeType.ExHard => "EH",
            GaugeType.Type4  => "T4",
            GaugeType.Type5  => "T5",
            _                => "G",
        };

        private void DrawGaugeGraph(GaugeGraphData? gauge) {
            if (gauge?.PrimaryType == null) {
                var old = _gaugeGraph.Image;
                _gaugeGraph.Image = null;
                old?.Dispose();
                return;
            }

            var type = gauge.PrimaryType.Value;
            var data = gauge.Graphs[(int)type];
            int w = _gaugeGraph.Width;
            int h = _gaugeGraph.Height;

            var bmp = new System.Drawing.Bitmap(w, h);
            using var g = System.Drawing.Graphics.FromImage(bmp);
            g.Clear(Color.FromArgb(20, 20, 20));

            // Hard/ExHard は赤系、それ以外はライム
            var barColor = (type == GaugeType.Hard || type == GaugeType.ExHard)
                ? Color.OrangeRed : Color.Lime;
            using var brush = new System.Drawing.SolidBrush(barColor);

            // 80% ライン（Easy/Normal のクリアボーダー）
            int threshY = h - 80 * h / 100;
            using var threshPen = new System.Drawing.Pen(Color.FromArgb(60, 60, 60));
            g.DrawLine(threshPen, 0, threshY, w, threshY);

            for (int x = 0; x < w; x++) {
                int idx = x * data.Length / w;
                if (idx >= data.Length) continue;
                int val = data[idx];
                if (val <= 0) continue;
                int barH = Math.Max(1, val * h / 100);
                g.FillRectangle(brush, x, h - barH, 1, barH);
            }

            var oldImg = _gaugeGraph.Image;
            _gaugeGraph.Image = bmp;
            oldImg?.Dispose();
        }

        public void UpdateIdle() {
            InvokeIfNeeded(() => {
                _greenLabel.ForeColor = Color.DimGray;
                _greenLabel.Text  = "---";
                _subLabel.Text    = "";
                _statusLabel.Text = "プレイ待機中";
                var old = _gaugeGraph.Image;
                _gaugeGraph.Image = null;
                old?.Dispose();
            });
        }

        public void UpdateStatus(string text) {
            InvokeIfNeeded(() => {
                _greenLabel.ForeColor = Color.DimGray;
                _greenLabel.Text  = "---";
                _subLabel.Text    = "";
                _statusLabel.Text = text.Length > 22 ? text[..22] + "…" : text;
            });
        }

        public event Action<int, int>? DstChanged;

        // ──────────────────────────────────────────────
        // スキン CSV 選択
        // ──────────────────────────────────────────────

        private void OnAutoDetectSkin(object? s, EventArgs e) {
            var searchRoot = string.IsNullOrEmpty(_lr2Folder)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                : _lr2Folder;

            _statusLabel.Text = "CSV を検索中...";
            Application.DoEvents();

            List<string> found;
            try {
                found = SkinCsvReader.FindSkinCsvs(searchRoot);
            } catch {
                found = new List<string>();
            }

            if (found.Count == 0) {
                MessageBox.Show(
                    $"#DST_LINE を含むCSVが見つかりませんでした。\n検索フォルダ: {searchRoot}",
                    "自動検索", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _statusLabel.Text = "見つからず";
                return;
            }

            using var dlg = new SkinSelectDialog(found);
            if (dlg.ShowDialog(this) != DialogResult.OK || dlg.SelectedPath == null) return;

            ApplyCsvPath(dlg.SelectedPath, silent: false);
        }

        private void OnSelectSkinCsvFile(object? s, EventArgs e) {
            using var ofd = new OpenFileDialog {
                Title  = "プレイスキン CSV を選択",
                Filter = "CSV ファイル (*.csv)|*.csv|すべてのファイル (*.*)|*.*",
                InitialDirectory = string.IsNullOrEmpty(_lr2Folder)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                    : _lr2Folder,
            };
            if (ofd.ShowDialog(this) != DialogResult.OK) return;
            ApplyCsvPath(ofd.FileName, silent: false);
        }

        private void ApplyCsvPath(string path, bool silent) {
            var result = SkinCsvReader.TryParse(path);
            if (result == null) {
                if (!silent)
                    MessageBox.Show(
                        $"#DST_LINE が見つかりませんでした。\n{path}",
                        "CSV 読み込みエラー",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _settings.DstY       = result.Value.DstY;
            _settings.DstX       = result.Value.DstX;
            _settings.SkinCsvPath = path;
            _settings.Save();

            DstChanged?.Invoke(_settings.DstY, _settings.DstX);
            BuildContextMenu();

            if (!silent)
                MessageBox.Show(
                    $"DST_Y = {_settings.DstY}\nDST_X = {_settings.DstX}\n\n{Path.GetFileName(path)} から読み込みました。",
                    "スキン CSV 適用",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ──────────────────────────────────────────────
        // 手動 DST / 透明度設定
        // ──────────────────────────────────────────────

        private void OnConfigureDst(object? s, EventArgs e) {
            using var dlg = new DstConfigDialog(_settings.DstY, _settings.DstX);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _settings.DstY = dlg.DstY;
            _settings.DstX = dlg.DstX;
            _settings.Save();
            DstChanged?.Invoke(_settings.DstY, _settings.DstX);
        }

        private void OnConfigureOpacity(object? s, EventArgs e) {
            using var dlg = new OpacityConfigDialog(Opacity);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            Opacity = dlg.SelectedOpacity;
            _settings.Opacity = dlg.SelectedOpacity;
            _settings.Save();
        }

        // ──────────────────────────────────────────────
        // ドラッグ移動
        // ──────────────────────────────────────────────

        private void OnMouseDown(object? s, MouseEventArgs e) {
            if (e.Button == MouseButtons.Left) {
                _dragging   = true;
                _dragOffset = new Point(-e.X, -e.Y);
            }
        }

        private void OnMouseMove(object? s, MouseEventArgs e) {
            if (!_dragging) return;
            Location = new Point(
                Location.X + _dragOffset.X + e.X,
                Location.Y + _dragOffset.Y + e.Y);
        }

        private void OnMouseUp(object? s, MouseEventArgs e) {
            if (!_dragging) return;
            _dragging = false;
            _settings.WindowX = Location.X;
            _settings.WindowY = Location.Y;
            _settings.Save();
        }

        private void InvokeIfNeeded(Action a) {
            if (InvokeRequired) Invoke(a); else a();
        }
    }

    // ──────────────────────────────────────────────────
    // スキン CSV 候補一覧ダイアログ
    // ──────────────────────────────────────────────────

    internal sealed class SkinSelectDialog : Form {
        private readonly ListBox _list;
        public string? SelectedPath { get; private set; }

        public SkinSelectDialog(List<string> paths) {
            Text            = "スキン CSV を選択";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox     = false;
            StartPosition   = FormStartPosition.CenterParent;
            ClientSize      = new Size(560, 340);
            MinimumSize     = new Size(400, 240);

            var lbl = new Label {
                Text     = "#DST_LINE を含む CSV ファイルが見つかりました。\nプレイスキンの CSV を選択してください：",
                Location = new Point(8, 8),
                AutoSize = true,
            };

            _list = new ListBox {
                Location      = new Point(8, 40),
                Size          = new Size(544, 250),
                Anchor        = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                HorizontalScrollbar = true,
            };
            _list.Items.AddRange(paths.ToArray<object>());
            _list.DoubleClick += (_, _) => AcceptSelection();

            var btnOk = new Button {
                Text         = "選択",
                DialogResult = DialogResult.None,
                Anchor       = AnchorStyles.Bottom | AnchorStyles.Right,
            };
            btnOk.Size     = new Size(80, 28);
            btnOk.Location = new Point(ClientSize.Width - 90, ClientSize.Height - 36);
            btnOk.Click   += (_, _) => AcceptSelection();

            var btnCancel = new Button {
                Text         = "キャンセル",
                DialogResult = DialogResult.Cancel,
                Anchor       = AnchorStyles.Bottom | AnchorStyles.Right,
            };
            btnCancel.Size     = new Size(80, 28);
            btnCancel.Location = new Point(ClientSize.Width - 178, ClientSize.Height - 36);

            CancelButton = btnCancel;
            Controls.AddRange(new Control[] { lbl, _list, btnOk, btnCancel });
        }

        private void AcceptSelection() {
            if (_list.SelectedItem == null) return;
            SelectedPath = _list.SelectedItem.ToString();
            DialogResult = DialogResult.OK;
        }
    }

    // ──────────────────────────────────────────────────
    // 透明度設定ダイアログ
    // ──────────────────────────────────────────────────

    internal sealed class OpacityConfigDialog : Form {
        private readonly TrackBar _track;
        public double SelectedOpacity => _track.Value / 100.0;

        public OpacityConfigDialog(double current) {
            Text            = "透明度設定";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox     = false;
            MinimizeBox     = false;
            StartPosition   = FormStartPosition.CenterParent;
            ClientSize      = new Size(260, 110);

            var lbl = new Label { Text = "透明度 (10%〜100%):", Location = new Point(10, 15), AutoSize = true };
            _track = new TrackBar {
                Location      = new Point(10, 35),
                Width         = 240,
                Minimum       = 10,
                Maximum       = 100,
                Value         = (int)(current * 100),
                TickFrequency = 10,
            };

            var btnOk     = new Button { Text = "OK",     DialogResult = DialogResult.OK,     Location = new Point(140, 75), Width = 50 };
            var btnCancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Location = new Point(195, 75), Width = 60 };

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Controls.AddRange(new Control[] { lbl, _track, btnOk, btnCancel });
        }
    }

    // ──────────────────────────────────────────────────
    // DST_Y / DST_X 手動設定ダイアログ
    // ──────────────────────────────────────────────────

    internal sealed class DstConfigDialog : Form {
        private readonly NumericUpDown _dstYSpinner;
        private readonly NumericUpDown _dstXSpinner;

        public int DstY => (int)_dstYSpinner.Value;
        public int DstX => (int)_dstXSpinner.Value;

        public DstConfigDialog(int dstY, int dstX) {
            Text            = "DST 手動設定";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox     = false;
            MinimizeBox     = false;
            StartPosition   = FormStartPosition.CenterParent;
            ClientSize      = new Size(280, 160);

            var lblY = new Label { Text = "DST_Y（= #DST_LINE.y + #DST_LINE.h）:", Location = new Point(10, 15), AutoSize = true };
            _dstYSpinner = new NumericUpDown { Location = new Point(10, 35), Width = 120, Minimum = 1, Maximum = 9999, Value = dstY };

            var lblX = new Label { Text = "DST_X（= #DST_LINE.w）:", Location = new Point(10, 68), AutoSize = true };
            _dstXSpinner = new NumericUpDown { Location = new Point(10, 88), Width = 120, Minimum = 1, Maximum = 9999, Value = dstX };

            var lblHint = new Label {
                Text      = "デフォルト: DST_Y=482, DST_X=288",
                Location  = new Point(10, 122),
                AutoSize  = true,
                ForeColor = SystemColors.GrayText,
                Font      = new Font(Font, FontStyle.Italic),
            };

            var btnOk     = new Button { Text = "OK",     DialogResult = DialogResult.OK,     Location = new Point(155, 84), Width = 50 };
            var btnCancel = new Button { Text = "キャンセル", DialogResult = DialogResult.Cancel, Location = new Point(210, 84), Width = 60 };

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Controls.AddRange(new Control[] { lblY, _dstYSpinner, lblX, _dstXSpinner, lblHint, btnOk, btnCancel });
        }
    }
}
