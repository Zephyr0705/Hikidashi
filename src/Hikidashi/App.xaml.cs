using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Hikidashi;

public partial class App : Application
{
    private Mutex? _mutex;
    private MessageWindow? _messages;
    private TrayIcon? _tray;
    private PanelWindow? _panel;
    private readonly SemaphoreSlim _captureGate = new(1, 1);
    private DateTime _ignoreClipboardUntil = DateTime.MinValue;
    private bool _paused;

    public AppSettings Settings { get; private set; } = null!;
    public HistoryStore Store { get; private set; } = null!;

    /// <summary>複数の項目の貼り付け・ドラッグ・順番に貼る。</summary>
    public PasteService Paster { get; private set; } = null!;

    public bool Paused
    {
        get => _paused;
        set
        {
            _paused = value;
            if (_panel != null) _panel.ViewModel.Paused = value;
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, "Hikidashi.SingleInstance.7d2f5c0e", out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("Hikidashi はすでに起動しています。タスクトレイのアイコンから使えます。",
                "Hikidashi", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("予期しないエラー", args.Exception);
            args.Handled = true;
        };

        Settings = AppSettings.Load();
        Store = new HistoryStore(Settings.ResolveHistoryFolder());
        Store.PurgeExpired(Settings.TrashRetentionDays);
        Paster = new PasteService(this);
        PasteService.CleanupTemp();
        _panel = new PanelWindow(this);
        _tray = new TrayIcon(this);
        _capture = new CaptureController(this);

        _messages = new MessageWindow();
        _messages.ClipboardUpdated += OnClipboardUpdated;
        _messages.HotkeyPressed += id => RunHotkey((HotkeyAction)id);

        if (!_messages.StartClipboardListener())
        {
            _tray.ShowBalloon("クリップボードの監視を開始できませんでした。", isWarning: true);
        }

        RegisterAllHotkeys();
        var failed = HotkeyActions.Where(a => GetHotkeyStatus(a) == HotkeyStatus.InUse).ToList();
        if (failed.Count == 0)
        {
            var hints = new List<string>();
            if (Settings.PanelHotkey != "") hints.Add($"{Settings.PanelHotkey}：クリップボード画面");
            if (Settings.CaptureHotkey != "") hints.Add($"{Settings.CaptureHotkey}：撮影");
            _tray.ShowBalloon("起動しました。" + (hints.Count > 0 ? string.Join("　", hints) : ""));
        }
        else
        {
            _tray.ShowBalloon(
                "次のショートカットキーを登録できませんでした（ほかのアプリが使っています）：" +
                string.Join("、", failed.Select(a => $"{HotkeyLabel(a)}（{Settings.GetHotkey(a)}）")) +
                "。設定画面で変更できます。", isWarning: true);
        }

        Shortcuts.RepairBroken();
        if (!Settings.WelcomeDone)
        {
            var welcome = new WelcomeWindow(this);
            welcome.Show();
            welcome.Activate();
        }
    }

    // ───────────── ショートカットキー ─────────────

    /// <summary>設定画面に並べる順。テキスト読み取りは段階4で有効にする。</summary>
    public static readonly HotkeyAction[] HotkeyActions =
    {
        HotkeyAction.OpenCapture,
        HotkeyAction.FullScreen,
        HotkeyAction.Region,
        HotkeyAction.TextRead,
        HotkeyAction.OpenPanel,
    };

    public static bool IsHotkeyActionAvailable(HotkeyAction action) => true;

    public static string HotkeyLabel(HotkeyAction action) => action switch
    {
        HotkeyAction.OpenCapture => "撮影画面を開く",
        HotkeyAction.FullScreen => "全画面撮影",
        HotkeyAction.Region => "範囲切り取り",
        HotkeyAction.TextRead => "テキスト読み取り",
        HotkeyAction.OpenPanel => "クリップボード画面を開く",
        _ => action.ToString(),
    };

    private readonly Dictionary<HotkeyAction, HotkeyStatus> _hotkeyStatus = new();
    private CaptureController? _capture;

    public HotkeyStatus GetHotkeyStatus(HotkeyAction action) =>
        _hotkeyStatus.GetValueOrDefault(action, HotkeyStatus.None);

    private void RegisterAllHotkeys()
    {
        _messages!.UnregisterAllHotkeys();
        _hotkeyStatus.Clear();
        foreach (var action in HotkeyActions)
        {
            var text = Settings.GetHotkey(action);
            if (string.IsNullOrWhiteSpace(text) || !IsHotkeyActionAvailable(action))
            {
                _hotkeyStatus[action] = HotkeyStatus.None;
                continue;
            }
            if (!HotkeyFormat.TryParse(text, out _, out _))
            {
                _hotkeyStatus[action] = HotkeyStatus.Invalid;
                continue;
            }
            _hotkeyStatus[action] = _messages.RegisterHotkey((int)action, text) ? HotkeyStatus.Ok : HotkeyStatus.InUse;
        }
    }

    /// <summary>キーを変える。登録できたときだけ保存する。</summary>
    public HotkeyChangeResult ChangeHotkey(HotkeyAction action, string text)
    {
        text = text.Trim();
        if (text != "")
        {
            if (!HotkeyFormat.TryParse(text, out _, out _)) return new(HotkeyStatus.Invalid, null);

            var dup = HotkeyActions.FirstOrDefault(a =>
                a != action && Settings.GetHotkey(a) != "" && HotkeyFormat.SameKey(Settings.GetHotkey(a), text));
            if (dup != default) return new(HotkeyStatus.Duplicate, dup);

            // 今の自分の登録を外してから、空いているか確かめる
            _messages!.UnregisterHotkey((int)action);
            if (!_messages.IsHotkeyFree(text))
            {
                RegisterAllHotkeys(); // 元に戻す
                return new(HotkeyStatus.InUse, null);
            }
        }

        Settings.SetHotkey(action, text);
        Settings.Save();
        RegisterAllHotkeys();
        return new(GetHotkeyStatus(action), null);
    }

    /// <summary>設定画面でキーを入力している間は、登録を外しておく（押したキーが横取りされないように）。</summary>
    public void SuspendHotkeys() => _messages?.UnregisterAllHotkeys();

    public void ResumeHotkeys()
    {
        if (_messages != null) RegisterAllHotkeys();
    }

    private void RunHotkey(HotkeyAction action)
    {
        switch (action)
        {
            case HotkeyAction.OpenPanel:
                TogglePanel();
                break;
            case HotkeyAction.OpenCapture:
            case HotkeyAction.Region:
                StartCapture(CaptureMode.Region);
                break;
            case HotkeyAction.TextRead:
                StartCapture(CaptureMode.Text);
                break;
            case HotkeyAction.FullScreen:
                CaptureFullScreen();
                break;
        }
    }

    // ───────────── 撮影 ─────────────

    public void StartCapture() => StartCapture(CaptureMode.Region);

    public void StartCapture(CaptureMode mode)
    {
        _panel?.HideForCapture();
        _capture?.OpenOverlay(mode);
    }

    public void CaptureFullScreen()
    {
        _panel?.HideForCapture();
        _capture?.CaptureFullScreenNow();
    }

    public void ShowBalloon(string text, bool isWarning = false) => _tray?.ShowBalloon(text, isWarning);

    protected override void OnExit(ExitEventArgs e)
    {
        Paster?.Sequence.Stop();
        _messages?.Dispose();
        _tray?.Dispose();
        if (_mutex != null)
        {
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }

    public void TogglePanel() => _panel?.Toggle();

    /// <param name="previousWindow">貼り付け先にするウィンドウ（通知から開くときなど）。</param>
    public void ShowPanel(IntPtr previousWindow = default) => _panel?.ShowPanel(previousWindow);

    private SettingsWindow? _settings;

    public void ShowSettings()
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow(this);
            _settings.Closed += (_, _) => _settings = null;
        }
        if (!_settings.IsVisible) _settings.Show();
        if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
        _settings.Activate();
    }

