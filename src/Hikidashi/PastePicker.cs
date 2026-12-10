using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hikidashi;

/// <summary>
/// 複数の項目を貼るときに、カーソルの近くに出す一覧。
/// Ctrl+↑↓（または Ctrl+ホイール）で選んで Ctrl+V で貼る（キーは設定で変えられる）。
/// ほかのキーは貼り付け先へそのまま通すので、改行・入力の邪魔をしない。貼ったあとも開いたままで、次の項目へ移る。
/// Ctrl+C でコピーすると「待機中」になり、キーを横取りしなくなる（好きな場所をクリックして Ctrl+V で貼れる）。
/// 一覧をクリックすると、また選べるようになる。Esc か ✕ で閉じる。
/// 貼り付け先のアプリを前面にしたままにするため、この窓はフォーカスを取らない。
/// キーは、開いている間だけキーボードを監視して受け取る（貼り付け先には届けない）。
/// </summary>
internal sealed class PastePicker : Window
{
    private static PastePicker? _current;

    private static readonly Brush SubText = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A));
    private static readonly Brush RowSelectedBg = new SolidColorBrush(Color.FromRgb(0x22, 0x38, 0x5C));
    private static readonly Brush RowHoverBg = new SolidColorBrush(Color.FromRgb(0x33, 0x33, 0x33));
    private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
    private static readonly Brush DoneBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0xDE, 0x80));

    private readonly App _app;
    private readonly IReadOnlyList<ClipItem> _items;
    private readonly IntPtr _target;
    private readonly List<Border> _rows = new();
    private readonly List<TextBlock> _marks = new();
    private readonly HashSet<int> _pasted = new();
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _title;
    private readonly TextBlock _hint;
    private readonly Border _frame;
    private bool _active = true; // キーを受け取っている（待機中は false）
    private int _copied = -1;    // 今クリップボードに入れている項目
    private IntPtr _lastForeground;
    private readonly Native.LowLevelKeyboardProc _proc;
    private readonly HashSet<uint> _down = new(); // 押しっぱなしの連続入力で何度も貼らないように
    private readonly DispatcherTimer _watch;
    private readonly Dictionary<PickerAction, Combo> _keys = new(); // 設定のキー
    private readonly uint _numberMods; // ホイール・番号キーと組み合わせる修飾キー（0 = 使わない）
    private IntPtr _hook;
    private readonly Native.LowLevelKeyboardProc _mouseProc;
    private IntPtr _mouseHook;
    private int _wheelRest; // 細かく回るホイール（タッチパッドなど）の端数
    private int _selected;
    private bool _busy;
    private bool _closed;

    /// <summary>一覧を出す。貼り付け先のアプリは、呼ぶ前に前面へ戻しておく。</summary>
    public static void Open(App app, IReadOnlyList<ClipItem> items, IntPtr target)
    {
        _current?.Close();
        var picker = new PastePicker(app, items, target);
        _current = picker;
        picker.Show();
    }

    public static void CloseCurrent() => _current?.Close();

    private PastePicker(App app, IReadOnlyList<ClipItem> items, IntPtr target)
    {
        _app = app;
        _items = items;
        _target = target;
        _proc = HookProc;
        _mouseProc = MouseHookProc;

        var s = app.Settings;
        var d = new AppSettings();
        _keys[PickerAction.Up] = ParseCombo(s.PickerKeyUp, d.PickerKeyUp);
        _keys[PickerAction.Down] = ParseCombo(s.PickerKeyDown, d.PickerKeyDown);
        _keys[PickerAction.Paste] = ParseCombo(s.PickerKeyPaste, d.PickerKeyPaste);
        _keys[PickerAction.Copy] = ParseCombo(s.PickerKeyCopy, d.PickerKeyCopy);
        _keys[PickerAction.PasteAll] = ParseCombo(s.PickerKeyPasteAll, d.PickerKeyPasteAll);
        _keys[PickerAction.Close] = ParseCombo(s.PickerKeyClose, d.PickerKeyClose);
        _numberMods = ParseModifier(s.PickerWheelModifier);

        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -10000;
        Top = -10000;
        FontFamily = new FontFamily("Yu Gothic UI, Segoe UI");
        Foreground = new SolidColorBrush(Color.FromRgb(0xED, 0xED, 0xED));

        var list = new StackPanel();
        for (var i = 0; i < items.Count; i++) list.Children.Add(CreateRow(i, items[i]));
        _scroller = new ScrollViewer
        {
            Content = list,
            MaxHeight = 420,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Focusable = false,
        };

        _title = new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(6, 2, 6, 6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var close = new Button
        {
            Content = "✕",
            ToolTip = "閉じる",
            Cursor = Cursors.Hand,
            Focusable = false,
            Foreground = SubText,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 2, 8, 2),
            VerticalAlignment = VerticalAlignment.Top,
        };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, System.Windows.Controls.Dock.Right);
        var header = new DockPanel { Children = { close, _title } };
        _hint = new TextBlock
        {
            FontSize = 10,
            Foreground = SubText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(6, 6, 6, 0),
        };

        Content = _frame = new Border
        {
            Background = AppSettings.BackgroundBrush(0x26, 0x26, 0x26, app.Settings.PickerOpacity),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8),
            Margin = new Thickness(10),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.5 },
            Child = new DockPanel
            {
                Width = 360,
                Children =
                {
                    Dock(header, System.Windows.Controls.Dock.Top),
                    Dock(_hint, System.Windows.Controls.Dock.Bottom),
                    _scroller,
                },
            },
        };

        UpdateRows();
        UpdateState();

        // 一覧の余白をクリックしても、また選べるようにする
        _frame.PreviewMouseLeftButtonDown += (_, _) => SetActive(true);

        SourceInitialized += (_, _) =>
        {
            // フォーカスを取らない・Alt+Tab に出さない
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            ex |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex));
        };
        Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, Place);

        // 今押されているキー（パネルで押した Enter など）は、離すまで数えない
        foreach (var vk in ActionVks())
            if (IsPressed((int)vk)) _down.Add(vk);

        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Log.Error($"キーボードの監視を開始できませんでした（{Marshal.GetLastWin32Error()}）");
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, Native.GetModuleHandle(null), 0);
        if (_mouseHook == IntPtr.Zero)
            Log.Error($"マウスの監視を開始できませんでした（{Marshal.GetLastWin32Error()}）");

        // ほかのアプリに切り替えたら、閉じずに待機中にする（そのアプリでは普通にキーを使えるように）
        _lastForeground = target;
        _watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _watch.Tick += (_, _) =>
        {
            var fg = Native.GetForegroundWindow();
            if (fg == _lastForeground || fg == IntPtr.Zero || _busy) return;
            _lastForeground = fg;
            if (fg != new WindowInteropHelper(this).Handle) SetActive(false);
        };
        _watch.Start();
    }

    private static UIElement Dock(UIElement e, System.Windows.Controls.Dock dock)
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    private static uint Vk(string name, Key fallback)
    {
        var key = HotkeyFormat.TryParseKey(name, out var k) ? k : fallback;
        return (uint)KeyInterop.VirtualKeyFromKey(key);
    }

    private static string KeyName(uint vk) => HotkeyFormat.KeyName(KeyInterop.KeyFromVirtualKey((int)vk));

    private Border CreateRow(int index, ClipItem item)
    {
        var number = new TextBlock
        {
            Text = index < 9 ? (index + 1).ToString() : "",
            Width = 20,
            FontSize = 12,
            Foreground = SubText,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var mark = new TextBlock
        {
            Width = 18,
            FontSize = 12,
            Foreground = DoneBrush,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "貼った項目",
        };
        DockPanel.SetDock(number, System.Windows.Controls.Dock.Left);
        DockPanel.SetDock(mark, System.Windows.Controls.Dock.Right);

        FrameworkElement body;
        if (item.Kind == ClipKind.Image)
        {
            var vm = new ItemViewModel(item, _app.Store);
            var image = new Image
            {
                Height = 54,
                MaxWidth = 280,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            image.SetBinding(Image.SourceProperty, new Binding(nameof(ItemViewModel.Thumbnail)) { Source = vm });
            body = image;
        }
        else
        {
            var text = (item.Text ?? "").Trim();
            body = new TextBlock
            {
                Text = text.Length > 200 ? text[..200] : text,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 36, // 2行まで
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var row = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 5, 6, 5),
            Margin = new Thickness(0, 1, 0, 1),
            BorderThickness = new Thickness(1),
            Cursor = Cursors.Hand,
            Child = new DockPanel { Children = { number, mark, body } },
        };
        row.MouseEnter += (_, _) => { if (index != _selected) row.Background = RowHoverBg; };
        row.MouseLeave += (_, _) => { if (index != _selected) row.Background = Brushes.Transparent; };
        // クリック：選ぶ　ダブルクリック：今前面にあるアプリに貼る
        row.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _selected = index;
            SetActive(true);
            UpdateRows();
            if (e.ClickCount >= 2) PasteSelected();
        };

        _rows.Add(row);
        _marks.Add(mark);
        return row;
    }

    private void UpdateRows()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            var sel = i == _selected;
            _rows[i].Background = sel ? RowSelectedBg : Brushes.Transparent;
            _rows[i].BorderBrush = sel ? AccentBrush : Brushes.Transparent;
            _marks[i].Text = i == _copied ? "📋" : _pasted.Contains(i) ? "✓" : "";
            _marks[i].Foreground = i == _copied ? Brushes.White : DoneBrush;
        }
        _rows[_selected].BringIntoView();
    }

    // ───────────── 待機中・選択中 ─────────────

    private void SetActive(bool active)
    {
        if (_active == active || _closed) return;
        _active = active;
        if (active)
        {
            // 今押されているキーは、離すまで数えない
            _down.Clear();
            foreach (var vk in ActionVks())
                if (IsPressed((int)vk)) _down.Add(vk);
        }
        UpdateState();
    }

    private void UpdateState()
    {
        _frame.Opacity = _active ? 1.0 : 0.72;
        _frame.BorderBrush = _active ? AccentBrush : new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A));
        if (_active)
        {
            _title.Text = $"貼り付け（{_items.Count} 件）";
            var mod = ModifierName(_numberMods);
            var wheel = mod.Length > 0 ? $"{mod} + ホイール または " : "";
            var number = mod.Length > 0 ? $"　{mod} + 1〜9：その番号を貼る" : "";
            _hint.Text =
                $"{wheel}{ComboName(_keys[PickerAction.Up])} / {ComboName(_keys[PickerAction.Down])}：選ぶ　" +
                $"{ComboName(_keys[PickerAction.Paste])}：貼る　{ComboName(_keys[PickerAction.Copy])}：コピー{number}\n" +
                $"{ComboName(_keys[PickerAction.PasteAll])}：全部を順に貼る　{ComboName(_keys[PickerAction.Close])}：閉じる";
        }
        else
        {
            _title.Text = _copied >= 0 ? $"{_copied + 1} 番をコピーしました" : "待機中";
            _hint.Text = (_copied >= 0
                             ? "貼りたい場所をクリックして Ctrl + V で貼れます（貼ると一覧に戻ります）。\n"
                             : "Ctrl + V で貼ると一覧に戻ります。\n") +
                         "この一覧をクリックしても戻れます（ダブルクリックで貼る）。✕ で閉じます。";
        }
    }

    // ───────────── キー ─────────────

    private enum PickerAction { Up, Down, Paste, Copy, PasteAll, Close, Number }

    /// <summary>修飾キー（MOD_CONTROL などの組み合わせ）と仮想キー。</summary>
    private readonly record struct Combo(uint Mods, uint Vk);

    private static Combo ParseCombo(string text, string fallback) =>
        HotkeyFormat.TryParseCombo(text, out var m, out var v) ? new Combo(m, v)
        : HotkeyFormat.TryParseCombo(fallback, out m, out v) ? new Combo(m, v)
        : default;

    private static uint ParseModifier(string name) => name.ToLowerInvariant() switch
    {
        "ctrl" => Native.MOD_CONTROL,
        "shift" => Native.MOD_SHIFT,
        "alt" => Native.MOD_ALT,
        _ => 0, // 使わない
    };

    private static string ModifierName(uint mods) =>
        mods == Native.MOD_CONTROL ? "Ctrl" : mods == Native.MOD_SHIFT ? "Shift" : mods == Native.MOD_ALT ? "Alt" : "";

    private static string ComboName(Combo c)
    {
        var parts = new List<string>();
        if ((c.Mods & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((c.Mods & Native.MOD_ALT) != 0) parts.Add("Alt");
        if ((c.Mods & Native.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((c.Mods & Native.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(KeyName(c.Vk));
        return HotkeyFormat.Display(string.Join("+", parts));
    }

    /// <summary>今押されている修飾キー。</summary>
    private static uint CurrentMods()
    {
        uint m = 0;
        if (IsPressed(Native.VK_CONTROL)) m |= Native.MOD_CONTROL;
        if (IsPressed(Native.VK_MENU)) m |= Native.MOD_ALT;
        if (IsPressed(Native.VK_SHIFT)) m |= Native.MOD_SHIFT;
        if (IsPressed(VK_LWIN) || IsPressed(VK_RWIN)) m |= Native.MOD_WIN;
        return m;
    }

    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    private IEnumerable<uint> ActionVks() => _keys.Values.Select(c => c.Vk);

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_closed)
        {
            var kb = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if ((kb.flags & Native.LLKHF_INJECTED) == 0) // 自分で送った Ctrl+V などは通す
            {
                var msg = (int)wParam;
                var isDown = msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
                var isUp = msg is Native.WM_KEYUP or Native.WM_SYSKEYUP;
                var vk = kb.vkCode;
                if (isUp)
                {
                    // 押したときに横取りしたキーだけ、離したときも横取りする
                    if (_down.Remove(vk)) return new IntPtr(1);
                }
                else if (isDown && Match(vk) is { } hit)
                {
                    var repeat = !_down.Add(vk);
                    Dispatcher.BeginInvoke(() => OnAction(hit.Action, hit.Number, repeat));
                    return new IntPtr(1); // 貼り付け先には届けない
                }
                else if (isDown && !_active && vk == Native.VK_V && CurrentMods() == Native.MOD_CONTROL)
                {
                    // 待機中に自分で Ctrl+V を押して貼った：貼り付けはそのまま通して、終わったら一覧を選択中に戻す
                    Dispatcher.BeginInvoke(OnUserPasted);
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>この一覧で使うキーか（ほかのキーはそのまま貼り付け先へ通す）。</summary>
    private (PickerAction Action, int Number)? Match(uint vk)
    {
        if (!_active) return null; // 待機中は何も横取りしない
        var mods = CurrentMods();
        foreach (var (action, combo) in _keys)
            if (combo.Vk == vk && combo.Mods == mods) return (action, -1);
        if (_numberMods != 0 && mods == _numberMods && DigitIndex(vk) is var d and >= 0 && d < _items.Count)
            return (PickerAction.Number, d);
        return null;
    }

    /// <summary>待機中に Ctrl+V で貼ったあと、一覧を自動で選択中に戻す。</summary>
    private async void OnUserPasted()
    {
        if (_closed || _active) return;
        if (_copied >= 0) _pasted.Add(_copied);
        UpdateRows();
        // 貼り付け先がクリップボードを読み終わるのを少し待つ
        await Task.Delay(150);
        if (_closed || _active) return;
        SetActive(true);
    }

    /// <summary>修飾キー＋ホイールで選ぶ（貼り付け先には届けないので、拡大・縮小などは起きない）。</summary>
    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !_closed && _active && _numberMods != 0 && (int)wParam == Native.WM_MOUSEWHEEL
            && CurrentMods() == _numberMods)
        {
            var ms = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if ((ms.flags & Native.LLMHF_INJECTED) == 0)
            {
                var delta = (short)(ms.mouseData >> 16);
                Dispatcher.BeginInvoke(() => OnWheel(delta));
                return new IntPtr(1);
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private void OnWheel(int delta)
    {
        if (_closed || _rows.Count == 0) return;
        _wheelRest += delta;
        while (Math.Abs(_wheelRest) >= 120) // 1目盛り＝120
        {
            var up = _wheelRest > 0; // 奥へ回す＝上へ
            _wheelRest -= up ? 120 : -120;
            _selected = (_selected + (up ? _rows.Count - 1 : 1)) % _rows.Count;
        }
        UpdateRows();
    }

    private static bool IsPressed(int vk) => (Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static int DigitIndex(uint vk) =>
        vk is >= 0x31 and <= 0x39 ? (int)vk - 0x31
        : vk is >= 0x61 and <= 0x69 ? (int)vk - 0x61 // テンキー
        : -1;

    private void OnAction(PickerAction action, int number, bool repeat)
    {
        if (_closed) return;
        switch (action)
        {
            case PickerAction.Up:
                _selected = (_selected + _rows.Count - 1) % _rows.Count;
                UpdateRows();
                return;
            case PickerAction.Down:
                _selected = (_selected + 1) % _rows.Count;
                UpdateRows();
                return;
        }
        if (repeat) return; // 押しっぱなしでは貼らない
        switch (action)
        {
            case PickerAction.Close:
                Close();
                break;
            case PickerAction.Copy:
                CopySelected();
                break;
            case PickerAction.Paste:
                PasteSelected();
                break;
            case PickerAction.PasteAll:
                PasteAll();
                break;
            case PickerAction.Number when number < _rows.Count:
                _selected = number;
                UpdateRows();
                PasteSelected();
                break;
        }
    }

    /// <summary>Alt・Shift・Win を離すのを少し待つ（押したままだと、送る Ctrl+V が別のキーになってしまう）。</summary>
    internal static async Task WaitModifiersReleased(bool includeCtrl)
    {
        var mask = Native.MOD_ALT | Native.MOD_SHIFT | Native.MOD_WIN | (includeCtrl ? Native.MOD_CONTROL : 0);
        for (var i = 0; i < 20 && (CurrentMods() & mask) != 0; i++) await Task.Delay(50);
    }

    // ───────────── コピー・貼る ─────────────

    /// <summary>選んでいる項目をコピーして、次の項目へ進み、待機中にする。</summary>
    private void CopySelected()
    {
        if (_closed) return;
        var index = _selected;
        _app.Paster.Sequence.Stop();
        if (!_app.CopyToClipboard(_items[index])) return;
        _copied = index;
        _selected = (index + 1) % _items.Count;
        UpdateRows();
        SetActive(false);
        UpdateState();
    }

    /// <summary>次の、まだ貼っていない項目（なければすぐ次）。</summary>
    private int NextIndex(int index) =>
        Enumerable.Range(1, _items.Count).Select(k => (index + k) % _items.Count)
            .FirstOrDefault(i => !_pasted.Contains(i), (index + 1) % _items.Count);

    private async void PasteSelected()
    {
        if (_busy || _closed) return;
        _busy = true;
        try
        {
            var index = _selected;
            var item = _items[index];
            _app.Paster.Sequence.Stop();
            // 今前面にあるアプリに貼る（一覧はフォーカスを取らないので、クリックした場所がそのまま貼り先）
            if (!_app.CopyToClipboard(item)) return;
            _copied = index;

            // Ctrl を押したままでも、送る Ctrl+V はそのまま効く（Alt・Shift などは離すのを待つ）
            await WaitModifiersReleased(includeCtrl: false);
            if (_closed) return;
            Native.SendCtrlV();
            _pasted.Add(index);

            // 次のまだ貼っていない項目へ（なければ次の項目へ）
            _selected = NextIndex(index);
            UpdateRows();

            // 貼り付け先がクリップボードを読み終わるまで、次は貼らない
            await Task.Delay(item.Kind == ClipKind.Image ? 600 : 300);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>全部を選んだ順に貼って閉じる。</summary>
    private async void PasteAll()
    {
        if (_busy || _closed) return;
        _busy = true;
        var items = _items;
        var hasText = items.Any(i => i.Kind == ClipKind.Text);
        var hasImage = items.Any(i => i.Kind == ClipKind.Image);
        var mode = hasText && hasImage ? PasteMode.Combined : hasText ? PasteMode.TextOnly : PasteMode.ImageOnly;
        Close();

        // 修飾キーを離すのを少し待つ（押したままだと貼り付け先で別の操作にならないように）
        await WaitModifiersReleased(includeCtrl: true);
        await _app.Paster.PasteAsync(items, mode);
    }

    // ───────────── 位置 ─────────────

    /// <summary>カーソル（文字入力の位置）からどれだけ離すか（DPI に依らない大きさ）。</summary>
    private const double GapX = 24, GapY = 28;

    /// <summary>文字入力の位置（取れなければマウス）の右下に出す。画面からはみ出すときは内側に寄せる。</summary>
    private void Place()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        System.Drawing.Rectangle anchor;
        if (!Native.TryGetCaretPosition(_target, out anchor))
        {
            var c = System.Windows.Forms.Cursor.Position;
            anchor = new System.Drawing.Rectangle(c.X, c.Y, 1, 16);
        }
        var area = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(anchor.X, anchor.Y)).WorkingArea;

        for (var i = 0; i < 2; i++) // 別の DPI のモニターへ移ると大きさが変わるので2回
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var w = (int)Math.Ceiling(ActualWidth * dpi.DpiScaleX);
            var h = (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY);
            // カーソルや入力中の文字に重ならないよう、少し離して出す
            var gapX = (int)Math.Round(GapX * dpi.DpiScaleX);
            var gapY = (int)Math.Round(GapY * dpi.DpiScaleY);
            var x = Math.Clamp(anchor.Left + gapX, area.Left, Math.Max(area.Left, area.Right - w));
            var y = anchor.Bottom + gapY;
            if (y + h > area.Bottom) y = anchor.Top - h - gapY; // 下に入らないときは上に出す
            y = Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - h));
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _watch.Stop();
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        if (_current == this) _current = null;
        base.OnClosed(e);
    }
}
