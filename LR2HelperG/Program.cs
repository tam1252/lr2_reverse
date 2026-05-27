using System;
using System.Windows.Forms;
using LR2HelperG;

Application.EnableVisualStyles();
Application.SetCompatibleTextRenderingDefault(false);
Application.SetHighDpiMode(HighDpiMode.DpiUnawareGdiScaled);

var settings = Settings.Load();
var overlay  = new OverlayForm(settings);
var lr2      = new LR2Process {
    DstY = settings.DstY,
    DstX = settings.DstX,
};

// DST 変更（スキン CSV 読み込み or 手動設定）→ LR2Process に反映
overlay.DstChanged += (y, x) => {
    lr2.DstY = y;
    lr2.DstX = x;
};

// LR2 検出時: フォルダをオーバーレイに渡す（スキン CSV 自動検索用）
lr2.Lr2FolderDetected += folder => overlay.SetLr2Folder(folder);

// LR2Process イベント → オーバーレイ更新
lr2.StatusChanged += msg   => overlay.UpdateStatus(msg);
lr2.StateUpdated  += state => {
    if (state.Playing) overlay.UpdatePlaying(state);
    else               overlay.UpdateIdle();
};

lr2.Start();
Application.Run(overlay);
lr2.Dispose();