    /// <summary>
    /// 確認を出してから、項目をごみ箱へ移す。
    /// protectPinned が true のとき（日・週・期間の削除）、ピン留めは「ピン留めも消す」を選んだときだけ消す。
    /// </summary>
    public TrashBatch? ConfirmAndDelete(Window? owner, IReadOnlyList<ClipItem> items, string label, bool protectPinned)
    {
        if (items.Count == 0) return null;

        var pinned = protectPinned ? items.Count(i => i.Pinned) : 0;
        var note = Settings.TrashRetentionDays > 0
            ? $"削除したものはごみ箱に入り、{Settings.TrashRetentionDays} 日間は元に戻せます。"
            : "";
        if (!ConfirmDialog.Ask(owner, $"{label}の {items.Count} 件を削除しますか？", note, pinned, out var includePinned))
            return null;

        var targets = pinned > 0 && !includePinned ? items.Where(i => !i.Pinned).ToList() : items;
        if (targets.Count == 0) return null;

        var batch = Store.Delete(targets, $"{label}　{targets.Count} 件");

        // 保存期間 0 日のときは、ごみ箱に残さずすぐ消す
        if (batch != null && Settings.TrashRetentionDays <= 0)
        {
            Store.Purge(batch);
            return null;
        }
        return batch;
    }

