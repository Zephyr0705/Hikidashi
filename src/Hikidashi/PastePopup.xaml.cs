using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hikidashi;

/// <summary>
/// テキストと画像が混ざっているときに出す「貼り方を選ぶ」ポップアップ。マウスの近くに出る。
/// ↑↓（設定で変更可）で選んで Enter、1〜6 ですぐ決定、クリックでも決定。Esc やほかをクリックでやめる。
/// </summary>
public partial class PastePopup : Window
{
    private static readonly Brush RowBg = Brushes.Transparent;
    private static readonly Brush RowHoverBg = new SolidColorBrush(Color.FromRgb(0x36, 0x36, 0x36));
    private static readonly Brush RowSelectedBg = new SolidColorBrush(Color.FromRgb(0x22, 0x38, 0x5C));
    private static readonly Brush SubText = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));

    private readonly AppSettings _settings;
    private readonly List<Border> _rows = new();
    private readonly Key _keyUp, _keyDown, _keyOk, _keyCancel;
    private int _selected;
    private bool _closing;

    private PastePopup(AppSettings settings, int textCount, int imageCount)
    {
        InitializeComponent();
        _settings = settings;
        Frame.Background = AppSettings.BackgroundBrush(0x26, 0x26, 0x26, settings.PastePopupOpacity);
        _keyUp = ParseKey(settings.PopupKeyUp, Key.Up);
        _keyDown = ParseKey(settings.PopupKeyDown, Key.Down);
        _keyOk = ParseKey(settings.PopupKeyOk, Key.Return);
        _keyCancel = ParseKey(settings.PopupKeyCancel, Key.Escape);

        TitleText.Text = $"貼り方を選ぶ（テキスト {textCount} 件・画像 {imageCount} 件）";
        HintText.Text =
            $"{HotkeyFormat.KeyName(_keyUp)} / {HotkeyFormat.KeyName(_keyDown)}：選ぶ　" +
            $"{HotkeyFormat.KeyName(_keyOk)}：決定　{HotkeyFormat.KeyName(_keyCancel)}：やめる　1〜6：すぐ決定";

        for (var i = 0; i < PasteModes.All.Length; i++) _rows.Add(CreateRow(i, PasteModes.All[i]));
        _selected = Math.Max(0, Array.IndexOf(PasteModes.All, settings.LastPasteMode));
        UpdateRows();

        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PlaceNearCursor);
    }

    public PasteMode? Result { get; private set; }

    /// <summary>ポップアップを出して、選んだ貼り方を返す（やめたら null）。結果は設定に保存する。</summary>
    public static PasteMode? Ask(AppSettings settings, int textCount, int imageCount)
    {
        var popup = new PastePopup(settings, textCount, imageCount);
        popup.ShowDialog();
        if (popup.Result is not { } mode) return null;

        settings.LastPasteMode = mode;
        settings.Save();
        return mode;
    }

    private static Key ParseKey(string name, Key fallback) =>
        HotkeyFormat.TryParseKey(name, out var key) ? key : fallback;

    private Border CreateRow(int index, PasteMode mode)
    {
        var number = new TextBlock
        {
            Text = (index + 1).ToString(),
            Width = 22,
            FontSize = 12,
            Foreground = SubText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { Text = PasteModes.Label(mode), FontSize = 13 };
        var desc = new TextBlock { Text = PasteModes.Description(mode), FontSize = 11, Foreground = SubText };
        var text = new StackPanel { Children = { label, desc } };
        var panel = new DockPanel { Children = { number, text } };

        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 5, 8, 5),
            Margin = new Thickness(0, 1, 0, 1),
            Cursor = Cursors.Hand,
            Child = panel,
            Tag = index,
        };
        row.MouseEnter += (_, _) => { if (index != _selected) row.Background = RowHoverBg; };
        row.MouseLeave += (_, _) => { if (index != _selected) row.Background = RowBg; };
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _selected = index;
            Choose();
        };
        Rows.Children.Add(row);
        return row;
    }

    private void UpdateRows()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].Background = i == _selected ? RowSelectedBg : RowBg;
            _rows[i].BorderBrush = i == _selected ? new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)) : null;
            _rows[i].BorderThickness = new Thickness(i == _selected ? 1 : 0);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        e.Handled = true;
        // 開いたときの Enter を押しっぱなしにしていても、すぐ決定しないように
        if (e.IsRepeat && key != _keyUp && key != _keyDown) return;

        if (key == _keyUp)
        {
            _selected = (_selected + _rows.Count - 1) % _rows.Count;
            UpdateRows();
        }
        else if (key == _keyDown)
        {
            _selected = (_selected + 1) % _rows.Count;
            UpdateRows();
        }
        else if (key == _keyOk)
        {
            Choose();
        }
        else if (key == _keyCancel)
        {
            Cancel();
        }
        else if (key is >= Key.D1 and <= Key.D6 or >= Key.NumPad1 and <= Key.NumPad6)
        {
            _selected = key >= Key.NumPad1 ? key - Key.NumPad1 : key - Key.D1;
            Choose();
        }
        else
        {
            e.Handled = false;
        }
    }

    private void Choose()
    {
        if (_closing) return;
        Result = PasteModes.All[_selected];
        _closing = true;
        Close();
    }

    private void Cancel()
    {
        if (_closing) return;
        Result = null;
        _closing = true;
        Close();
    }

    private void Window_Deactivated(object? sender, EventArgs e) => Cancel();

    /// <summary>マウスの右下に出す。画面からはみ出すときは内側に寄せる。</summary>
    private void PlaceNearCursor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var cursor = System.Windows.Forms.Cursor.Position;
        var area = System.Windows.Forms.Screen.FromPoint(cursor).WorkingArea;
        for (var i = 0; i < 2; i++) // 別の DPI のモニターへ移ると大きさが変わるので2回
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
            var h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
            var x = Math.Clamp(cursor.X + 4, area.Left, Math.Max(area.Left, area.Right - w));
            var y = cursor.Y + 4;
            if (y + h > area.Bottom) y = cursor.Y - h - 4; // 下に入らないときは上に出す
            y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - h));
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE);
        }
        Activate();
        Native.SetForegroundWindow(hwnd);
        Focus();
    }
}
