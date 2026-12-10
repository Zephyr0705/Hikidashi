using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Hikidashi;

/// <summary>
/// 設定（%LOCALAPPDATA%\Hikidashi\settings.json）。
/// 設定画面は段階3で作る。それまではファイルを直接書き換えて変更する。
/// </summary>
public sealed class AppSettings
{
    /// <summary>クリップボード画面を開くキー。例："Ctrl+Alt+V"、"Win+Shift+V"。空なら使わない。</summary>
    public string PanelHotkey { get; set; } = "Ctrl+Alt+V";

    /// <summary>撮影画面を開くキー。</summary>
    public string CaptureHotkey { get; set; } = "Ctrl+Alt+S";

    /// <summary>全画面撮影（撮影画面を出さずにすぐ撮る）のキー。</summary>
    public string FullScreenHotkey { get; set; } = "";

    /// <summary>範囲切り取りのキー。</summary>
    public string RegionHotkey { get; set; } = "";

    /// <summary>テキスト読み取りのキー（段階4で使う）。</summary>
    public string TextReadHotkey { get; set; } = "";

    /// <summary>初回の案内（ショートカット・自動起動を聞く画面）を出し終えた。</summary>
    public bool WelcomeDone { get; set; }

    /// <summary>ほかの場所をクリックしても、パネルを出したままにする。</summary>
    public bool KeepPanelOpen { get; set; } = true;

    // ───────────── 貼り方 ─────────────

    /// <summary>テキストと画像が混ざっているとき、いつもこの貼り方にする（null ならポップアップで選ぶ）。</summary>
    public PasteMode? PasteAlwaysMode { get; set; }

    /// <summary>前回ポップアップで選んだ貼り方（次に開いたとき最初から選んでおく）。</summary>
    public PasteMode LastPasteMode { get; set; } = PasteMode.Combined;

    /// <summary>ドラッグで渡すときの貼り方（パネル上部で選ぶ）。</summary>
    public PasteMode DragPasteMode { get; set; } = PasteMode.Combined;

    /// <summary>パネルで選んだ項目を貼るキー（1件ならそのまま貼り、複数なら一覧を出す）。</summary>
    public string PanelPasteKey { get; set; } = "Enter";

    /// <summary>パネルで「貼り方を選ぶ」ポップアップを出すキー。</summary>
    public string PanelChooseKey { get; set; } = "Shift+Enter";

    /// <summary>ポップアップの操作キー（WPF の Key の名前）。</summary>
    public string PopupKeyUp { get; set; } = "Up";
    public string PopupKeyDown { get; set; } = "Down";
    public string PopupKeyOk { get; set; } = "Enter";
    public string PopupKeyCancel { get; set; } = "Escape";

    /// <summary>貼り付けの一覧の操作キー（"Ctrl+V" のような形。修飾キーなしでもよい）。</summary>
    public string PickerKeyUp { get; set; } = "Ctrl+Up";
    public string PickerKeyDown { get; set; } = "Ctrl+Down";
    public string PickerKeyPaste { get; set; } = "Ctrl+V";
    public string PickerKeyCopy { get; set; } = "Ctrl+C";
    public string PickerKeyPasteAll { get; set; } = "Ctrl+Enter";
    public string PickerKeyClose { get; set; } = "Escape";

    /// <summary>パネル左の「テキスト読み取り・翻訳」欄を出す。</summary>
    public bool ShowSidePane { get; set; } = true;

    /// <summary>背景の不透明度（%。文字や画像は薄くならない）。</summary>
    public int PanelOpacity { get; set; } = 100;
    public int PickerOpacity { get; set; } = 100;
    public int PastePopupOpacity { get; set; } = 100;

    /// <summary>不透明度の % を 0〜1 にする（薄すぎて見えなくならないよう 20% 以上）。</summary>
    public static double OpacityOf(int percent) => Math.Clamp(percent, 20, 100) / 100.0;

    /// <summary>色に不透明度をかけたブラシ。</summary>
    public static System.Windows.Media.SolidColorBrush BackgroundBrush(byte r, byte g, byte b, int percent) =>
        new(System.Windows.Media.Color.FromArgb((byte)Math.Round(255 * OpacityOf(percent)), r, g, b));

    /// <summary>一覧でホイール・番号キーと組み合わせるキー（"Ctrl" / "Shift" / "Alt" / "" = 使わない）。</summary>
    public string PickerWheelModifier { get; set; } = "Ctrl";

    // ───────────── 翻訳 ─────────────

