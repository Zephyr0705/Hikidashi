using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Hikidashi;

/// <summary>撮影後に右下に出す小さな通知。クリックするとクリップボード画面が開く。</summary>
public partial class CaptureToast : Window
{
    private static CaptureToast? _current;

    private readonly App _app;
    private readonly IntPtr _previousWindow;
    private readonly DispatcherTimer _timer;
    private Forms.Screen _screen = Forms.Screen.PrimaryScreen!;

    private CaptureToast(App app)
    {
        InitializeComponent();
        _app = app;
        _previousWindow = Native.GetForegroundWindow();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _timer.Tick += (_, _) => FadeOut();

        SourceInitialized += (_, _) =>
        {
            // Alt+Tab に出さない
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW));
        };
    }

    internal static void ShowFor(App app, byte[] png, string message, string? savedPath, Forms.Screen screen)
    {
        _current?.Close();

        var toast = new CaptureToast(app) { _screen = screen };
        toast.TitleText.Text = message;
        toast.PathText.Text = savedPath != null ? "保存：" + Path.GetFileName(savedPath) : "";
        toast.PathText.ToolTip = savedPath;
        toast.Thumb.Source = LoadThumbnail(png);

        _current = toast;
        toast.Closed += (_, _) =>
        {
            if (_current == toast) _current = null;
        };
        toast.Show();
        toast.PlaceBottomRight();
        toast._timer.Start();
    }

    /// <summary>テキスト読み取りの結果を出す（画像なし）。</summary>
    internal static void ShowText(App app, string title, string text, Forms.Screen screen, bool isError = false)
    {
        _current?.Close();

        var toast = new CaptureToast(app) { _screen = screen };
        toast.ThumbBox.Visibility = Visibility.Collapsed;
        toast.TextPanel.Margin = new Thickness(4, 0, 4, 0);
        toast.TextPanel.MaxWidth = 340;
        toast.TitleText.Text = title;
        if (isError) toast.TitleText.Foreground = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        if (text.Length > 0)
        {
            toast.PreviewText.Text = text.Length > 300 ? text[..300] + "…" : text;
            toast.PreviewBox.Visibility = Visibility.Visible;
        }
        toast.HintLine.Visibility = isError ? Visibility.Collapsed : Visibility.Visible;
        toast.PathText.Visibility = Visibility.Collapsed;
        if (isError) toast._timer.Interval = TimeSpan.FromSeconds(7);

        _current = toast;
        toast.Closed += (_, _) =>
        {
            if (_current == toast) _current = null;
        };
        toast.Show();
        toast.PlaceBottomRight();
        toast._timer.Start();
    }

    private static BitmapSource? LoadThumbnail(byte[] png)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelHeight = 144;
            bi.StreamSource = new MemoryStream(png);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>撮ったモニターの右下（作業領域の内側）に置く。</summary>
    private void PlaceBottomRight()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var area = _screen.WorkingArea;
        // DPI の違うモニターへ移ると大きさが変わるので、2回計算する
        for (var i = 0; i < 2; i++)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
            var h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
            var margin = (int)(12 * dpi.DpiScaleX);
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, area.Right - w - margin, area.Bottom - h - margin, 0, 0,
                Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            UpdateLayout();
        }
    }

    private void FadeOut()
    {
        _timer.Stop();
        var anim = new DoubleAnimation(0, TimeSpan.FromMilliseconds(250));
        anim.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, anim);
    }

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _timer.Stop();
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e) => _timer.Start();

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var previous = _previousWindow;
        Close();
        _app.ShowPanel(previous);
    }
}
