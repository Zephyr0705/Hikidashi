using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hikidashi;

/// <summary>
/// 「順番に貼る」。最初の項目をすぐ貼り、そのあとは Ctrl+V を押すたびに次の項目をクリップボードに入れる。
/// Ctrl+V が押されたことを知るため、この間だけキーボードを監視する（キーの内容は記録しない）。
/// Esc を押すか、ほかのアプリでコピーすると終わる。
/// </summary>
public sealed class SequentialPaster
{
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYUP = 0x0105;

    private readonly App _app;
    private readonly Native.LowLevelKeyboardProc _proc; // GC に回収されないように持っておく
    private IntPtr _hook;
    private List<ClipItem> _items = new();
    private int _index; // 今クリップボードに入っている（次に貼られる）項目
    private bool _vDown;
    private bool _advancing;
    private SequenceIndicator? _indicator;

    public SequentialPaster(App app)
    {
        _app = app;
        _proc = HookProc;
    }

    public bool IsActive => _hook != IntPtr.Zero;

    public async Task StartAsync(IReadOnlyList<ClipItem> items)
    {
        Stop();
        if (items.Count == 0) return;
        _items = items.ToList();

        // 1つ目はすぐ貼る
        if (!_app.CopyToClipboard(_items[0])) return;
        Native.SendCtrlV();
        if (_items.Count == 1) return;

        await Task.Delay(_items[0].Kind == ClipKind.Image ? 600 : 300);
        _index = 1;
        if (!_app.CopyToClipboard(_items[_index])) return;

        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            Log.Error($"キーボードの監視を開始できませんでした（{Marshal.GetLastWin32Error()}）");
            _app.ShowBalloon("「順番に貼る」を開始できませんでした。2つ目の項目はクリップボードに入っています。", isWarning: true);
            return;
        }
        _vDown = false;
        _advancing = false;
        _indicator ??= new SequenceIndicator();
        UpdateIndicator();
    }

    /// <summary>やめる（Esc・ほかのコピー・新しい貼り付け・終了）。</summary>
    public void Stop()
    {
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _items.Clear();
        _indicator?.Hide();
    }

    /// <summary>ほかのアプリでコピーされたとき（自分で入れた変化は来ない）。</summary>
    public void OnExternalClipboardChange()
    {
        if (IsActive) Stop();
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = (int)wParam;
            var kb = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            // 自分で送った Ctrl+V（ほかのアプリが送ったものも）は数えない
            if ((kb.flags & Native.LLKHF_INJECTED) == 0)
            {
                if (msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN)
                {
                    if (kb.vkCode == Native.VK_V && !_vDown)
                    {
                        _vDown = true;
                        if ((Native.GetAsyncKeyState(Native.VK_CONTROL) & 0x8000) != 0)
                            Application.Current.Dispatcher.BeginInvoke(OnUserPasted);
                    }
                    else if (kb.vkCode == Native.VK_ESCAPE)
                    {
                        Application.Current.Dispatcher.BeginInvoke(() =>
                        {
                            if (!IsActive) return;
                            Stop();
                            _app.ShowBalloon("「順番に貼る」を終わりました。");
                        });
                    }
                }
                else if (msg is WM_KEYUP or WM_SYSKEYUP && kb.vkCode == Native.VK_V)
                {
                    _vDown = false;
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>Ctrl+V が押された：貼り付け先が読み終わるのを待ってから、次の項目を入れる。</summary>
    private async void OnUserPasted()
    {
        if (!IsActive || _advancing) return;
        _advancing = true;
        try
        {
            var current = _items[_index];
            await Task.Delay(current.Kind == ClipKind.Image ? 700 : 400);
            if (!IsActive) return;

            _index++;
            if (_index >= _items.Count)
            {
                var count = _items.Count;
                Stop();
                _app.ShowBalloon($"{count} 件を順番に貼り終わりました。");
                return;
            }
            if (!_app.CopyToClipboard(_items[_index]))
            {
                Stop();
                return;
            }
            UpdateIndicator();
        }
        finally
        {
            _advancing = false;
        }
    }

    private void UpdateIndicator()
    {
        if (_indicator == null || _index >= _items.Count) return;
        var item = _items[_index];
        string next;
        if (item.Kind == ClipKind.Image) next = "画像";
        else
        {
            var t = (item.Text ?? "").Trim().ReplaceLineEndings(" ");
            next = $"「{(t.Length > 24 ? t[..24] + "…" : t)}」";
        }
        _indicator.SetText($"順番に貼る　{_index + 1} / {_items.Count}", $"次：{next}　　Ctrl+V：貼る　Esc：やめる");
        _indicator.ShowAtCursorMonitor();
    }
}

/// <summary>「順番に貼る」の間、画面の右下に出す案内。クリックできず、フォーカスも取らない。</summary>
internal sealed class SequenceIndicator : Window
{
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private readonly TextBlock _title;
    private readonly TextBlock _detail;

    public SequenceIndicator()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;
        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI");

        _title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
        _detail = new TextBlock
        {
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = new SolidColorBrush(Color.FromRgb(0xD6, 0xE4, 0xFF)),
        };
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1E, 0x3A, 0x8A)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 9, 14, 10),
            Child = new StackPanel { Children = { _title, _detail } },
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex |= Native.WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        };
    }

    public void SetText(string title, string detail)
    {
        _title.Text = title;
        _detail.Text = detail;
    }

    /// <summary>マウスのあるモニターの右下に置く。</summary>
    public void ShowAtCursorMonitor()
    {
        if (!IsVisible) Show();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            for (var i = 0; i < 2; i++) // 別の DPI のモニターへ移ると大きさが変わるので2回
            {
                var dpi = VisualTreeHelper.GetDpi(this);
                var w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
                var h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
                var margin = (int)(16 * dpi.DpiScaleX);
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, area.Right - w - margin, area.Bottom - h - margin, 0, 0,
                    Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
            }
        });
    }
}
