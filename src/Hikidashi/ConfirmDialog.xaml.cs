using System.Windows;

namespace Hikidashi;

/// <summary>削除などの確認画面。ピン留めした項目を一緒に消すかどうかも選べる。</summary>
public partial class ConfirmDialog : Window
{
    private ConfirmDialog()
    {
        InitializeComponent();
    }

    /// <param name="pinnedCount">0 より大きいとき「ピン留めも消す」を出す。</param>
    public static bool Ask(Window? owner, string message, string note, int pinnedCount, out bool includePinned,
        string okText = "削除する")
    {
        var dlg = new ConfirmDialog();
        dlg.MessageText.Text = message;
        dlg.NoteText.Text = note;
        dlg.NoteText.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
        dlg.OkButton.Content = okText;

        if (pinnedCount > 0)
        {
            dlg.PinnedCheck.Content = $"ピン留めした {pinnedCount} 件も消す（チェックしなければ残します）";
            dlg.PinnedCheck.Visibility = Visibility.Visible;
        }

        if (owner is { IsVisible: true })
        {
            dlg.Owner = owner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var ok = dlg.ShowDialog() == true;
        includePinned = dlg.PinnedCheck.IsChecked == true;
        return ok;
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
