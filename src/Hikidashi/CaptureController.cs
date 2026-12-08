using System.IO;
using System.Windows;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Hikidashi;

/// <summary>
/// 撮影の流れ：画面を撮る → 範囲を選ぶ → 保存・クリップボード・履歴 → 通知。
/// </summary>
public enum CaptureMode
{
    /// <summary>範囲切り取り（画像）。</summary>
    Region,
    /// <summary>テキスト読み取り（文字だけ）。</summary>
    Text,
}

internal sealed class CaptureController
{
    private readonly App _app;
    private List<CaptureOverlay>? _overlays;

    public CaptureController(App app)
    {
        _app = app;
    }

    public bool IsOpen => _overlays != null;

    /// <summary>今の撮影モード（範囲切り取り／テキスト読み取り）。</summary>
    public CaptureMode Mode { get; private set; } = CaptureMode.Region;

    internal void SetMode(CaptureMode mode)
    {
        Mode = mode;
        if (_overlays == null) return;
        foreach (var o in _overlays) o.ApplyMode(mode);
    }

    /// <summary>撮影画面を開く（すべてのモニターに出す）。</summary>
    public void OpenOverlay(CaptureMode mode = CaptureMode.Region)
    {
        if (IsOpen) return;
        Mode = mode;

        var cursorScreen = Forms.Screen.FromPoint(Forms.Cursor.Position);
        var overlays = new List<CaptureOverlay>();
        try
        {
            // 先にすべてのモニターを撮る（撮影画面そのものが写らないように）
            foreach (var screen in Forms.Screen.AllScreens)
            {
                var bmp = CaptureScreen(screen.Bounds);
                overlays.Add(new CaptureOverlay(this, screen.Bounds, bmp,
                    showToolbar: screen.DeviceName == cursorScreen.DeviceName, mode));
            }
        }
        catch (Exception ex)
        {
            Log.Error("画面を撮れませんでした", ex);
            foreach (var o in overlays) o.Screenshot.Dispose();
            _app.ShowBalloon("画面を撮れませんでした。", isWarning: true);
            return;
        }

        _overlays = overlays;
        foreach (var o in overlays) o.ShowAndPlace();

        // マウスのあるモニターの撮影画面を前面に（Esc を受け取れるように）
        var main = overlays.FirstOrDefault(o => o.Toolbar.Visibility == Visibility.Visible) ?? overlays[0];
        main.Activate();
        main.Focus();
    }

    /// <summary>撮影画面を出さずに、マウスのあるモニターをすぐ撮る。</summary>
    public void CaptureFullScreenNow()
    {
        if (IsOpen) return;
        var screen = Forms.Screen.FromPoint(Forms.Cursor.Position);
        try
        {
            using var bmp = CaptureScreen(screen.Bounds);
            _ = FinishAsync(bmp, screen);
        }
        catch (Exception ex)
        {
            Log.Error("画面を撮れませんでした", ex);
            _app.ShowBalloon("画面を撮れませんでした。", isWarning: true);
        }
    }

    /// <summary>撮影画面で範囲が決まったとき。</summary>
    internal void CompleteRegion(CaptureOverlay overlay, Drawing.Rectangle pixels, CaptureMode mode)
    {
        if (!IsOpen) return;
        Drawing.Bitmap? cropped = null;
        try
        {
            cropped = overlay.Screenshot.Clone(pixels, overlay.Screenshot.PixelFormat);
        }
        catch (Exception ex)
        {
            Log.Error("切り取りに失敗", ex);
        }
        var screen = Forms.Screen.FromRectangle(RectangleOnScreen(overlay, pixels));
        CloseAll();

        if (cropped == null) return;
        using (cropped)
        {
            if (mode == CaptureMode.Text) _ = FinishTextAsync(cropped, screen);
            else _ = FinishAsync(cropped, screen);
        }
    }

