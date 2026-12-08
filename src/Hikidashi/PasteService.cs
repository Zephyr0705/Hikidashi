using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hikidashi;

/// <summary>複数の項目の貼り方。</summary>
public enum PasteMode
{
    /// <summary>まとめて貼る（1つずつ自動で貼り、間に改行を入れる）。</summary>
    Combined,
    /// <summary>テキストだけ（改行でつないで1回で貼る）。</summary>
    TextOnly,
    /// <summary>画像だけ（1枚ずつ自動で貼る）。</summary>
    ImageOnly,
    /// <summary>ファイルとして（テキストは .txt、画像は .png）。</summary>
    Files,
    /// <summary>1枚の画像にまとめる。</summary>
    SingleImage,
    /// <summary>順番に貼る（Ctrl+V を押すたびに次の項目）。</summary>
    Sequential,
}

public static class PasteModes
{
    public static readonly PasteMode[] All =
    {
        PasteMode.Combined, PasteMode.TextOnly, PasteMode.ImageOnly,
        PasteMode.Files, PasteMode.SingleImage, PasteMode.Sequential,
    };

    /// <summary>ドラッグで選べる貼り方（「順番に貼る」はドラッグではできない）。</summary>
    public static readonly PasteMode[] ForDrag =
    {
        PasteMode.Combined, PasteMode.TextOnly, PasteMode.ImageOnly, PasteMode.Files, PasteMode.SingleImage,
    };

    public static string Label(PasteMode mode) => mode switch
    {
        PasteMode.Combined => "まとめて貼る",
        PasteMode.TextOnly => "テキストだけ",
        PasteMode.ImageOnly => "画像だけ",
        PasteMode.Files => "ファイルとして",
        PasteMode.SingleImage => "1枚の画像にまとめる",
        PasteMode.Sequential => "順番に貼る",
        _ => mode.ToString(),
    };

    /// <summary>パネル上部のボタン用の短い名前。</summary>
    public static string ShortLabel(PasteMode mode) => mode switch
    {
        PasteMode.Combined => "まとめて",
        PasteMode.TextOnly => "テキストだけ",
        PasteMode.ImageOnly => "画像だけ",
        PasteMode.Files => "ファイル",
        PasteMode.SingleImage => "1枚の画像",
        PasteMode.Sequential => "順番に",
        _ => mode.ToString(),
    };

    public static string Description(PasteMode mode) => mode switch
    {
        PasteMode.Combined => "選んだ順に全部貼る（間に改行）",
        PasteMode.TextOnly => "テキストを改行でつないで貼る",
        PasteMode.ImageOnly => "画像を1枚ずつ貼る",
        PasteMode.Files => "テキストは .txt、画像は .png として貼る",
        PasteMode.SingleImage => "テキストと画像を縦に並べた1枚の画像",
        PasteMode.Sequential => "Ctrl+V を押すたびに次の項目",
        _ => "",
    };
}

/// <summary>複数の項目を貼る・ドラッグで渡す。</summary>
public sealed class PasteService
{
    private const string TempRootName = "Hikidashi";

    private readonly App _app;
    private bool _busy;

    public PasteService(App app)
    {
        _app = app;
        Sequence = new SequentialPaster(app);
    }

    public SequentialPaster Sequence { get; }

    private HistoryStore Store => _app.Store;

