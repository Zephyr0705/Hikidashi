using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace Hikidashi;

/// <summary>
/// 撮影画面。モニター1枚につき1つ出す。
/// 先に撮っておいた画面を暗くして表示し、ドラッグで範囲を選ばせる。
/// </summary>
public partial class CaptureOverlay : Window
{
    private readonly CaptureController _controller;
    private readonly Drawing.Rectangle _bounds; // モニターの位置と大きさ（物理ピクセル）
    private Point? _dragStart;
    private Rect _selection = Rect.Empty;

    internal CaptureOverlay(CaptureController controller, Drawing.Rectangle bounds, Drawing.Bitmap screenshot,
        bool showToolbar, CaptureMode mode)
    {
        InitializeComponent();
        _controller = controller;
        _bounds = bounds;
        Screenshot = screenshot;
        Shot.Source = ToBitmapSource(screenshot);

        Toolbar.Visibility = showToolbar ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = showToolbar ? Visibility.Visible : Visibility.Collapsed;
        ApplyMode(mode);

        SizeChanged += (_, _) => UpdateDim();
        SourceInitialized += (_, _) => PlaceOnMonitor();
    }

    private static readonly Brush RegionStroke = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly Brush TextStroke = new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E));

    /// <summary>範囲切り取り／テキスト読み取りの表示を切り替える。</summary>
    internal void ApplyMode(CaptureMode mode)
    {
        RegionButton.IsChecked = mode == CaptureMode.Region;
        TextButton.IsChecked = mode == CaptureMode.Text;
        SelectionRect.Stroke = mode == CaptureMode.Text ? TextStroke : RegionStroke;
        HintText.Text = mode == CaptureMode.Text
            ? "文字を読み取りたい部分をドラッグで囲む　・　Esc または右クリックでやめる"
            : "ドラッグして範囲を選ぶ　・　Esc または右クリックでやめる";
    }

    /// <summary>モニターの位置と大きさ（物理ピクセル）。</summary>
    internal Drawing.Rectangle Bounds => _bounds;

    /// <summary>このモニターを撮った画像（物理ピクセル）。</summary>
    internal Drawing.Bitmap Screenshot { get; }

    private void PlaceOnMonitor()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // 別の DPI のモニターへ移ると大きさが変わることがあるので、2回置き直す
        for (var i = 0; i < 2; i++)
        {
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, _bounds.Left, _bounds.Top, _bounds.Width, _bounds.Height,
                Native.SWP_NOACTIVATE);
        }
    }

    public void ShowAndPlace()
    {
        Show();
        PlaceOnMonitor();
    }

    private static BitmapSource ToBitmapSource(Drawing.Bitmap bmp)
    {
        var hBitmap = bmp.GetHbitmap();
        try
        {
            var src = Imaging.CreateBitmapSourceFromHBitmap(hBitmap, IntPtr.Zero, Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            Native.DeleteObject(hBitmap);
        }
    }

    // ───────────── 範囲を選ぶ ─────────────

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Toolbar.IsVisible && Toolbar.IsMouseOver) return; // ツールバーの余白をクリックしたとき
        _dragStart = e.GetPosition(Root);
        _selection = new Rect(_dragStart.Value, _dragStart.Value);
        CaptureMouse();
        Toolbar.IsHitTestVisible = false;
        Hint.Visibility = Visibility.Collapsed;
        UpdateSelectionVisual();
    }

    private void Window_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart == null) return;
        var p = e.GetPosition(Root);
        p = new Point(Math.Clamp(p.X, 0, Root.ActualWidth), Math.Clamp(p.Y, 0, Root.ActualHeight));
        _selection = new Rect(_dragStart.Value, p);
        UpdateSelectionVisual();
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragStart == null) return;
        _dragStart = null;
        ReleaseMouseCapture();
        Toolbar.IsHitTestVisible = true;

        var pixels = ToPixels(_selection);
        if (pixels.Width < 4 || pixels.Height < 4)
        {
            // クリックしただけのときは何もしない
            _selection = Rect.Empty;
            UpdateSelectionVisual();
            return;
        }
        _controller.CompleteRegion(this, pixels, _controller.Mode);
    }

    private void Window_MouseRightButtonUp(object sender, MouseButtonEventArgs e) => _controller.Cancel();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _controller.Cancel();
        }
    }

    /// <summary>画面上の範囲（DIP）→ 撮った画像の範囲（物理ピクセル）。</summary>
    private Drawing.Rectangle ToPixels(Rect r)
    {
        if (r.IsEmpty || Root.ActualWidth <= 0 || Root.ActualHeight <= 0) return Drawing.Rectangle.Empty;
        var sx = Screenshot.Width / Root.ActualWidth;
        var sy = Screenshot.Height / Root.ActualHeight;
        var x = (int)Math.Round(r.X * sx);
        var y = (int)Math.Round(r.Y * sy);
        var right = (int)Math.Round(r.Right * sx);
        var bottom = (int)Math.Round(r.Bottom * sy);
        var rect = Drawing.Rectangle.FromLTRB(x, y, right, bottom);
        rect.Intersect(new Drawing.Rectangle(0, 0, Screenshot.Width, Screenshot.Height));
        return rect;
    }

    private void UpdateSelectionVisual()
    {
        if (_selection.IsEmpty)
        {
            SelectionRect.Visibility = Visibility.Collapsed;
            SizeLabel.Visibility = Visibility.Collapsed;
        }
        else
        {
            SelectionRect.Visibility = Visibility.Visible;
            SelectionRect.Margin = new Thickness(_selection.X, _selection.Y, 0, 0);
            SelectionRect.Width = _selection.Width;
            SelectionRect.Height = _selection.Height;

            var px = ToPixels(_selection);
            SizeText.Text = $"{px.Width} × {px.Height}";
            SizeLabel.Visibility = Visibility.Visible;
            var labelY = _selection.Y >= 26 ? _selection.Y - 24 : _selection.Bottom + 4;
            SizeLabel.Margin = new Thickness(_selection.X, labelY, 0, 0);
        }
        UpdateDim();
    }

    private void UpdateDim()
    {
        var full = new RectangleGeometry(new Rect(0, 0, Root.ActualWidth, Root.ActualHeight));
        Dim.Data = _selection.IsEmpty
            ? full
            : new CombinedGeometry(GeometryCombineMode.Exclude, full, new RectangleGeometry(_selection));
    }

    // ───────────── ツールバー ─────────────

    private void RegionButton_Click(object sender, RoutedEventArgs e) => _controller.SetMode(CaptureMode.Region);

    private void TextButton_Click(object sender, RoutedEventArgs e) => _controller.SetMode(CaptureMode.Text);

    /// <summary>全画面は、いつも画像として撮る。</summary>
    private void FullScreenButton_Click(object sender, RoutedEventArgs e) =>
        _controller.CompleteRegion(this, new Drawing.Rectangle(0, 0, Screenshot.Width, Screenshot.Height),
            CaptureMode.Region);

    private void CancelButton_Click(object sender, RoutedEventArgs e) => _controller.Cancel();
}