    private static byte[] ToPng(Drawing.Bitmap bmp)
    {
        using var ms = new MemoryStream();
        bmp.Save(ms, Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }

    /// <summary>テキスト読み取り：文字だけをクリップボードと履歴に入れる（画像は保存しない）。</summary>
    private async Task FinishTextAsync(Drawing.Bitmap bmp, Forms.Screen screen)
    {
        var png = ToPng(bmp); // await より前に済ませる（bmp は呼び出し元で破棄される）
        var outcome = await OcrService.RecognizeAsync(png, _app.Settings.OcrLanguage);

        if (!outcome.Success)
        {
            CaptureToast.ShowText(_app, "文字を読み取れませんでした", outcome.Error ?? "", screen, isError: true);
            return;
        }
        if (outcome.Text.Length == 0)
        {
            CaptureToast.ShowText(_app, "文字が見つかりませんでした", "もう少し広めに囲むか、文字を大きく表示してから試してください。",
                screen, isError: true);
            return;
        }

        var copied = _app.SetClipboardText(outcome.Text);
        _app.Store.AddText(outcome.Text, HistoryStore.HashOf(outcome.Text), "テキスト読み取り");
        CaptureToast.ShowText(_app, copied ? "文字を読み取ってコピーしました" : "文字を読み取って履歴に入れました",
            outcome.Text, screen);
    }

    internal void Cancel() => CloseAll();

    private void CloseAll()
    {
        if (_overlays == null) return;
        var list = _overlays;
        _overlays = null;
        foreach (var o in list)
        {
            o.Close();
            o.Screenshot.Dispose();
        }
    }

    private static Drawing.Rectangle RectangleOnScreen(CaptureOverlay overlay, Drawing.Rectangle pixels) =>
        new(overlay.Bounds.X + pixels.X, overlay.Bounds.Y + pixels.Y, pixels.Width, pixels.Height);

    private static Drawing.Bitmap CaptureScreen(Drawing.Rectangle bounds)
    {
        var bmp = new Drawing.Bitmap(bounds.Width, bounds.Height, Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Drawing.Graphics.FromImage(bmp);
        // CopyFromScreen は SourceCopy | CaptureBlt の組み合わせを受け付けない。
        // Windows 10 以降は画面が合成されているので、SourceCopy だけで半透明のウィンドウも写る。
        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, Drawing.CopyPixelOperation.SourceCopy);
        return bmp;
    }

    /// <summary>保存・クリップボード・履歴・通知。</summary>
    private async Task FinishAsync(Drawing.Bitmap bmp, Forms.Screen screen)
    {
        var png = ToPng(bmp);

        // 1) ファイルに保存
        string? savedPath = null;
        try
        {
            savedPath = await SaveFileAsync(png);
        }
        catch (Exception ex)
        {
            Log.Error("スクリーンショットの保存に失敗", ex);
            _app.ShowBalloon("スクリーンショットをファイルに保存できませんでした（クリップボードと履歴には入れます）。",
                isWarning: true);
        }

        // 2) クリップボードへ
        var copied = _app.SetClipboardImage(png);

        // 3) 履歴へ（自分で入れたクリップボードの変化は無視しているので、ここで直接入れる）
        try
        {
            await _app.Store.AddImageAsync(png, HistoryStore.HashOf(png), "スクリーンショット");
        }
        catch (Exception ex)
        {
            Log.Error("履歴への追加に失敗", ex);
        }

        // 4) 通知
        var message = copied ? "コピーしました" : "履歴に入れました";
        CaptureToast.ShowFor(_app, png, message, savedPath, screen);
    }

    private async Task<string> SaveFileAsync(byte[] png)
    {
        var folder = _app.Settings.ResolveScreenshotFolder();
        Directory.CreateDirectory(folder);

        var baseName = $"スクリーンショット {DateTime.Now:yyyy-MM-dd HHmmss}";
        var path = Path.Combine(folder, baseName + ".png");
        for (var i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{baseName} ({i}).png");

        await File.WriteAllBytesAsync(path, png);
        return path;
    }
}
