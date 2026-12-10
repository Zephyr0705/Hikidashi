using System.Windows;

namespace Hikidashi;

/// <summary>初めて起動したときに、ショートカットと自動起動のオン・オフを聞く画面。</summary>
public partial class WelcomeWindow : Window
{
    private readonly App _app;
    private readonly bool _fromTemp = Shortcuts.IsRunningFromTemp;

    public WelcomeWindow(App app)
    {
        InitializeComponent();
        _app = app;

        if (_fromTemp)
        {
            NoteText.Text = "zip を展開せずに開いているようです。このままではショートカットを作れません。" +
                            "いったん終了し、zip を「すべて展開」してから、展開したフォルダの Hikidashi.exe を開いてください。";
            DesktopCheck.IsEnabled = false;
            StartupCheck.IsEnabled = false;
            OkButton.Content = "終了する";
            return;
        }

        NoteText.Text = "使い始める前に、2 つだけ選んでください。あとから 設定 →「全般」で変えられます。";
        DesktopCheck.IsChecked = true;
        StartupCheck.IsChecked = Shortcuts.Exists(Shortcuts.StartupPath);
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_fromTemp)
        {
            _app.Shutdown();
            return;
        }
        var ok = Shortcuts.Set(Shortcuts.DesktopPath, DesktopCheck.IsChecked == true);
        ok &= Shortcuts.Set(Shortcuts.StartupPath, StartupCheck.IsChecked == true);
        if (!ok)
            MessageBox.Show(this, "ショートカットを変更できませんでした。設定 →「全般」からもう一度試せます。",
                "Hikidashi", MessageBoxButton.OK, MessageBoxImage.Warning);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        if (_fromTemp) return; // 展開してから開いたときに、あらためて聞く
        // ✕ で閉じたときは何も作らない。次からは聞かない
        _app.Settings.WelcomeDone = true;
        _app.Settings.Save();
    }
}
