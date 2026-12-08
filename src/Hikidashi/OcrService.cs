using System.IO;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Hikidashi;

/// <summary>読み取りの結果。</summary>
public sealed record OcrOutcome(bool Success, string Text, string? Error)
{
    public static OcrOutcome Fail(string error) => new(false, "", error);
}

/// <summary>
/// Windows に入っている OCR（Windows.Media.Ocr）で画像の文字を読み取る。
/// 文字は PC の外に送らない。
/// </summary>
public static class OcrService
{
    /// <summary>OCR で使える言語（Windows に OCR の言語データが入っているもの）。</summary>
    public static IReadOnlyList<(string Tag, string Name)> AvailableLanguages()
    {
        try
        {
            return OcrEngine.AvailableRecognizerLanguages
                .Select(l => (l.LanguageTag, l.DisplayName))
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Error("OCR の言語一覧を取れませんでした", ex);
            return Array.Empty<(string, string)>();
        }
    }

    private static OcrEngine? CreateEngine(string? languageTag)
    {
        if (!string.IsNullOrWhiteSpace(languageTag))
        {
            try
            {
                var lang = new Language(languageTag);
                if (OcrEngine.IsLanguageSupported(lang)) return OcrEngine.TryCreateFromLanguage(lang);
            }
            catch (Exception ex)
            {
                Log.Error($"OCR の言語「{languageTag}」を使えませんでした", ex);
            }
        }
        // 自動：Windows の言語設定に合わせる
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public static async Task<OcrOutcome> RecognizeAsync(byte[] png, string? languageTag)
    {
        OcrEngine? engine;
        try
        {
            engine = CreateEngine(languageTag);
        }
        catch (Exception ex)
        {
            Log.Error("OCR を準備できませんでした", ex);
            return OcrOutcome.Fail("文字の読み取り機能を準備できませんでした。");
        }
        if (engine == null)
        {
            return OcrOutcome.Fail(
                "文字の読み取りに使える言語がありません。Windows の設定 →「時刻と言語」→「言語と地域」で、" +
                "日本語の「言語のオプション」から「光学式文字認識」を追加してください。");
        }

        try
        {
            using var bitmap = await LoadBitmapAsync(png);
            var result = await engine.RecognizeAsync(bitmap);
            var text = string.Join("\r\n", result.Lines.Select(l => JoinWords(l.Words.Select(w => w.Text))));
            return new OcrOutcome(true, text.Trim(), null);
        }
        catch (Exception ex)
        {
            Log.Error("文字の読み取りに失敗", ex);
            return OcrOutcome.Fail("文字を読み取れませんでした。");
        }
    }

    /// <summary>
    /// PNG → OCR に渡せる形。小さい画像は拡大したほうがよく読めるので、2〜3倍にする。
    /// </summary>
    private static async Task<SoftwareBitmap> LoadBitmapAsync(byte[] png)
    {
        using var stream = new MemoryStream(png).AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);

        var w = decoder.PixelWidth;
        var h = decoder.PixelHeight;
        var max = OcrEngine.MaxImageDimension;

        double scale = 1;
        if (Math.Max(w, h) < 600) scale = 3;
        else if (Math.Max(w, h) < 1200) scale = 2;
        // 大きすぎる画像は縮める（OCR の上限を超えると読めない）
        scale = Math.Min(scale, (double)max / Math.Max(w, h));

        var transform = new BitmapTransform();
        if (Math.Abs(scale - 1) > 0.01)
        {
            transform.ScaledWidth = (uint)Math.Max(1, Math.Round(w * scale));
            transform.ScaledHeight = (uint)Math.Max(1, Math.Round(h * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
        }

        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
    }

    /// <summary>
    /// 単語をつなぐ。Windows の OCR は日本語でも1文字ずつ（単語ごと）に分かれて返ってくるので、
    /// 英数字どうしの間だけ空白を入れる。
    /// </summary>
    private static string JoinWords(IEnumerable<string> words)
    {
        var sb = new StringBuilder();
        foreach (var w in words)
        {
            if (w.Length == 0) continue;
            if (sb.Length > 0 && IsSpaced(sb[^1]) && IsSpaced(w[0])) sb.Append(' ');
            sb.Append(w);
        }
        return sb.ToString();
    }

    /// <summary>空白で区切る文字（ラテン文字・数字など。CJK や全角は区切らない）。</summary>
    private static bool IsSpaced(char c) => c < 0x2E80 && !char.IsWhiteSpace(c);
}