    /// <summary>翻訳エンジン。初期値は Ollama（PC の外に出さない）。</summary>
    public TranslationEngine TranslationEngine { get; set; } = TranslationEngine.Ollama;

    /// <summary>元の言語。"auto" で自動判定。</summary>
    public string TranslateFrom { get; set; } = "auto";

    /// <summary>訳す先の言語。</summary>
    public string TranslateTo { get; set; } = "ja";

    public string OllamaUrl { get; set; } = "http://localhost:11434";

    /// <summary>Ollama のモデル。空ならインストール済みの最初のモデルを使う。</summary>
    public string OllamaModel { get; set; } = "";

    public string ClaudeModel { get; set; } = "claude-opus-5-5";

    public string OpenAIModel { get; set; } = "gpt-4o-mini";

    /// <summary>AI（Ollama・Claude・ChatGPT）への追加の指示。例：「です・ます調で」。</summary>
    public string TranslationInstruction { get; set; } = "";

    /// <summary>外部サービスに送る前に確認を出す。</summary>
    public bool ConfirmExternalSend { get; set; } = true;

    /// <summary>文字の読み取り（OCR）の言語。空なら Windows の言語設定に合わせる。例："ja"、"en-US"。</summary>
    public string? OcrLanguage { get; set; }

    /// <summary>スクリーンショットの保存先。空なら ピクチャ\Screenshots。</summary>
    public string? ScreenshotFolder { get; set; }

    public string ResolveScreenshotFolder() =>
        string.IsNullOrWhiteSpace(ScreenshotFolder)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots")
            : Environment.ExpandEnvironmentVariables(ScreenshotFolder);

    public string GetHotkey(HotkeyAction action) => action switch
    {
        HotkeyAction.OpenPanel => PanelHotkey,
        HotkeyAction.OpenCapture => CaptureHotkey,
        HotkeyAction.FullScreen => FullScreenHotkey,
        HotkeyAction.Region => RegionHotkey,
        HotkeyAction.TextRead => TextReadHotkey,
        _ => "",
    };

    public void SetHotkey(HotkeyAction action, string value)
    {
        switch (action)
        {
            case HotkeyAction.OpenPanel: PanelHotkey = value; break;
            case HotkeyAction.OpenCapture: CaptureHotkey = value; break;
            case HotkeyAction.FullScreen: FullScreenHotkey = value; break;
            case HotkeyAction.Region: RegionHotkey = value; break;
            case HotkeyAction.TextRead: TextReadHotkey = value; break;
        }
    }

    /// <summary>履歴の保存先。空なら %LOCALAPPDATA%\Hikidashi\History。</summary>
    public string? HistoryFolder { get; set; }

    /// <summary>ごみ箱に入れたものを残しておく日数。過ぎたら起動時に完全に削除する。</summary>
    public int TrashRetentionDays { get; set; } = 30;

    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hikidashi");

    private static string FilePath => Path.Combine(AppDataDir, "settings.json");

    public string ResolveHistoryFolder() =>
        string.IsNullOrWhiteSpace(HistoryFolder)
            ? Path.Combine(AppDataDir, "History")
            : Environment.ExpandEnvironmentVariables(HistoryFolder);

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions);
                if (s != null) return s;
            }
        }
        catch (Exception ex)
        {
            Log.Error("設定の読み込みに失敗", ex);
        }

        var created = new AppSettings();
        created.Save();
        return created;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex)
        {
            Log.Error("設定の保存に失敗", ex);
        }
    }
}

/// <summary>ショートカットキーで呼び出す操作。値はホットキーの ID として使う。</summary>
public enum HotkeyAction
{
    OpenPanel = 1,
    OpenCapture = 2,
    FullScreen = 3,
    Region = 4,
    TextRead = 5,
}

public enum HotkeyStatus
{
    /// <summary>設定なし。</summary>
    None,
    /// <summary>登録できた。</summary>
    Ok,
    /// <summary>ほかのアプリが使っている。</summary>
    InUse,
    /// <summary>このアプリのほかの操作と同じキー。</summary>
    Duplicate,
    /// <summary>キーとして読めない。</summary>
    Invalid,
}

public sealed record HotkeyChangeResult(HotkeyStatus Status, HotkeyAction? DuplicateOf);

internal static class Log
{
    public static void Error(string message, Exception? ex = null)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.AppDataDir);
            File.AppendAllText(Path.Combine(AppSettings.AppDataDir, "error.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{(ex != null ? Environment.NewLine + ex : "")}{Environment.NewLine}");
        }
        catch
        {
            // ログが書けなくても動作は止めない
        }
    }
}