    /// <summary>
    /// 前面のアプリ（貼り付け先）に貼る。呼ぶ前に貼り付け先を前面に戻しておくこと。
    /// </summary>
    public async Task PasteAsync(IReadOnlyList<ClipItem> items, PasteMode mode)
    {
        if (items.Count == 0 || _busy) return;
        Sequence.Stop();
        _busy = true;
        try
        {
            switch (mode)
            {
                case PasteMode.Combined:
                    await PasteEachAsync(items, withSeparators: true);
                    break;

                case PasteMode.TextOnly:
                    var text = JoinTexts(items);
                    if (text.Length == 0) { _app.ShowBalloon("テキストがありません。"); break; }
                    if (_app.SetClipboardText(text)) Native.SendCtrlV();
                    break;

                case PasteMode.ImageOnly:
                    var images = items.Where(i => i.Kind == ClipKind.Image).ToList();
                    if (images.Count == 0) { _app.ShowBalloon("画像がありません。"); break; }
                    await PasteEachAsync(images, withSeparators: false);
                    break;

                case PasteMode.Files:
                    var files = await Task.Run(() => WriteFiles(items));
                    if (files.Count > 0 && _app.SetClipboardObject(FileDropData(files))) Native.SendCtrlV();
                    break;

                case PasteMode.SingleImage:
                    var png = RenderSingleImage(items);
                    if (png != null && _app.SetClipboardImage(png)) Native.SendCtrlV();
                    break;

                case PasteMode.Sequential:
                    await Sequence.StartAsync(items);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"貼り付けに失敗（{mode}）", ex);
            _app.ShowBalloon("貼り付けできませんでした。", isWarning: true);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>1つずつクリップボードに入れて Ctrl+V を送る。</summary>
    private async Task PasteEachAsync(IReadOnlyList<ClipItem> items, bool withSeparators)
    {
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            bool ok;
            if (item.Kind == ClipKind.Text)
            {
                var text = item.Text ?? "";
                if (withSeparators)
                {
                    // 項目の間に改行を入れる。画像の前後の改行もテキスト側に付ける
                    if (i > 0) text = "\r\n" + text;
                    if (i + 1 < items.Count && items[i + 1].Kind == ClipKind.Image) text += "\r\n";
                }
                ok = _app.SetClipboardText(text);
            }
            else
            {
                if (withSeparators && i > 0 && items[i - 1].Kind == ClipKind.Image)
                {
                    // 画像が続くときは、間に改行を貼る
                    if (_app.SetClipboardText("\r\n"))
                    {
                        Native.SendCtrlV();
                        await Task.Delay(250);
                    }
                }
                ok = _app.CopyToClipboard(item);
            }
            if (!ok) return;

            Native.SendCtrlV();
            // 貼り付け先がクリップボードを読み終わるまで待つ（画像は時間がかかる）
            await Task.Delay(item.Kind == ClipKind.Image ? 600 : 300);
        }
    }

    private static string JoinTexts(IEnumerable<ClipItem> items) =>
        string.Join("\r\n", items.Where(i => i.Kind == ClipKind.Text).Select(i => i.Text ?? ""));

    // ───────────── ドラッグ ─────────────

    /// <summary>ドラッグで渡すデータを作る。</summary>
    public DataObject? BuildDragData(IReadOnlyList<ClipItem> items, PasteMode mode)
    {
        if (items.Count == 0) return null;

        var hasText = items.Any(i => i.Kind == ClipKind.Text);
        var hasImage = items.Any(i => i.Kind == ClipKind.Image);
        // テキストだけ・画像だけを選んでいるときは、貼り方の設定に関係なくそのまま渡す
        if (!hasImage) mode = mode == PasteMode.Files ? PasteMode.Files : PasteMode.TextOnly;
        else if (!hasText) mode = mode is PasteMode.Files or PasteMode.SingleImage ? mode : PasteMode.ImageOnly;
        if (mode == PasteMode.Sequential) mode = PasteMode.Combined;

        try
        {
            switch (mode)
            {
                case PasteMode.TextOnly:
                {
                    var text = JoinTexts(items);
                    return text.Length == 0 ? null : new DataObject(DataFormats.UnicodeText, text);
                }
                case PasteMode.ImageOnly:
                {
                    var images = items.Where(i => i.Kind == ClipKind.Image).ToList();
                    if (images.Count == 1) return ImageData(File.ReadAllBytes(Store.GetImagePath(images[0])));
                    var files = WriteFiles(images);
                    return files.Count == 0 ? null : FileDropData(files);
                }
                case PasteMode.Files:
                {
                    var files = WriteFiles(items);
                    return files.Count == 0 ? null : FileDropData(files);
                }
                case PasteMode.SingleImage:
                {
                    var png = RenderSingleImage(items);
                    return png == null ? null : ImageData(png);
                }
                default: // Combined
                {
                    var obj = new DataObject();
                    obj.SetData(DataFormats.Html, BuildCfHtml(items));
                    obj.SetData(DataFormats.UnicodeText, JoinTexts(items));
                    return obj;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"ドラッグのデータ作成に失敗（{mode}）", ex);
            return null;
        }
    }

    /// <summary>画像1枚（画像として受け取るアプリにも、ファイルとして受け取るアプリにも渡せるように）。</summary>
    private DataObject ImageData(byte[] png)
    {
        var obj = new DataObject();
        var frame = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.OnLoad);
        obj.SetImage(frame);
        obj.SetData("PNG", new MemoryStream(png));
        var dir = NewTempDir();
        var path = Path.Combine(dir, "画像.png");
        File.WriteAllBytes(path, png);
        obj.SetFileDropList(new StringCollection { path });
        return obj;
    }

    /// <summary>
    /// テキストと画像を HTML にする（Word やメールなど、HTML を受け取るアプリ向け）。
    /// 画像は一時フォルダの PNG を指す。
    /// </summary>
    private string BuildCfHtml(IReadOnlyList<ClipItem> items)
    {
        var dir = NewTempDir();
        var body = new StringBuilder();
        var n = 0;
        foreach (var item in items)
        {
            if (item.Kind == ClipKind.Text)
            {
                var lines = (item.Text ?? "").ReplaceLineEndings("\n").Split('\n').Select(WebUtility.HtmlEncode);
                body.Append("<p>").Append(string.Join("<br>", lines)).Append("</p>");
            }
            else
            {
                var path = Path.Combine(dir, $"画像{++n}.png");
                File.Copy(Store.GetImagePath(item), path, overwrite: true);
                body.Append("<p><img src=\"").Append(new Uri(path).AbsoluteUri).Append("\"></p>");
            }
        }
        return CfHtml(body.ToString());
    }

    /// <summary>クリップボードの HTML 形式（先頭に位置の情報が要る）。</summary>
    internal static string CfHtml(string fragment)
    {
        const string header =
            "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string pre = "<html><head><meta charset=\"utf-8\"></head><body><!--StartFragment-->";
        const string post = "<!--EndFragment--></body></html>";

        var headerLen = Encoding.UTF8.GetByteCount(string.Format(header, 0, 0, 0, 0));
        var startHtml = headerLen;
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(pre);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(post);
        return string.Format(header, startHtml, endHtml, startFragment, endFragment) + pre + fragment + post;
    }

    // ───────────── ファイルとして ─────────────

    private static DataObject FileDropData(IReadOnlyList<string> files)
    {
        var obj = new DataObject();
        var list = new StringCollection();
        list.AddRange(files.ToArray());
        obj.SetFileDropList(list);
        // 「コピー」として渡す（貼り付け先で元のファイルが動かされないように）
        obj.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        return obj;
    }

    /// <summary>テキストは .txt、画像は .png として一時フォルダに書き出す。</summary>
    private List<string> WriteFiles(IReadOnlyList<ClipItem> items)
    {
        var dir = NewTempDir();
        var result = new List<string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var baseName = item.Kind == ClipKind.Text ? TextFileName(item.Text ?? "") : $"画像 {item.CreatedAt:yyyy-MM-dd HHmmss}";
            var ext = item.Kind == ClipKind.Text ? ".txt" : ".png";
            var name = baseName + ext;
            for (var k = 2; !used.Add(name); k++) name = $"{baseName} ({k}){ext}";
            var path = Path.Combine(dir, name);

            if (item.Kind == ClipKind.Text)
                File.WriteAllText(path, item.Text ?? "", new UTF8Encoding(true)); // メモ帳以外でも文字化けしないよう BOM 付き
            else
                File.Copy(Store.GetImagePath(item), path, overwrite: true);
            result.Add(path);
        }
        return result;
    }

