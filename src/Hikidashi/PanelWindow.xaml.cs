using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Hikidashi;

/// <summary>画面の下からスライドインするクリップボード画面。</summary>
public partial class PanelWindow : Window
{
    private static readonly Duration ShowDuration = new(TimeSpan.FromMilliseconds(180));
    private static readonly Duration HideDuration = new(TimeSpan.FromMilliseconds(130));

    private readonly App _app;
    private IntPtr _previousWindow;
    private bool _hiding;

    public PanelWindow(App app)
    {
        InitializeComponent();
        _app = app;
        ViewModel = new PanelViewModel(app.Store);
        DataContext = ViewModel;
        ViewModel.SelectionChanged += () =>
        {
            if (IsVisible) UpdateSidePane();
        };

        app.Store.Changed += () =>
        {
            if (IsVisible && !_hiding) ViewModel.Refresh();
        };

        Activated += (_, _) => UpdateHelpText(); // 出したまま設定を変えたとき用

        // 出したままほかのアプリを使えるので、最後に使ったアプリを貼り付け先として覚え直す
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        watch.Tick += (_, _) =>
        {
            var foreground = Native.GetForegroundWindow();
            if (IsOpen && Native.IsPasteTarget(foreground)) _previousWindow = foreground;
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) watch.Start();
            else watch.Stop();
        };
    }

    public PanelViewModel ViewModel { get; }

    private IntPtr Handle => new WindowInteropHelper(this).EnsureHandle();

    private bool IsOpen => IsVisible && !_hiding;

    public void Toggle()
    {
        // ほかのアプリを使っている間に閉じるときは、そのアプリの前面をそのままにする
        if (IsOpen) HideAnimated(restoreFocus: IsActive);
        else ShowPanel();
    }

    /// <summary>撮影を始めるときは、アニメーションなしですぐ隠す（写り込まないように）。</summary>
    public void HideForCapture()
    {
        if (IsVisible) HideImmediately();
    }

    public void ShowPanel(IntPtr previousWindow = default)
    {
        if (IsOpen)
        {
            Activate();
            return;
        }

        // 開く前に前面にあったウィンドウを覚えておく（貼り付け先）
        var foreground = previousWindow != IntPtr.Zero ? previousWindow : Native.GetForegroundWindow();
        if (foreground != Handle) _previousWindow = foreground;

        _app.Paster.Sequence.Stop(); // 「順番に貼る」の途中で開いたら、そこで終わり
        PastePicker.CloseCurrent();
        ResetSearch();
        ViewModel.ClearSelection();
        ViewModel.Refresh();
        UpdateDragModeButton();
        UpdateHelpText();
        Scroller.ScrollToTop();
        HideToast();
        Root.Background = AppSettings.BackgroundBrush(0x1F, 0x1F, 0x1F, _app.Settings.PanelOpacity);
        ResetSidePane();

        _hiding = false;
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Slide.Y = 10000; // 位置を決めるまで中身を画面外に置く

        Show();
        PlaceOnCursorMonitor();
        Activate();
        Native.SetForegroundWindow(Handle);

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var anim = new DoubleAnimation(Root.ActualHeight, 0, ShowDuration)
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            Slide.BeginAnimation(TranslateTransform.YProperty, anim);
        });
    }

    /// <summary>マウスのあるモニターの下端に、高さ 1/3 で置く。</summary>
    private void PlaceOnCursorMonitor()
    {
        var screen = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);
        var area = screen.WorkingArea; // 物理ピクセル（Per-Monitor DPI 対応）
        var height = area.Height / 3;

        // 別の DPI のモニターへ移ると Windows が大きさを変えることがあるので、2回置き直す
        for (var i = 0; i < 2; i++)
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, area.Left, area.Bottom - height, area.Width, height,
                Native.SWP_NOACTIVATE);
        }
    }

    private void HideAnimated(bool restoreFocus)
    {
        if (!IsVisible || _hiding) return;
        _hiding = true;

        if (restoreFocus && _previousWindow != IntPtr.Zero) Native.SetForegroundWindow(_previousWindow);

        var anim = new DoubleAnimation(Root.ActualHeight, HideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        anim.Completed += (_, _) =>
        {
            if (_hiding) Hide();
        };
        Slide.BeginAnimation(TranslateTransform.YProperty, anim);
    }

    private void HideImmediately()
    {
        _hiding = true;
        Slide.BeginAnimation(TranslateTransform.YProperty, null);
        Hide();
    }

    /// <summary>押したキーが、設定したキー（"Ctrl+Enter" など）と同じか。</summary>
    private static bool IsKey(KeyEventArgs e, string setting)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        return HotkeyFormat.SameKey(HotkeyFormat.Format(Keyboard.Modifiers, key), setting);
    }

    /// <summary>文字の入力欄にいるとき、このキーは入力に使うものか（貼り付けに使わず、入力欄に渡す）。</summary>
    private bool BelongsToTextBox(KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is not TextBox box) return false;
        if (box != SearchBox) return true; // 読み取り・翻訳の欄
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Return || key is >= Key.F1 and <= Key.F24) return false;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control)
            return key is Key.A or Key.C or Key.V or Key.X or Key.Y or Key.Z or Key.Left or Key.Right
                or Key.Home or Key.End or Key.Back;
        return (mods & (ModifierKeys.Control | ModifierKeys.Alt)) == 0; // ふつうの文字
    }

    /// <summary>上部の案内を、今の設定のキーに合わせる。</summary>
    private void UpdateHelpText()
    {
        var paste = HotkeyFormat.Display(_app.Settings.PanelPasteKey);
        var choose = HotkeyFormat.Display(_app.Settings.PanelChooseKey);
        HelpText.Text = $"クリック：コピー　ダブルクリック / {paste}：貼り付け　Esc：閉じる";
        HelpText.ToolTip =
            "Ctrl / Shift + クリック：複数選択（選んだ順に並びます）\n" +
            $"複数選んで {paste}：一覧から選んで貼る\n" +
            $"{choose}：貼り方を選んで全部貼る\n" +
            "ドラッグ：ほかのアプリへ渡す\n右クリック：ピン留め・翻訳・削除など\nDel：削除　Ctrl+F：検索";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var choose = IsKey(e, _app.Settings.PanelChooseKey);
        if ((choose || IsKey(e, _app.Settings.PanelPasteKey)) && !BelongsToTextBox(e))
        {
            e.Handled = true;
            if (!e.IsRepeat && ViewModel.SelectedCount > 0) PasteSelection(forceChoose: choose);
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                // 検索欄に文字があるときは、まず検索を消す
                if (SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0)
                {
                    SearchBox.Clear();
                    e.Handled = true;
                    break;
                }
                HideAnimated(restoreFocus: true);
                e.Handled = true;
                break;
            case Key.F when Keyboard.Modifiers == ModifierKeys.Control:
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;
            case Key.Delete:
                if (Keyboard.FocusedElement is TextBox) break; // 翻訳欄の文字を選んでいるとき
                if (ViewModel.SelectedCount > 0) DeleteSelected();
                e.Handled = true;
                break;
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_app.Settings.KeepPanelOpen) return; // 出したまま、ほかのアプリで入力できる
        if (_modalOpen || _dragging) return; // 確認画面・ドラッグの間は引っ込めない
        HideAnimated(restoreFocus: false);
    }

    private void ClosePanel_Click(object sender, RoutedEventArgs e) => HideAnimated(restoreFocus: true);

    // ───────────── 削除 ─────────────

    private bool _modalOpen;
    private TrashBatch? _lastDeleted;

    private void Delete(IReadOnlyList<ClipItem> items, string label, bool protectPinned)
    {
        TrashBatch? batch;
        _modalOpen = true;
        try
        {
            batch = _app.ConfirmAndDelete(this, items, label, protectPinned);
        }
        finally
        {
            _modalOpen = false;
        }
        Activate();

        if (batch == null) return;
        ViewModel.ClearSelection();
        _lastDeleted = batch;
        ShowToast($"{batch.Entries.Count} 件を削除しました", withUndo: true);
    }

    private void DeleteSelected()
    {
        var items = ViewModel.SelectedItems;
        if (items.Count == 0) return;
        var label = items.Count == 1
            ? ItemLabel(items[0])
            : "選択した項目";
        // 自分で選んだものなので、ピン留めでも消す
        Delete(items, label, protectPinned: false);
    }

    private static string ItemLabel(ClipItem item)
    {
        if (item.Kind == ClipKind.Image) return $"画像（{item.CreatedAt:M'/'d HH:mm}）";
        var t = (item.Text ?? "").Trim().ReplaceLineEndings(" ");
        return $"テキスト「{(t.Length > 20 ? t[..20] + "…" : t)}」";
    }

    private string WithFilter(string label) =>
        ViewModel.FilterLabel.Length > 0 ? $"{label}の{ViewModel.FilterLabel}" : label;

    private void DeleteDay_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not DayGroupViewModel day) return;
        Delete(day.AllItems.Select(v => v.Item).ToList(), WithFilter(day.ShortTitle), protectPinned: true);
    }

    private void DeleteWeek_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if ((sender as FrameworkElement)?.DataContext is not WeekGroupViewModel week) return;
        Delete(week.AllClipItems, WithFilter(week.Title), protectPinned: true);
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_lastDeleted == null) return;
        _app.Store.Restore(_lastDeleted);
        var count = _lastDeleted.Entries.Count;
        _lastDeleted = null;
        ShowToast($"{count} 件を元に戻しました");
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        HideAnimated(restoreFocus: false);
        _app.ShowSettings();
    }

    // ───────────── 右クリックメニュー ─────────────

    private void Card_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ItemViewModel vm) return;
        // 選んでいない項目を右クリックしたら、その1つだけを選ぶ
        if (!vm.IsSelected) ViewModel.SelectOnly(vm);
    }

    private void Card_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { ContextMenu: { } menu }) return;
        var count = ViewModel.SelectedCount;
        var allPinned = count > 0 && ViewModel.SelectedItems.All(i => i.Pinned);
        foreach (var mi in menu.Items.OfType<MenuItem>())
        {
            switch (mi.Tag as string)
            {
                case "delete":
                    mi.Header = count > 1 ? $"選択した {count} 件を削除" : "削除";
                    break;
                case "paste":
                    mi.Header = count > 1 ? $"選択した {count} 件を貼り付け" : "貼り付け";
                    break;
                case "pin":
                    mi.Header = (allPinned ? "ピン留めを外す" : "ピン留めする") + (count > 1 ? $"（{count} 件）" : "");
                    break;
            }
        }
    }

    private void MenuPin_Click(object sender, RoutedEventArgs e)
    {
        var items = ViewModel.SelectedItems;
        if (items.Count == 0) return;
        var pin = !items.All(i => i.Pinned);
        _app.Store.SetPinned(items, pin);
        ShowToast(pin
            ? $"{items.Count} 件をピン留めしました（日・週の削除から守られます）"
            : $"{items.Count} 件のピン留めを外しました");
    }

    private void MenuCopy_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ItemViewModel vm && _app.CopyToClipboard(vm.Item))
            ShowToast("コピーしました");
    }

    private void MenuPaste_Click(object sender, RoutedEventArgs e) => PasteSelection(forceChoose: false);

    private void MenuDelete_Click(object sender, RoutedEventArgs e) => DeleteSelected();

    // ───────────── 左の「テキスト読み取り・翻訳」欄 ─────────────

    private ClipItem? _sideItem;            // 欄に表示している項目
    private PanelFilter? _sideFilter;       // 欄を作ったときのタブ
    private readonly Dictionary<string, string> _ocrCache = new(); // 読み取った文字（項目の Id ごと）
    private int _ocrVersion;
    private bool _settingOcrText;
    private CancellationTokenSource? _translateCts;
    private string _translated = "";

    private bool IsTextTab => ViewModel.Filter == PanelFilter.Text;

    /// <summary>選択やタブが変わったときに、欄の中身を作り直す（同じ項目のままなら何もしない）。</summary>
    private void UpdateSidePane()
    {
        var show = _app.Settings.ShowSidePane;
        SidePane.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        SidePaneButton.Content = show ? "◀ 読み取り・翻訳をしまう" : "▶ 読み取り・翻訳";

        // テキストのタブでは翻訳だけ
        var textTab = IsTextTab;
        OcrSection.Visibility = textTab ? Visibility.Collapsed : Visibility.Visible;
        OcrRow.Height = textTab ? new GridLength(0) : new GridLength(1, GridUnitType.Star);

        var item = ViewModel.CurrentItem;
        if (item?.Id == _sideItem?.Id && _sideFilter == ViewModel.Filter) return;
        _sideItem = item;
        _sideFilter = ViewModel.Filter;

        ResetTranslation();
        _ocrVersion++; // 読み取り中のものがあれば、結果を使わない

        if (item == null)
        {
            OcrTitle.Text = "テキスト読み取り";
            SetOcrText("", "画像を選ぶと、その画像の文字を読み取ってここに表示します。");
        }
        else if (item.Kind == ClipKind.Image)
        {
            OcrTitle.Text = "テキスト読み取り";
            if (_ocrCache.TryGetValue(item.Id, out var cached)) SetOcrText(cached, "文字が見つかりませんでした。");
            else RunOcr(item);
        }
        else
        {
            OcrTitle.Text = "テキスト";
            SetOcrText(item.Text ?? "", "");
        }
        UpdateSideButtons();
    }

    private void ResetSidePane()
    {
        _sideItem = null;
        _sideFilter = null;
        _ocrVersion++;
        SidePane.Background = AppSettings.BackgroundBrush(0x26, 0x26, 0x26, _app.Settings.PanelOpacity);
        UpdateSidePane();
    }

    private void SidePaneButton_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.ShowSidePane = !_app.Settings.ShowSidePane;
        _app.Settings.Save();
        UpdateSidePane();
    }

    private void SetOcrText(string text, string placeholder)
    {
        _settingOcrText = true;
        OcrText.Text = text;
        _settingOcrText = false;
        OcrPlaceholder.Text = placeholder;
        OcrPlaceholder.Visibility = text.Length == 0 && placeholder.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSideButtons();
    }

    private void OcrText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingOcrText || _app == null) return; // _app が null：画面を作っている途中
        // 手で直したとき
        OcrPlaceholder.Visibility = Visibility.Collapsed;
        UpdateSideButtons();
    }

    private async void RunOcr(ClipItem item)
    {
        var version = ++_ocrVersion;
        SetOcrText("", "文字を読み取っています…");
        OcrRunButton.IsEnabled = false;

        var outcome = await _app.ReadTextFromItemAsync(item, addToHistory: false);
        if (version != _ocrVersion || _sideItem?.Id != item.Id) return; // ほかの項目に移った

        if (!outcome.Success)
        {
            SetOcrText("", "⚠ " + outcome.Error);
            return;
        }
        _ocrCache[item.Id] = outcome.Text;
        SetOcrText(outcome.Text, "文字が見つかりませんでした。");
    }

    /// <summary>翻訳するもの（テキストのタブでは選んだテキスト、ほかは上の欄の文字）。</summary>
    private string TranslateSource =>
        IsTextTab
            ? (_sideItem is { Kind: ClipKind.Text } t ? t.Text ?? "" : "")
            : OcrText.Text;

    private void UpdateSideButtons()
    {
        var isImage = _sideItem is { Kind: ClipKind.Image };
        var hasText = OcrText.Text.Trim().Length > 0;
        OcrRunButton.IsEnabled = isImage;
        OcrRunButton.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;
        OcrCopyButton.IsEnabled = hasText;
        OcrAddButton.IsEnabled = hasText && isImage; // テキストの項目は、もう履歴にある
        OcrAddButton.Visibility = isImage ? Visibility.Visible : Visibility.Collapsed;

        var s = _app.Settings;
        TranslateInfo.Text =
            $"{Translator.EngineName(s.TranslationEngine)}　{Translator.LanguageName(s.TranslateFrom)} → {Translator.LanguageName(s.TranslateTo)}";
        var canTranslate = TranslateSource.Trim().Length > 0;
        TranslateRunButton.IsEnabled = canTranslate && _translateCts == null;
        TranslateCopyButton.IsEnabled = _translated.Length > 0;
        TranslateAddButton.IsEnabled = _translated.Length > 0;
        if (ResultText.Text.Length == 0)
        {
            TranslatePlaceholder.Text = canTranslate
                ? "「翻訳する」を押すと、ここに訳が出ます。"
                : IsTextTab ? "テキストを選ぶと、ここで翻訳できます。" : "読み取った文字（テキストの項目はその中身）を、ここで翻訳できます。";
            TranslatePlaceholder.Visibility = Visibility.Visible;
        }
        else
        {
            TranslatePlaceholder.Visibility = Visibility.Collapsed;
        }
    }

    private void OcrRun_Click(object sender, RoutedEventArgs e)
    {
        if (_sideItem is not { Kind: ClipKind.Image } item) return;
        _ocrCache.Remove(item.Id);
        ResetTranslation();
        RunOcr(item);
    }

    private void OcrCopy_Click(object sender, RoutedEventArgs e)
    {
        var text = OcrText.Text;
        if (text.Trim().Length > 0 && _app.SetClipboardText(text)) ShowToast("読み取った文字をコピーしました");
    }

    private void OcrAdd_Click(object sender, RoutedEventArgs e)
    {
        var text = OcrText.Text.Trim();
        if (text.Length == 0) return;
        _app.Store.AddText(text, HistoryStore.HashOf(text), "文字読み取り");
        ShowToast("読み取った文字を履歴に追加しました");
    }

    // ───────────── 翻訳 ─────────────

    private void MenuTranslate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ItemViewModel { IsImage: false } vm) return;
        ViewModel.SelectOnly(vm);
        if (!_app.Settings.ShowSidePane)
        {
            _app.Settings.ShowSidePane = true;
            _app.Settings.Save();
            UpdateSidePane();
        }
        StartTranslate();
    }

    private void TranslateRun_Click(object sender, RoutedEventArgs e) => StartTranslate();

    private void StartTranslate(bool confirmed = false)
    {
        var s = _app.Settings;
        if (TranslateSource.Trim().Length == 0) return;

        // 外部サービスに送るときは、送る前にそれと分かるようにする
        if (!confirmed && Translator.IsExternal(s.TranslationEngine) && s.ConfirmExternalSend)
        {
            _translateCts?.Cancel();
            _translateCts = null;
            TranslateConfirmText.Text =
                $"この文章を {Translator.EngineName(s.TranslationEngine)}（外部のサービス）に送信して翻訳します。";
            DontAskAgain.IsChecked = false;
            TranslateConfirm.Visibility = Visibility.Visible;
            return;
        }
        RunTranslate();
    }

    private async void RunTranslate()
    {
        var source = TranslateSource;
        if (source.Trim().Length == 0) return;
        TranslateConfirm.Visibility = Visibility.Collapsed;
        _translated = "";
        ResultText.Text = "翻訳しています…";

        _translateCts?.Cancel();
        var cts = new CancellationTokenSource();
        _translateCts = cts;
        UpdateSideButtons();

        var result = await Translator.TranslateAsync(source, _app.Settings, cts.Token);
        if (_translateCts != cts) return; // もっと新しい翻訳が始まった・項目が変わった
        _translateCts = null;

        if (result.Success)
        {
            _translated = result.Text;
            ResultText.Text = result.Text;
        }
        else
        {
            _translated = "";
            ResultText.Text = "⚠ " + result.Error;
        }
        UpdateSideButtons();
    }

    private void ResetTranslation()
    {
        _translateCts?.Cancel();
        _translateCts = null;
        _translated = "";
        ResultText.Text = "";
        TranslateConfirm.Visibility = Visibility.Collapsed;
        UpdateSideButtons();
    }

    private void TranslateSend_Click(object sender, RoutedEventArgs e)
    {
        if (DontAskAgain.IsChecked == true)
        {
            _app.Settings.ConfirmExternalSend = false;
            _app.Settings.Save();
        }
        RunTranslate();
    }

    private void TranslateCancel_Click(object sender, RoutedEventArgs e) =>
        TranslateConfirm.Visibility = Visibility.Collapsed;

    private void TranslateCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_translated.Length > 0 && _app.SetClipboardText(_translated)) ShowToast("訳をコピーしました");
    }

    private void TranslateAdd_Click(object sender, RoutedEventArgs e)
    {
        if (_translated.Length == 0) return;
        _app.Store.AddText(_translated, HistoryStore.HashOf(_translated), "翻訳");
        Scroller.ScrollToTop();
        ShowToast("訳を履歴に追加しました");
    }

    /// <summary>画像の文字を読み取り、テキストとして履歴に追加する。</summary>
    private async void MenuReadText_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ItemViewModel { IsImage: true } vm) return;

        ShowToast("文字を読み取っています…");
        var outcome = await _app.ReadTextFromItemAsync(vm.Item);

        if (!outcome.Success)
        {
            HideToast();
            _modalOpen = true;
            try
            {
                MessageBox.Show(this, outcome.Error, "Hikidashi", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                _modalOpen = false;
            }
            Activate();
            return;
        }

        if (outcome.Text.Length == 0)
        {
            ShowToast("文字が見つかりませんでした");
            return;
        }

        Scroller.ScrollToTop();
        ShowToast($"読み取った文字（{outcome.Text.Length} 文字）を履歴に追加しました");
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (ViewModel == null) return; // InitializeComponent 中
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<PanelFilter>(tag, out var filter))
        {
            ViewModel.Filter = filter;
            Scroller.ScrollToTop();
        }
    }

    private void Card_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ItemViewModel vm) return;
        e.Handled = true;

        var mods = Keyboard.Modifiers;
        if ((mods & ModifierKeys.Control) != 0)
        {
            ViewModel.ToggleSelect(vm);
            return;
        }
        if ((mods & ModifierKeys.Shift) != 0)
        {
            ViewModel.SelectRange(vm);
            return;
        }

        if (e.ClickCount >= 2)
        {
            _dragItem = null;
            PasteToPreviousWindow(vm.Item);
            return;
        }

        // 検索や読み取り欄で入力したあとも、Enter・Del がカードに効くように
        if (Keyboard.FocusedElement is TextBox) Scroller.Focus();

        // ドラッグの準備。選んでいる複数の項目をつかんだときは、離すまで選択を変えない
        _dragItem = vm;
        _dragStart = e.GetPosition(this);
        (sender as UIElement)?.CaptureMouse();
        if (vm.IsSelected && ViewModel.SelectedCount > 1)
        {
            _deferSelectOnly = true;
            return;
        }
        _deferSelectOnly = false;
        SelectAndCopy(vm);
    }

    private void SelectAndCopy(ItemViewModel vm)
    {
        ViewModel.SelectOnly(vm);
        if (_app.CopyToClipboard(vm.Item)) ShowToast("コピーしました");
    }

    // ───────────── ドラッグで渡す ─────────────

    private ItemViewModel? _dragItem;
    private Point _dragStart;
    private bool _deferSelectOnly;
    private bool _dragging;

    private void Card_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem == null || e.LeftButton != MouseButtonState.Pressed || sender is not UIElement element) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(p.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        _dragItem = null;
        _deferSelectOnly = false;
        element.ReleaseMouseCapture();

        var items = ViewModel.SelectedItems;
        var data = _app.Paster.BuildDragData(items, _app.Settings.DragPasteMode);
        if (data == null) return;

        _dragging = true;
        try
        {
            var effect = DragDrop.DoDragDrop(element, data, DragDropEffects.Copy);
            if (effect != DragDropEffects.None)
                ShowToast(items.Count > 1 ? $"{items.Count} 件を渡しました" : "渡しました");
        }
        catch (Exception ex)
        {
            Log.Error("ドラッグに失敗", ex);
        }
        finally
        {
            _dragging = false;
        }
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        (sender as UIElement)?.ReleaseMouseCapture();
        if (_deferSelectOnly && _dragItem != null && (sender as FrameworkElement)?.DataContext == _dragItem)
            SelectAndCopy(_dragItem);
        _deferSelectOnly = false;
        _dragItem = null;
    }

    private void UpdateDragModeButton() =>
        DragModeButton.Content = $"貼り方：{PasteModes.ShortLabel(_app.Settings.DragPasteMode)} ▾";

    private void DragModeButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = DragModeButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(new MenuItem
        {
            Header = "ドラッグで渡すときの貼り方（テキストと画像が混ざっているとき）",
            IsEnabled = false,
        });
        foreach (var mode in PasteModes.ForDrag)
        {
            var mi = new MenuItem
            {
                Header = $"{PasteModes.Label(mode)}　―　{PasteModes.Description(mode)}",
                IsCheckable = true,
                IsChecked = _app.Settings.DragPasteMode == mode,
            };
            mi.Click += (_, _) =>
            {
                _app.Settings.DragPasteMode = mode;
                _app.Settings.Save();
                UpdateDragModeButton();
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    // ───────────── 検索 ─────────────

    private DispatcherTimer? _searchTimer;

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        var empty = SearchBox.Text.Length == 0;
        SearchPlaceholder.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;

        // 打っている途中で何度も絞り込まないよう、少し待ってから反映する
        _searchTimer ??= CreateSearchTimer();
        _searchTimer.Stop();
        if (empty) ApplySearch();
        else _searchTimer.Start();
    }

    private DispatcherTimer CreateSearchTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => ApplySearch();
        return timer;
    }

    private void ApplySearch()
    {
        _searchTimer?.Stop();
        if (ViewModel.SearchText == SearchBox.Text) return;
        ViewModel.SearchText = SearchBox.Text;
        Scroller.ScrollToTop();
    }

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // ↓ で検索欄から結果へ移る
        if (e.Key == Key.Down)
        {
            Scroller.Focus();
            e.Handled = true;
        }
    }

    private void SearchClear_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void ResetSearch()
    {
        _searchTimer?.Stop();
        SearchBox.Clear();
        ViewModel.SearchText = "";
        ViewModel.PinnedOnly = false;
    }

    // ───────────── 貼り付け ─────────────

    /// <summary>
    /// 選んでいる項目を貼る。1件ならそのまま。
    /// 複数なら、カーソルの近くに一覧を出して、十字キーで選びながら貼れるようにする。
    /// Shift+Enter のときは、貼り方（まとめて・1枚の画像 など）を選ぶポップアップを出す。
    /// </summary>
    private async void PasteSelection(bool forceChoose)
    {
        var items = ViewModel.SelectedItems;
        if (items.Count == 0) return;
        if (items.Count == 1 && !forceChoose)
        {
            PasteToPreviousWindow(items[0]);
            return;
        }

        var target = _previousWindow;
        if (target == IntPtr.Zero)
        {
            ShowToast("貼り付け先のアプリが分かりません");
            return;
        }

        var texts = items.Count(i => i.Kind == ClipKind.Text);
        var images = items.Count - texts;
        PasteMode mode;
        if (!forceChoose && _app.Settings.PasteAlwaysMode is { } always) mode = always;
        else if (!forceChoose)
        {
            // 一覧から選んで貼る
            HideImmediately();
            Native.SetForegroundWindow(target);
            await Task.Delay(100); // 元のアプリが前面に戻るのを待つ
            PastePicker.Open(_app, items, target);
            return;
        }
        else
        {
            HideImmediately();
            var chosen = PastePopup.Ask(_app.Settings, texts, images);
            if (chosen == null)
            {
                Native.SetForegroundWindow(target); // やめたときは元のアプリに戻す
                return;
            }
            mode = chosen.Value;
        }

        HideImmediately();
        Native.SetForegroundWindow(target);
        await Task.Delay(150); // 元のアプリが前面に戻るのを待つ
        await PastePicker.WaitModifiersReleased(includeCtrl: false);
        await _app.Paster.PasteAsync(items, mode);
    }

    /// <summary>クリップボードに入れて、元のアプリに Ctrl+V を送る。</summary>
    private async void PasteToPreviousWindow(ClipItem item)
    {
        _app.Paster.Sequence.Stop();
        if (!_app.CopyToClipboard(item)) return;

        var target = _previousWindow;
        HideImmediately();
        if (target == IntPtr.Zero) return;

        Native.SetForegroundWindow(target);
        await Task.Delay(120); // 元のアプリが前面に戻るのを待つ
        await PastePicker.WaitModifiersReleased(includeCtrl: false);
        Native.SendCtrlV();
    }

    private DispatcherTimer? _toastTimer;

    /// <summary>右上に短いお知らせを出す。withUndo のときは「元に戻す」も出して長めに表示する。</summary>
    private void ShowToast(string text, bool withUndo = false)
    {
        ToastText.Text = text;
        UndoButton.Visibility = withUndo ? Visibility.Visible : Visibility.Collapsed;
        Toast.Visibility = Visibility.Visible;

        _toastTimer?.Stop();
        _toastTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(withUndo ? 8000 : 1400),
        };
        _toastTimer.Tick += (_, _) => HideToast();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer?.Stop();
        Toast.Visibility = Visibility.Collapsed;
        UndoButton.Visibility = Visibility.Collapsed;
    }
}
