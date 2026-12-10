using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Hikidashi;

/// <summary>
/// 設定画面。段階2では「履歴」タブ（保存先・週ごとの使用容量・期間を指定して削除・ごみ箱）。
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly App _app;

    public SettingsWindow(App app)
    {
        InitializeComponent();
        _app = app;

        FolderText.Text = app.Store.Root;
        TrashNote.Text = app.Settings.TrashRetentionDays > 0
            ? $"削除したものは {app.Settings.TrashRetentionDays} 日間ここに残り、元に戻せます。過ぎたものは自動で完全に削除されます。"
            : "ごみ箱は使わない設定です（削除するとすぐに完全に消えます）。";

        var today = DateTime.Today;
        FromDate.SelectedDate = today.AddDays(-7);
        ToDate.SelectedDate = today;

        app.Store.Changed += OnStoreChanged;
        Closed += (_, _) =>
        {
            app.Store.Changed -= OnStoreChanged;
            app.ResumeHotkeys(); // 入力中に閉じられたとき用
        };

        ShotFolderText.Text = app.Settings.ResolveScreenshotFolder();
        BuildHotkeyRows();
        BuildPasteSettings();
        BuildOpacityRows();
        BuildOcrLanguages();
        BuildTranslation();
        BuildGeneral();
        Refresh();
    }

    // ───────────── 全般 ─────────────

    private void BuildGeneral()
    {
        DesktopShortcutCheck.IsChecked = Shortcuts.Exists(Shortcuts.DesktopPath);
        StartupShortcutCheck.IsChecked = Shortcuts.Exists(Shortcuts.StartupPath);
        KeepPanelOpenCheck.IsChecked = _app.Settings.KeepPanelOpen;

        if (Shortcuts.IsRunningFromTemp)
        {
            DesktopShortcutCheck.IsEnabled = false;
            StartupShortcutCheck.IsEnabled = false;
            ShortcutStatus.Text = "zip を展開してから開くと、ここを変えられます。";
        }
    }

    private void DesktopShortcut_Click(object sender, RoutedEventArgs e) =>
        ChangeShortcut(DesktopShortcutCheck, Shortcuts.DesktopPath);

    private void StartupShortcut_Click(object sender, RoutedEventArgs e) =>
        ChangeShortcut(StartupShortcutCheck, Shortcuts.StartupPath);

    private void ChangeShortcut(CheckBox box, string path)
    {
        var ok = Shortcuts.Set(path, box.IsChecked == true);
        box.IsChecked = Shortcuts.Exists(path); // できなかったときは元の状態に戻す
        if (ok) SetStatus(ShortcutStatus, "✓ 保存しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
        else SetStatus(ShortcutStatus, "⚠ 変更できませんでした", new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C)));
    }

    private void KeepPanelOpen_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.KeepPanelOpen = KeepPanelOpenCheck.IsChecked == true;
        _app.Settings.Save();
    }

    // ───────────── 翻訳 ─────────────

    private bool _translationLoading;

    private void BuildTranslation()
    {
        _translationLoading = true;
        var s = _app.Settings;

        foreach (var engine in Enum.GetValues<TranslationEngine>())
            EngineBox.Items.Add(new ComboBoxItem { Content = Translator.EngineName(engine), Tag = engine });
        EngineBox.SelectedItem = EngineBox.Items.OfType<ComboBoxItem>().First(i => (TranslationEngine)i.Tag == s.TranslationEngine);

        FromBox.Items.Add(new ComboBoxItem { Content = "自動判定", Tag = "auto" });
        foreach (var l in Translator.Languages)
        {
            FromBox.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Code });
            ToBox.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Code });
        }
        FromBox.SelectedItem = FromBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.TranslateFrom)
                               ?? FromBox.Items[0];
        ToBox.SelectedItem = ToBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == s.TranslateTo)
                             ?? ToBox.Items[0];

        OllamaUrlBox.Text = s.OllamaUrl;
        OllamaModelBox.Text = s.OllamaModel;
        InstructionBox.Text = s.TranslationInstruction;
        ConfirmExternalBox.IsChecked = s.ConfirmExternalSend;

        _translationLoading = false;
        UpdateEnginePanels();
    }

    private TranslationEngine SelectedEngine =>
        EngineBox.SelectedItem is ComboBoxItem { Tag: TranslationEngine e } ? e : TranslationEngine.Ollama;

    private void UpdateEnginePanels()
    {
        _translationLoading = true;
        var e = SelectedEngine;
        OllamaPanel.Visibility = e == TranslationEngine.Ollama ? Visibility.Visible : Visibility.Collapsed;
        KeyPanel.Visibility = e == TranslationEngine.Ollama ? Visibility.Collapsed : Visibility.Visible;
        ModelPanel.Visibility = e is TranslationEngine.Claude or TranslationEngine.OpenAI ? Visibility.Visible : Visibility.Collapsed;

        EngineDesc.Text = e switch
        {
            TranslationEngine.Ollama =>
                "無料。文章は PC の外に出ません。Ollama を起動しておく必要があります。精度と速さはモデル次第です。",
            TranslationEngine.DeepL =>
                "自然な訳が得意です。無料枠あり（超えると有料）。文章は DeepL に送信されます。",
            TranslationEngine.Google =>
                "対応言語が多いです。無料枠あり（超えると有料）。文章は Google に送信されます。Google Cloud の登録が必要です。",
            TranslationEngine.Claude =>
                "文脈に強く、「です・ます調で」などの指示も使えます。有料（少量なら安い）。文章は Anthropic に送信されます。",
            TranslationEngine.OpenAI =>
                "「です・ます調で」などの指示も使えます。有料（少量なら安い）。文章は OpenAI に送信されます。",
            _ => "",
        };

        KeyHelp.Text = e switch
        {
            TranslationEngine.DeepL => "DeepL のサイトで「DeepL API」のアカウントを作ると、アカウント画面で API キーを確認できます（無料プランのキーは「:fx」で終わります）。",
            TranslationEngine.Google => "Google Cloud コンソールで「Cloud Translation API」を有効にして、「認証情報」から API キーを作ります。",
            TranslationEngine.Claude => "Claude Console（platform.claude.com）の「API Keys」で作れます。",
            TranslationEngine.OpenAI => "OpenAI のサイト（platform.openai.com）の「API keys」で作れます。",
            _ => "",
        };

        if (e == TranslationEngine.Claude)
        {
            ModelBox.Text = _app.Settings.ClaudeModel;
            ModelHelp.Text = "例：claude-opus-5-5、claude-sonnet-5-5、claude-haiku-5-5（安い）";
        }
        else if (e == TranslationEngine.OpenAI)
        {
            ModelBox.Text = _app.Settings.OpenAIModel;
            ModelHelp.Text = "例：gpt-4o-mini";
        }

        ApiKeyBox.Password = "";
        UpdateKeyStatus();
        _translationLoading = false;
    }

    private void UpdateKeyStatus()
    {
        var name = Translator.CredentialName(SelectedEngine);
        if (name == null) return;
        var saved = CredentialStore.Exists(name);
        KeyStatus.Text = saved
            ? "✓ 保存済み（Windows の資格情報マネージャーに保存しています）"
            : "未登録";
        KeyStatus.Foreground = saved ? new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)) : Brushes.Gray;
    }

    private void Engine_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_translationLoading) return;
        _app.Settings.TranslationEngine = SelectedEngine;
        _app.Settings.Save();
        TestResult.Text = "";
        UpdateEnginePanels();
    }

    private void Lang_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_translationLoading) return;
        if (FromBox.SelectedItem is ComboBoxItem { Tag: string from }) _app.Settings.TranslateFrom = from;
        if (ToBox.SelectedItem is ComboBoxItem { Tag: string to }) _app.Settings.TranslateTo = to;
        _app.Settings.Save();
    }

    private void OllamaUrl_Changed(object sender, TextChangedEventArgs e)
    {
        if (_translationLoading) return;
        _app.Settings.OllamaUrl = OllamaUrlBox.Text.Trim();
        _app.Settings.Save();
    }

    private void OllamaModel_Changed(object sender, RoutedEventArgs e)
    {
        if (_translationLoading) return;
        _app.Settings.OllamaModel = OllamaModelBox.Text.Trim();
        _app.Settings.Save();
    }

    private void OllamaModel_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_translationLoading || OllamaModelBox.SelectedItem is not string model) return;
        _app.Settings.OllamaModel = model;
        _app.Settings.Save();
    }

    private async void FetchOllamaModels_Click(object sender, RoutedEventArgs e)
    {
        OllamaStatus.Text = "取得しています…";
        try
        {
            var models = await Translator.GetOllamaModelsAsync(_app.Settings.OllamaUrl);
            var current = OllamaModelBox.Text;
            _translationLoading = true;
            OllamaModelBox.Items.Clear();
            foreach (var m in models) OllamaModelBox.Items.Add(m);
            OllamaModelBox.Text = current;
            _translationLoading = false;
            OllamaStatus.Text = models.Count == 0
                ? "Ollama にモデルが入っていません。`ollama pull モデル名` で入れてください。"
                : $"{models.Count} 個のモデルが見つかりました。一覧から選べます。";
        }
        catch (Exception ex)
        {
            Log.Error("Ollama のモデル一覧を取得できませんでした", ex);
            OllamaStatus.Text = $"Ollama に接続できませんでした（{_app.Settings.OllamaUrl}）。Ollama が起動しているか確認してください。";
        }
    }

    private void SaveKey_Click(object sender, RoutedEventArgs e)
    {
        var name = Translator.CredentialName(SelectedEngine);
        var key = ApiKeyBox.Password.Trim();
        if (name == null || key.Length == 0) return;
        if (!CredentialStore.Save(name, key))
        {
            KeyStatus.Text = "⚠ 保存できませんでした";
            KeyStatus.Foreground = Brushes.OrangeRed;
            return;
        }
        ApiKeyBox.Password = "";
        UpdateKeyStatus();
    }

    private void DeleteKey_Click(object sender, RoutedEventArgs e)
    {
        var name = Translator.CredentialName(SelectedEngine);
        if (name == null || !CredentialStore.Exists(name)) return;
        if (!ConfirmDialog.Ask(this, $"{Translator.EngineName(SelectedEngine)} の API キーを削除しますか？", "", 0, out _))
            return;
        CredentialStore.Delete(name);
        UpdateKeyStatus();
    }

    private void Model_Changed(object sender, TextChangedEventArgs e)
    {
        if (_translationLoading) return;
        if (SelectedEngine == TranslationEngine.Claude) _app.Settings.ClaudeModel = ModelBox.Text.Trim();
        else if (SelectedEngine == TranslationEngine.OpenAI) _app.Settings.OpenAIModel = ModelBox.Text.Trim();
        _app.Settings.Save();
    }

    private void Instruction_Changed(object sender, TextChangedEventArgs e)
    {
        if (_translationLoading) return;
        _app.Settings.TranslationInstruction = InstructionBox.Text;
        _app.Settings.Save();
    }

    private void ConfirmExternal_Changed(object sender, RoutedEventArgs e)
    {
        if (_translationLoading) return;
        _app.Settings.ConfirmExternalSend = ConfirmExternalBox.IsChecked == true;
        _app.Settings.Save();
    }

    private async void TestTranslate_Click(object sender, RoutedEventArgs e)
    {
        // モデル名の入力途中でも、今の内容で試す
        if (SelectedEngine == TranslationEngine.Ollama) _app.Settings.OllamaModel = OllamaModelBox.Text.Trim();

        TestButton.IsEnabled = false;
        TestResult.Foreground = Brushes.Gray;
        TestResult.Text = "翻訳しています…";
        var result = await Translator.TranslateAsync("Hello! This is a translation test.", _app.Settings, CancellationToken.None);
        TestButton.IsEnabled = true;
        TestResult.Foreground = result.Success ? Brushes.Black : Brushes.OrangeRed;
        TestResult.Text = result.Success ? "結果：" + result.Text : "⚠ " + result.Error;
    }

    // ───────────── 文字の読み取り（OCR） ─────────────

    private bool _ocrLoading;

    private void BuildOcrLanguages()
    {
        _ocrLoading = true;
        var langs = OcrService.AvailableLanguages();
        OcrLanguageBox.Items.Clear();
        OcrLanguageBox.Items.Add(new ComboBoxItem { Content = "自動（Windows の言語設定に合わせる）", Tag = "" });
        foreach (var (tag, name) in langs)
            OcrLanguageBox.Items.Add(new ComboBoxItem { Content = $"{name}（{tag}）", Tag = tag });

        var current = _app.Settings.OcrLanguage ?? "";
        OcrLanguageBox.SelectedItem = OcrLanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Tag, current, StringComparison.OrdinalIgnoreCase))
            ?? OcrLanguageBox.Items[0];

        OcrInfo.Text = langs.Count == 0
            ? "⚠ 文字の読み取りに使える言語が入っていません。Windows の設定 →「時刻と言語」→「言語と地域」で、" +
              "日本語の「…」→「言語のオプション」から「光学式文字認識」を追加してください。"
            : $"使える言語：{string.Join("、", langs.Select(l => l.Name))}\n" +
              "ほかの言語を読みたいときは、Windows の言語設定でその言語の「光学式文字認識」を追加してください。";
        if (langs.Count == 0) OcrInfo.Foreground = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));
        _ocrLoading = false;
    }

    private void OcrLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_ocrLoading || OcrLanguageBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        _app.Settings.OcrLanguage = tag == "" ? null : tag;
        _app.Settings.Save();
    }

    private void OpenLanguageSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:regionlanguage")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Windows の設定を開けませんでした", ex);
        }
    }

    // ───────────── 複数の項目を貼るとき ─────────────

    private bool _pasteLoading;
    private readonly List<(string Name, HotkeyBox Box)> _popupKeyBoxes = new();

    private void BuildPasteSettings()
    {
        _pasteLoading = true;
        PasteDefaultBox.Items.Add(new ComboBoxItem { Content = "一覧から選んで貼る（カーソルの近くに出す）", Tag = null });
        foreach (var mode in PasteModes.All)
            PasteDefaultBox.Items.Add(new ComboBoxItem
            {
                Content = $"いつも「{PasteModes.Label(mode)}」　―　{PasteModes.Description(mode)}",
                Tag = mode,
            });
        PasteDefaultBox.SelectedItem = PasteDefaultBox.Items.OfType<ComboBoxItem>()
            .First(i => (PasteMode?)i.Tag == _app.Settings.PasteAlwaysMode);
        _pasteLoading = false;

        var rows = new (string Name, string Label)[]
        {
            (nameof(AppSettings.PopupKeyUp), "上へ"),
            (nameof(AppSettings.PopupKeyDown), "下へ"),
            (nameof(AppSettings.PopupKeyOk), "決定"),
            (nameof(AppSettings.PopupKeyCancel), "やめる"),
        };
        for (var r = 0; r < rows.Length; r++)
        {
            PopupKeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
            {
                Text = rows[r].Label,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 6),
            };
            var box = new HotkeyBox { PlainKey = true, Tag = rows[r].Name, Hotkey = GetPopupKey(rows[r].Name) };
            box.HotkeyEntered += OnPopupKeyEntered;
            Grid.SetRow(label, r);
            Grid.SetRow(box, r);
            Grid.SetColumn(box, 1);
            PopupKeyGrid.Children.Add(label);
            PopupKeyGrid.Children.Add(box);
            _popupKeyBoxes.Add((rows[r].Name, box));
        }

        BuildPickerSettings();

        foreach (var box in new[] { PanelPasteKeyBox, PanelChooseKeyBox })
        {
            box.Formatter = HotkeyFormat.Display;
            box.HotkeyEntered += OnPanelKeyEntered;
            box.RecordingStarted += _app.SuspendHotkeys;
            box.RecordingEnded += _app.ResumeHotkeys;
        }
        ShowPanelKeys();
    }

    // ───────────── パネルで貼り付けるキー ─────────────

    private void ShowPanelKeys()
    {
        PanelPasteKeyBox.Hotkey = _app.Settings.PanelPasteKey;
        PanelChooseKeyBox.Hotkey = _app.Settings.PanelChooseKey;
    }

    private void OnPanelKeyEntered(HotkeyBox box, string text)
    {
        var s = _app.Settings;
        var isPaste = box == PanelPasteKeyBox;
        var shown = HotkeyFormat.Display(text);

        string? error = null;
        if (!HotkeyFormat.TryParseCombo(text, out var mods, out _) || (mods & Native.MOD_WIN) != 0)
            error = "⚠ このキーは使えません";
        else if (new[] { "Escape", "Delete", "Ctrl+F" }.Any(k => HotkeyFormat.SameKey(k, text)))
            error = $"⚠ 「{shown}」はパネルで別の働き（閉じる・削除・検索）があるため使えません";
        else if (HotkeyFormat.SameKey(isPaste ? s.PanelChooseKey : s.PanelPasteKey, text))
            error = $"⚠ 「{shown}」はもう一方の操作で使っています";
        else if (App.HotkeyActions.Any(a => HotkeyFormat.SameKey(s.GetHotkey(a), text)))
            error = $"⚠ 「{shown}」は上のショートカットキーで使っています";

        if (error != null)
        {
            SetStatus(PanelKeyStatus, error, new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C)));
            return;
        }

        if (isPaste) s.PanelPasteKey = text;
        else s.PanelChooseKey = text;
        s.Save();
        ShowPanelKeys();
        SetStatus(PanelKeyStatus, "✓ 保存しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    private void ResetPanelKeys_Click(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings();
        _app.Settings.PanelPasteKey = d.PanelPasteKey;
        _app.Settings.PanelChooseKey = d.PanelChooseKey;
        _app.Settings.Save();
        ShowPanelKeys();
        SetStatus(PanelKeyStatus, "✓ 初期設定に戻しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    // ───────────── 背景の不透明度 ─────────────

    private readonly List<(Slider Slider, Action<int> Set, Func<AppSettings, int> Get)> _opacityRows = new();

    private void BuildOpacityRows()
    {
        var rows = new (string Label, Func<AppSettings, int> Get, Action<int> Set)[]
        {
            ("パネル（履歴）", s => s.PanelOpacity, v => _app.Settings.PanelOpacity = v),
            ("貼り付けの一覧", s => s.PickerOpacity, v => _app.Settings.PickerOpacity = v),
            ("「貼り方を選ぶ」ポップアップ", s => s.PastePopupOpacity, v => _app.Settings.PastePopupOpacity = v),
        };
        for (var r = 0; r < rows.Length; r++)
        {
            var (text, get, set) = rows[r];
            OpacityGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 6) };
            var slider = new Slider
            {
                Minimum = 20,
                Maximum = 100,
                TickFrequency = 5,
                IsSnapToTickEnabled = true,
                SmallChange = 5,
                LargeChange = 10,
                Value = Math.Clamp(get(_app.Settings), 20, 100),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var value = new TextBlock
            {
                Text = $"{(int)slider.Value}%",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
            };
            slider.ValueChanged += (_, e) =>
            {
                var v = (int)Math.Round(e.NewValue);
                value.Text = $"{v}%";
                set(v);
                _app.Settings.Save();
            };
            Grid.SetRow(label, r);
            Grid.SetRow(slider, r);
            Grid.SetColumn(slider, 1);
            Grid.SetRow(value, r);
            Grid.SetColumn(value, 2);
            OpacityGrid.Children.Add(label);
            OpacityGrid.Children.Add(slider);
            OpacityGrid.Children.Add(value);
            _opacityRows.Add((slider, set, get));
        }
    }

    private void ResetOpacity_Click(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings();
        foreach (var (slider, _, get) in _opacityRows) slider.Value = get(d); // ValueChanged で保存される
    }

    // ───────────── 貼り付けの一覧の操作キー ─────────────

    private readonly List<(string Name, HotkeyBox Box)> _pickerKeyBoxes = new();
    private bool _pickerLoading;

    private static readonly (string Name, string Label)[] PickerKeyRows =
    {
        (nameof(AppSettings.PickerKeyUp), "上へ"),
        (nameof(AppSettings.PickerKeyDown), "下へ"),
        (nameof(AppSettings.PickerKeyPaste), "選んでいる項目を貼る"),
        (nameof(AppSettings.PickerKeyCopy), "コピーして待機中にする"),
        (nameof(AppSettings.PickerKeyPasteAll), "全部を順に貼って閉じる"),
        (nameof(AppSettings.PickerKeyClose), "閉じる"),
    };

    private static readonly (string Value, string Label)[] PickerWheelChoices =
    {
        ("Ctrl", "Ctrl"),
        ("Shift", "Shift"),
        ("Alt", "Alt"),
        ("", "使わない（ホイール・番号キーで選ばない）"),
    };

    private void BuildPickerSettings()
    {
        for (var r = 0; r < PickerKeyRows.Length; r++)
        {
            var (name, text) = PickerKeyRows[r];
            PickerKeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 6),
            };
            var box = new HotkeyBox
            {
                AnyKey = true,
                Formatter = HotkeyFormat.Display,
                Tag = name,
                Hotkey = GetPickerKey(name),
            };
            box.HotkeyEntered += OnPickerKeyEntered;
            box.RecordingStarted += _app.SuspendHotkeys;
            box.RecordingEnded += _app.ResumeHotkeys;
            Grid.SetRow(label, r);
            Grid.SetRow(box, r);
            Grid.SetColumn(box, 1);
            PickerKeyGrid.Children.Add(label);
            PickerKeyGrid.Children.Add(box);
            _pickerKeyBoxes.Add((name, box));
        }

        _pickerLoading = true;
        foreach (var (value, text) in PickerWheelChoices)
            PickerWheelBox.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        SelectPickerWheel();
        _pickerLoading = false;
    }

    private void SelectPickerWheel()
    {
        var current = _app.Settings.PickerWheelModifier ?? "";
        PickerWheelBox.SelectedItem = PickerWheelBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Tag, current, StringComparison.OrdinalIgnoreCase))
            ?? PickerWheelBox.Items[0];
    }

    private string GetPickerKey(string name) => name switch
    {
        nameof(AppSettings.PickerKeyUp) => _app.Settings.PickerKeyUp,
        nameof(AppSettings.PickerKeyDown) => _app.Settings.PickerKeyDown,
        nameof(AppSettings.PickerKeyPaste) => _app.Settings.PickerKeyPaste,
        nameof(AppSettings.PickerKeyCopy) => _app.Settings.PickerKeyCopy,
        nameof(AppSettings.PickerKeyPasteAll) => _app.Settings.PickerKeyPasteAll,
        _ => _app.Settings.PickerKeyClose,
    };

    private void SetPickerKey(string name, string value)
    {
        switch (name)
        {
            case nameof(AppSettings.PickerKeyUp): _app.Settings.PickerKeyUp = value; break;
            case nameof(AppSettings.PickerKeyDown): _app.Settings.PickerKeyDown = value; break;
            case nameof(AppSettings.PickerKeyPaste): _app.Settings.PickerKeyPaste = value; break;
            case nameof(AppSettings.PickerKeyCopy): _app.Settings.PickerKeyCopy = value; break;
            case nameof(AppSettings.PickerKeyPasteAll): _app.Settings.PickerKeyPasteAll = value; break;
            default: _app.Settings.PickerKeyClose = value; break;
        }
    }

    private static uint ModifierFlag(string name) => name.ToLowerInvariant() switch
    {
        "ctrl" => Native.MOD_CONTROL,
        "shift" => Native.MOD_SHIFT,
        "alt" => Native.MOD_ALT,
        _ => 0,
    };

    /// <summary>「修飾キー＋数字」（その番号を貼る）とぶつかるか。</summary>
    private static bool ClashesWithNumber(string combo, string wheelModifier)
    {
        var mod = ModifierFlag(wheelModifier);
        if (mod == 0 || !HotkeyFormat.TryParseCombo(combo, out var m, out var vk)) return false;
        return m == mod && (vk is >= 0x31 and <= 0x39 or >= 0x61 and <= 0x69);
    }

    private void OnPickerKeyEntered(HotkeyBox box, string text)
    {
        if (box.Tag is not string name) return;
        var warn = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));
        var shown = HotkeyFormat.Display(text);

        string? error = null;
        if (string.IsNullOrEmpty(text) || !HotkeyFormat.TryParseCombo(text, out _, out _))
            error = "⚠ このキーは使えません";
        else if (_pickerKeyBoxes.Any(p => p.Name != name && HotkeyFormat.SameKey(GetPickerKey(p.Name), text)))
            error = $"⚠ 「{shown}」はほかの操作で使っています";
        else if (ClashesWithNumber(text, _app.Settings.PickerWheelModifier))
            error = $"⚠ 「{shown}」は「その番号を貼る」で使うため使えません";

        if (error != null)
        {
            SetStatus(PickerKeyStatus, error, warn);
            box.Hotkey = GetPickerKey(name);
            return;
        }

        SetPickerKey(name, text);
        _app.Settings.Save();
        box.Hotkey = text;
        var note = text.Contains('+') ? "" : "（このキーは、一覧が出ている間は貼り付け先に届きません）";
        SetStatus(PickerKeyStatus, "✓ 保存しました" + note, new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    private void PickerWheelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pickerLoading || PickerWheelBox.SelectedItem is not ComboBoxItem item) return;
        var value = (string)item.Tag;
        var clash = _pickerKeyBoxes.FirstOrDefault(p => ClashesWithNumber(GetPickerKey(p.Name), value));
        if (clash.Box != null)
        {
            SetStatus(PickerKeyStatus,
                $"⚠ 「{HotkeyFormat.Display(GetPickerKey(clash.Name))}」とぶつかるため、{value} は選べません",
                new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C)));
            _pickerLoading = true;
            SelectPickerWheel();
            _pickerLoading = false;
            return;
        }
        _app.Settings.PickerWheelModifier = value;
        _app.Settings.Save();
        SetStatus(PickerKeyStatus, "✓ 保存しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    private void ResetPickerKeys_Click(object sender, RoutedEventArgs e)
    {
        var d = new AppSettings();
        _app.Settings.PickerKeyUp = d.PickerKeyUp;
        _app.Settings.PickerKeyDown = d.PickerKeyDown;
        _app.Settings.PickerKeyPaste = d.PickerKeyPaste;
        _app.Settings.PickerKeyCopy = d.PickerKeyCopy;
        _app.Settings.PickerKeyPasteAll = d.PickerKeyPasteAll;
        _app.Settings.PickerKeyClose = d.PickerKeyClose;
        _app.Settings.PickerWheelModifier = d.PickerWheelModifier;
        _app.Settings.Save();
        foreach (var (name, box) in _pickerKeyBoxes) box.Hotkey = GetPickerKey(name);
        _pickerLoading = true;
        SelectPickerWheel();
        _pickerLoading = false;
        SetStatus(PickerKeyStatus, "✓ 初期設定に戻しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    private void PasteDefaultBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_pasteLoading || PasteDefaultBox.SelectedItem is not ComboBoxItem item) return;
        _app.Settings.PasteAlwaysMode = (PasteMode?)item.Tag;
        _app.Settings.Save();
    }

    /// <summary>設定に保存してある名前を、表示用の名前（Return → Enter など）にする。</summary>
    private string GetPopupKey(string name)
    {
        var value = name switch
        {
            nameof(AppSettings.PopupKeyUp) => _app.Settings.PopupKeyUp,
            nameof(AppSettings.PopupKeyDown) => _app.Settings.PopupKeyDown,
            nameof(AppSettings.PopupKeyOk) => _app.Settings.PopupKeyOk,
            _ => _app.Settings.PopupKeyCancel,
        };
        return HotkeyFormat.TryParseKey(value, out var key) ? HotkeyFormat.KeyName(key) : value;
    }

    private void SetPopupKey(string name, string value)
    {
        switch (name)
        {
            case nameof(AppSettings.PopupKeyUp): _app.Settings.PopupKeyUp = value; break;
            case nameof(AppSettings.PopupKeyDown): _app.Settings.PopupKeyDown = value; break;
            case nameof(AppSettings.PopupKeyOk): _app.Settings.PopupKeyOk = value; break;
            default: _app.Settings.PopupKeyCancel = value; break;
        }
    }

    private void OnPopupKeyEntered(HotkeyBox box, string text)
    {
        if (box.Tag is not string name) return;
        var warn = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));

        if (!HotkeyFormat.TryParseKey(text, out var key))
        {
            SetStatus(PopupKeyStatus, "⚠ このキーは使えません", warn);
            box.Hotkey = GetPopupKey(name);
            return;
        }
        if (key is >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9)
        {
            SetStatus(PopupKeyStatus, $"⚠ 「{text}」はポップアップで別の働きがあるため使えません", warn);
            box.Hotkey = GetPopupKey(name);
            return;
        }
        var dup = _popupKeyBoxes.FirstOrDefault(p => p.Name != name &&
            HotkeyFormat.TryParseKey(GetPopupKey(p.Name), out var other) && other == key);
        if (dup.Box != null)
        {
            SetStatus(PopupKeyStatus, $"⚠ 「{text}」はほかの操作で使っています", warn);
            box.Hotkey = GetPopupKey(name);
            return;
        }

        SetPopupKey(name, text);
        _app.Settings.Save();
        box.Hotkey = GetPopupKey(name);
        SetStatus(PopupKeyStatus, "✓ 保存しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    private void ResetPopupKeys_Click(object sender, RoutedEventArgs e)
    {
        var defaults = new AppSettings();
        _app.Settings.PopupKeyUp = defaults.PopupKeyUp;
        _app.Settings.PopupKeyDown = defaults.PopupKeyDown;
        _app.Settings.PopupKeyOk = defaults.PopupKeyOk;
        _app.Settings.PopupKeyCancel = defaults.PopupKeyCancel;
        _app.Settings.Save();
        foreach (var (name, box) in _popupKeyBoxes) box.Hotkey = GetPopupKey(name);
        SetStatus(PopupKeyStatus, "✓ 初期設定に戻しました", new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
    }

    // ───────────── ショートカット ─────────────

    private readonly Dictionary<HotkeyAction, (HotkeyBox Box, TextBlock Status)> _hotkeyRows = new();

    private void BuildHotkeyRows()
    {
        var row = 0;
        foreach (var action in App.HotkeyActions)
        {
            HotkeyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var available = App.IsHotkeyActionAvailable(action);

            var label = new TextBlock
            {
                Text = App.HotkeyLabel(action),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 6),
                Foreground = available ? Brushes.Black : Brushes.Gray,
            };
            var box = new HotkeyBox { Hotkey = _app.Settings.GetHotkey(action), IsEnabled = available, Tag = action };
            box.HotkeyEntered += OnHotkeyEntered;
            box.RecordingStarted += _app.SuspendHotkeys;
            box.RecordingEnded += _app.ResumeHotkeys;

            var clear = new Button
            {
                Content = "解除",
                MinWidth = 0,
                Padding = new Thickness(10, 3, 10, 3),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = available,
            };
            clear.Click += (_, _) => OnHotkeyEntered(box, "");

            var status = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
            };

            Grid.SetRow(label, row);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            Grid.SetRow(clear, row);
            Grid.SetColumn(clear, 2);
            Grid.SetRow(status, row);
            Grid.SetColumn(status, 3);
            HotkeyGrid.Children.Add(label);
            HotkeyGrid.Children.Add(box);
            HotkeyGrid.Children.Add(clear);
            HotkeyGrid.Children.Add(status);
            _hotkeyRows[action] = (box, status);

            if (available) ShowHotkeyStatus(action, _app.GetHotkeyStatus(action), null);
            else SetStatus(status, "段階4で使えるようになります", Brushes.Gray);
            row++;
        }
    }

    private void OnHotkeyEntered(HotkeyBox box, string hotkey)
    {
        if (box.Tag is not HotkeyAction action) return;
        var result = _app.ChangeHotkey(action, hotkey);

        // 登録できなかったときは、元のキーに戻す
        box.Hotkey = _app.Settings.GetHotkey(action);
        ShowHotkeyStatus(action, result.Status, result.DuplicateOf, attempted: hotkey);
    }

    private void ShowHotkeyStatus(HotkeyAction action, HotkeyStatus status, HotkeyAction? dupOf, string? attempted = null)
    {
        var text = _app.Settings.GetHotkey(action);
        var (_, label) = _hotkeyRows[action];
        var warn = new SolidColorBrush(Color.FromRgb(0xC2, 0x41, 0x0C));
        switch (status)
        {
            case HotkeyStatus.Ok:
                var note = text.Contains("PrintScreen", StringComparison.OrdinalIgnoreCase)
                    ? "（下の PrintScreen の案内も見てください）"
                    : "";
                SetStatus(label, "✓ 使えます" + note, new SolidColorBrush(Color.FromRgb(0x15, 0x80, 0x3D)));
                break;
            case HotkeyStatus.None:
                SetStatus(label, "未設定", Brushes.Gray);
                break;
            case HotkeyStatus.InUse:
                SetStatus(label, attempted != null
                    ? $"⚠ 「{attempted}」はほかのアプリが使っているため登録できません"
                    : "⚠ ほかのアプリが使っているため登録できませんでした。別のキーにしてください", warn);
                break;
            case HotkeyStatus.Duplicate:
                SetStatus(label, $"⚠ 「{attempted}」は「{App.HotkeyLabel(dupOf ?? action)}」で使っています", warn);
                break;
            case HotkeyStatus.Invalid:
                SetStatus(label, "⚠ このキーは使えません", warn);
                break;
        }
    }

    private static void SetStatus(TextBlock tb, string text, Brush brush)
    {
        tb.Text = text;
        tb.Foreground = brush;
    }

    private void OpenWindowsKeyboardSettings_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:easeofaccess-keyboard")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("Windows の設定を開けませんでした", ex);
        }
    }

    // ───────────── 撮影 ─────────────

    private void OpenShotFolder_Click(object sender, RoutedEventArgs e)
    {
        var folder = _app.Settings.ResolveScreenshotFolder();
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Log.Error("フォルダを開けませんでした", ex);
        }
    }

    private void ChangeShotFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "スクリーンショットの保存先を選ぶ",
            InitialDirectory = _app.Settings.ResolveScreenshotFolder(),
        };
        if (dlg.ShowDialog(this) != true) return;
        _app.Settings.ScreenshotFolder = dlg.FolderName;
        _app.Settings.Save();
        ShotFolderText.Text = _app.Settings.ResolveScreenshotFolder();
    }

    private void ResetShotFolder_Click(object sender, RoutedEventArgs e)
    {
        _app.Settings.ScreenshotFolder = null;
        _app.Settings.Save();
        ShotFolderText.Text = _app.Settings.ResolveScreenshotFolder();
    }

    private void StartCapture_Click(object sender, RoutedEventArgs e)
    {
        // 設定画面が写らないよう、最小化してから撮る
        WindowState = WindowState.Minimized;
        Dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(300);
            _app.StartCapture();
        });
    }

    private void OnStoreChanged()
    {
        if (IsLoaded) Refresh();
    }

    private void Refresh()
    {
        // 使用容量
        var usage = _app.Store.GetUsage();
        var max = usage.Count > 0 ? usage.Max(u => u.Bytes) : 0;
        UsageList.ItemsSource = usage.Select(u => new UsageRow(u, max)).ToList();
        UsageEmpty.Visibility = usage.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var total = usage.Sum(u => u.Bytes);
        var trash = _app.Store.TrashSize();
        TotalText.Text = $"合計 {FormatSize(total)}（{usage.Sum(u => u.ItemCount)} 件）"
                         + (trash > 0 ? $"　＋　ごみ箱 {FormatSize(trash)}" : "");

        // ごみ箱
        var rows = _app.Store.Trash.Select(b => new TrashRow(b, _app.Store.BatchSize(b))).ToList();
        TrashList.ItemsSource = rows;
        TrashEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTrashButton.IsEnabled = rows.Count > 0;

        UpdateRangeInfo();
    }

    // ───────────── 週を削除 ─────────────

    private void DeleteWeek_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not UsageRow row) return;
        var items = _app.Store.All.Where(i => i.WeekKey == row.WeekKey).ToList();
        _app.ConfirmAndDelete(this, items, row.Title, protectPinned: true);
    }

    // ───────────── 期間を指定して削除 ─────────────

    private bool TryGetRange(out DateTime from, out DateTime to)
    {
        from = FromDate.SelectedDate ?? default;
        to = ToDate.SelectedDate ?? default;
        if (FromDate.SelectedDate == null || ToDate.SelectedDate == null) return false;
        if (from > to) (from, to) = (to, from);
        return true;
    }

    private List<ClipItem> ItemsInRange(DateTime from, DateTime to) =>
        _app.Store.All.Where(i => i.CreatedAt.Date >= from.Date && i.CreatedAt.Date <= to.Date).ToList();

    private void Range_Changed(object? sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateRangeInfo();

    private void UpdateRangeInfo()
    {
        if (RangeInfo == null) return; // InitializeComponent 中
        if (!TryGetRange(out var from, out var to))
        {
            RangeInfo.Text = "開始日と終了日を選んでください。";
            RangeDeleteButton.IsEnabled = false;
            return;
        }
        var items = ItemsInRange(from, to);
        var pinned = items.Count(i => i.Pinned);
        RangeInfo.Text = $"対象：{items.Count} 件" + (pinned > 0 ? $"（うちピン留め {pinned} 件）" : "")
                         + "　※ 開始日と終了日も含みます";
        RangeDeleteButton.IsEnabled = items.Count > 0;
    }

    private void DeleteRange_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetRange(out var from, out var to)) return;
        var label = from == to ? $"{from:yyyy'/'M'/'d}" : $"{from:yyyy'/'M'/'d}〜{to:yyyy'/'M'/'d}";
        _app.ConfirmAndDelete(this, ItemsInRange(from, to), label, protectPinned: true);
    }

    // ───────────── ごみ箱 ─────────────

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TrashRow row) _app.Store.Restore(row.Batch);
    }

    private void Purge_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TrashRow row) return;
        if (ConfirmDialog.Ask(this, $"「{row.Description}」を完全に削除しますか？", "元に戻せなくなります。", 0, out _,
                "完全に削除"))
            _app.Store.Purge(row.Batch);
    }

    private void EmptyTrash_Click(object sender, RoutedEventArgs e)
    {
        var count = _app.Store.Trash.Sum(b => b.Entries.Count);
        if (ConfirmDialog.Ask(this, $"ごみ箱の {count} 件をすべて完全に削除しますか？", "元に戻せなくなります。", 0, out _,
                "完全に削除"))
            _app.Store.PurgeAll();
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => _app.OpenHistoryFolder();

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB",
    };
}