    public void OpenHistoryFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Store.Root}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Error("履歴フォルダを開けませんでした", ex);
        }
    }

    // ───────────── クリップボード → 履歴 ─────────────

    private async void OnClipboardUpdated()
    {
        if (DateTime.UtcNow < _ignoreClipboardUntil) return; // 自分で入れたもの
        Paster.Sequence.OnExternalClipboardChange(); // ほかでコピーしたら「順番に貼る」は終わり
        if (Paused) return;

        var source = GetClipboardOwnerName();
        await _captureGate.WaitAsync();
        try
        {
            await CaptureClipboardAsync(source);
        }
        catch (Exception ex)
        {
            Log.Error("クリップボードの読み取りに失敗", ex);
        }
        finally
        {
            _captureGate.Release();
        }
    }

    private async Task CaptureClipboardAsync(string? source)
    {
        // ほかのアプリがクリップボードを開いたままのことがあるので、少し待って何度か試す
        IDataObject? data = null;
        for (var i = 0; i < 8 && data == null; i++)
        {
            try
            {
                data = Clipboard.GetDataObject();
            }
            catch (COMException)
            {
                await Task.Delay(60);
            }
        }
        if (data == null || ShouldExclude(data)) return;

        if (data.GetDataPresent(DataFormats.UnicodeText, true))
        {
            if (data.GetData(DataFormats.UnicodeText, true) is not string text || text.Length == 0) return;
            var hash = HistoryStore.HashOf(text);
            if (Store.Latest?.Hash == hash) return; // 直前と同じなら入れない
            Store.AddText(text, hash, source);
            return;
        }

        byte[]? png = null;
        if (data.GetDataPresent("PNG") && data.GetData("PNG") is MemoryStream pngStream)
        {
            png = pngStream.ToArray();
        }
        else if (data.GetDataPresent(DataFormats.Bitmap) || data.GetDataPresent(DataFormats.Dib))
        {
            // WPF の GetImage は形式によって黒くなることがあるので、WinForms 側で読む
            var image = System.Windows.Forms.Clipboard.GetImage();
            if (image != null)
            {
                png = await Task.Run(() =>
                {
                    using (image)
                    using (var ms = new MemoryStream())
                    {
                        image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        return ms.ToArray();
                    }
                });
            }
        }

        if (png == null || png.Length == 0) return;
        var imageHash = HistoryStore.HashOf(png);
        if (Store.Latest?.Hash == imageHash) return;
        await Store.AddImageAsync(png, imageHash, source);
    }

    /// <summary>
    /// パスワード管理ソフトなどが付ける「履歴に残さないで」という印を見る。
    /// </summary>
    private static bool ShouldExclude(IDataObject data)
    {
        try
        {
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return true;
            if (data.GetDataPresent("Clipboard Viewer Ignore")) return true;
            if (data.GetDataPresent("CanIncludeInClipboardHistory")
                && data.GetData("CanIncludeInClipboardHistory") is MemoryStream ms
                && ms.Length >= 4)
            {
                var buf = new byte[4];
                ms.Position = 0;
                ms.ReadExactly(buf);
                if (BitConverter.ToInt32(buf) == 0) return true;
            }
        }
        catch (Exception ex)
        {
            Log.Error("除外の判定に失敗", ex);
        }
        return false;
    }

    private static string? GetClipboardOwnerName()
    {
        try
        {
            var owner = Native.GetClipboardOwner();
            if (owner == IntPtr.Zero) return null;
            Native.GetWindowThreadProcessId(owner, out var pid);
            if (pid == 0 || pid == Environment.ProcessId) return null;
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch
        {
            return null;
        }
    }

    // ───────────── 履歴 → クリップボード ─────────────

    /// <summary>項目を今のクリップボードに入れる。</summary>
    public bool CopyToClipboard(ClipItem item)
    {
        try
        {
            if (item.Kind == ClipKind.Text)
                return SetClipboard(new DataObject(DataFormats.UnicodeText, item.Text ?? ""));
            return SetClipboardImage(File.ReadAllBytes(Store.GetImagePath(item)));
        }
        catch (Exception ex)
        {
            Log.Error("クリップボードへのコピーに失敗", ex);
            _tray?.ShowBalloon("クリップボードにコピーできませんでした。", isWarning: true);
            return false;
        }
    }

    /// <summary>テキストをクリップボードに入れる。</summary>
    public bool SetClipboardText(string text)
    {
        try
        {
            return SetClipboard(new DataObject(DataFormats.UnicodeText, text));
        }
        catch (Exception ex)
        {
            Log.Error("クリップボードへのコピーに失敗", ex);
            _tray?.ShowBalloon("クリップボードにコピーできませんでした。", isWarning: true);
            return false;
        }
    }

    /// <summary>
    /// 履歴の画像から文字を読み取り、テキストとして履歴に追加する。
    /// </summary>
    public async Task<OcrOutcome> ReadTextFromItemAsync(ClipItem item, bool addToHistory = true)
    {
        if (item.Kind != ClipKind.Image) return OcrOutcome.Fail("画像ではありません。");
        byte[] png;
        try
        {
            png = await File.ReadAllBytesAsync(Store.GetImagePath(item));
        }
        catch (Exception ex)
        {
            Log.Error("画像を読み込めませんでした", ex);
            return OcrOutcome.Fail("画像ファイルを読み込めませんでした。");
        }

        var outcome = await OcrService.RecognizeAsync(png, Settings.OcrLanguage);
        if (addToHistory && outcome.Success && outcome.Text.Length > 0)
            Store.AddText(outcome.Text, HistoryStore.HashOf(outcome.Text), "文字読み取り");
        return outcome;
    }

    /// <summary>PNG 画像をクリップボードに入れる。</summary>
    public bool SetClipboardImage(byte[] png)
    {
        try
        {
            var frame = BitmapFrame.Create(new MemoryStream(png),
                BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var obj = new DataObject();
            obj.SetImage(frame);
            obj.SetData("PNG", new MemoryStream(png)); // 透明部分を保ったまま貼れるアプリ向け
            return SetClipboard(obj);
        }
        catch (Exception ex)
        {
            Log.Error("クリップボードへのコピーに失敗", ex);
            _tray?.ShowBalloon("クリップボードにコピーできませんでした。", isWarning: true);
            return false;
        }
    }

    /// <summary>形式を自分で組み立てたデータ（ファイルなど）をクリップボードに入れる。</summary>
    public bool SetClipboardObject(DataObject obj)
    {
        try
        {
            return SetClipboard(obj);
        }
        catch (Exception ex)
        {
            Log.Error("クリップボードへのコピーに失敗", ex);
            _tray?.ShowBalloon("クリップボードにコピーできませんでした。", isWarning: true);
            return false;
        }
    }

    private bool SetClipboard(DataObject obj)
    {
        // 自分で入れた変化を履歴に重ねて入れないようにする
        _ignoreClipboardUntil = DateTime.UtcNow.AddMilliseconds(1000);
        Clipboard.SetDataObject(obj, true);
        _ignoreClipboardUntil = DateTime.UtcNow.AddMilliseconds(500);
        return true;
    }
}