    /// <summary>テキストの最初の部分をファイル名にする。</summary>
    internal static string TextFileName(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var c in text.Trim())
        {
            if (sb.Length >= 24) break;
            if (c is '\r' or '\n' or '\t') { sb.Append(' '); continue; }
            if (Array.IndexOf(invalid, c) >= 0 || char.IsControl(c)) continue;
            sb.Append(c);
        }
        var name = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), " {2,}", " ").Trim().TrimEnd('.');
        return name.Length == 0 ? "テキスト" : name;
    }

    private static string TempRoot => Path.Combine(Path.GetTempPath(), TempRootName, "paste");

    private static string NewTempDir()
    {
        var dir = Path.Combine(TempRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>1日より前に作った一時ファイルを消す（起動時）。</summary>
    public static void CleanupTemp()
    {
        try
        {
            if (!Directory.Exists(TempRoot)) return;
            foreach (var dir in Directory.GetDirectories(TempRoot))
            {
                if (Directory.GetCreationTime(dir) > DateTime.Now.AddDays(-1)) continue;
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex)
        {
            Log.Error("一時ファイルの削除に失敗", ex);
        }
    }

    // ───────────── 1枚の画像にまとめる ─────────────

    private const double SheetMaxWidth = 1000;
    private const double SheetMinWidth = 480;
    private const double SheetPadding = 20;
    private const double SheetGap = 14;
    private const double SheetMaxHeight = 20000;

    /// <summary>テキストと画像を、白い背景に縦に並べた PNG を作る。</summary>
    public byte[]? RenderSingleImage(IReadOnlyList<ClipItem> items)
    {
        try
        {
            return RenderSheet(items, Store.GetImagePath);
        }
        catch (Exception ex)
        {
            Log.Error("1枚の画像にまとめられませんでした", ex);
            _app.ShowBalloon("1枚の画像にまとめられませんでした。", isWarning: true);
            return null;
        }
    }

    internal static byte[] RenderSheet(IReadOnlyList<ClipItem> items, Func<ClipItem, string> imagePath)
    {
        {
            var bitmaps = new Dictionary<ClipItem, BitmapSource>();
            foreach (var item in items.Where(i => i.Kind == ClipKind.Image))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.UriSource = new Uri(imagePath(item));
                bi.EndInit();
                bi.Freeze();
                bitmaps[item] = bi;
            }

            // 幅：いちばん大きい画像に合わせる（上限あり）。テキストだけなら最小幅
            var contentWidth = Math.Clamp(
                bitmaps.Values.Select(b => (double)b.PixelWidth).DefaultIfEmpty(0).Max(),
                SheetMinWidth - SheetPadding * 2, SheetMaxWidth - SheetPadding * 2);

            var panel = new StackPanel { Width = contentWidth };
            var first = true;
            foreach (var item in items)
            {
                FrameworkElement element;
                if (item.Kind == ClipKind.Text)
                {
                    element = new TextBlock
                    {
                        Text = (item.Text ?? "").TrimEnd(),
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI"),
                        FontSize = 16,
                        LineHeight = 24,
                        Foreground = Brushes.Black,
                    };
                }
                else if (bitmaps.TryGetValue(item, out var bmp))
                {
                    element = new Image
                    {
                        Source = bmp,
                        Stretch = Stretch.Uniform,
                        StretchDirection = StretchDirection.DownOnly,
                        Width = Math.Min(bmp.PixelWidth, contentWidth),
                        HorizontalAlignment = HorizontalAlignment.Left,
                    };
                    RenderOptions.SetBitmapScalingMode(element, BitmapScalingMode.HighQuality);
                }
                else continue;

                element.Margin = new Thickness(0, first ? 0 : SheetGap, 0, 0);
                panel.Children.Add(element);
                first = false;
            }

            var root = new Border
            {
                Background = Brushes.White,
                Padding = new Thickness(SheetPadding),
                Child = panel,
            };
            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
            root.Measure(new Size(contentWidth + SheetPadding * 2, double.PositiveInfinity));
            var size = root.DesiredSize;
            var height = Math.Min(size.Height, SheetMaxHeight);
            root.Arrange(new Rect(0, 0, size.Width, height));
            root.UpdateLayout();

            var rtb = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(height), 96, 96,
                PixelFormats.Pbgra32);
            rtb.Render(root);

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        }
    }
}