/// <summary>使用容量の1行。</summary>
public sealed class UsageRow
{
    private const long LargeBytes = 100L * 1024 * 1024; // 100 MB 以上は目立たせる

    public UsageRow(WeekUsage u, long maxBytes)
    {
        WeekKey = u.WeekKey;
        Title = HistoryStore.WeekTitle(u.WeekKey);
        CountText = u.ImageCount > 0 ? $"{u.ItemCount} 件（画像 {u.ImageCount}）" : $"{u.ItemCount} 件";
        SizeText = SettingsWindow.FormatSize(u.Bytes);
        Ratio = maxBytes > 0 ? (double)u.Bytes / maxBytes : 0;
        var large = u.Bytes >= LargeBytes;
        BarBrush = large ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)) : new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
        SizeWeight = large ? FontWeights.Bold : FontWeights.Normal;
    }

    public string WeekKey { get; }
    public string Title { get; }
    public string CountText { get; }
    public string SizeText { get; }
    public double Ratio { get; }
    public Brush BarBrush { get; }
    public FontWeight SizeWeight { get; }
}

/// <summary>ごみ箱の1行。</summary>
public sealed class TrashRow
{
    public TrashRow(TrashBatch batch, long bytes)
    {
        Batch = batch;
        DeletedAtText = batch.DeletedAt.ToString("yyyy'/'M'/'d HH:mm");
        Description = batch.Description;
        SizeText = SettingsWindow.FormatSize(bytes);
    }

    public TrashBatch Batch { get; }
    public string DeletedAtText { get; }
    public string Description { get; }
    public string SizeText { get; }
}
