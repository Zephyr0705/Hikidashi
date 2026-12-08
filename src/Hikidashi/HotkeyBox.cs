using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Hikidashi;

/// <summary>
/// クリックしてからキーを押すと、そのキーを記録する入力欄。
/// Backspace / Delete で解除、Esc でやめる。
/// </summary>
public sealed class HotkeyBox : TextBox
{
    private string _hotkey = "";
    private bool _recording;

    public HotkeyBox()
    {
        IsReadOnly = true;
        IsReadOnlyCaretVisible = false;
        IsUndoEnabled = false;
        Cursor = Cursors.Hand;
        ContextMenu = null;
        Padding = new System.Windows.Thickness(6, 4, 6, 4);
        UpdateText();
    }

    /// <summary>キーが決まったとき（空文字 = 解除）。</summary>
    public event Action<HotkeyBox, string>? HotkeyEntered;

    /// <summary>
    /// true のときは、修飾キーなしのキー1つを記録する（ポップアップの操作キー用）。
    /// Esc・Backspace・Delete もそのキーとして記録する。
    /// </summary>
    public bool PlainKey { get; set; }

    /// <summary>
    /// true のときは、修飾キーありでもなしでも記録する（貼り付けの一覧の操作キー用）。
    /// Esc・Backspace・Delete もそのキーとして記録する。
    /// </summary>
    public bool AnyKey { get; set; }

    /// <summary>表示用の文字に変える方法（null ならそのまま）。</summary>
    public Func<string, string>? Formatter { get; set; }

    public event Action? RecordingStarted;
    public event Action? RecordingEnded;

    public string Hotkey
    {
        get => _hotkey;
        set
        {
            _hotkey = value;
            if (!_recording) UpdateText();
        }
    }

    private void UpdateText()
    {
        Text = string.IsNullOrEmpty(_hotkey) ? "（なし）"
            : Formatter != null ? Formatter(_hotkey) : _hotkey.Replace("+", " + ");
        Foreground = string.IsNullOrEmpty(_hotkey) ? Brushes.Gray : Brushes.Black;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _recording = true;
        Text = "キーを押してください…";
        Foreground = Brushes.SteelBlue;
        RecordingStarted?.Invoke();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _recording = false;
        UpdateText();
        RecordingEnded?.Invoke();
    }

    private static Key RealKey(KeyEventArgs e) => e.Key switch
    {
        Key.System => e.SystemKey,
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.DeadCharProcessed => e.DeadCharProcessedKey,
        _ => e.Key,
    };

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        var key = RealKey(e);
        var mods = Keyboard.Modifiers;

        if (PlainKey)
        {
            if (HotkeyFormat.IsModifierKey(key)) return;
            if (mods != ModifierKeys.None)
            {
                Text = "Ctrl などと組み合わせず、キーを1つだけ押してください";
                return;
            }
            Commit(HotkeyFormat.KeyName(key));
            return;
        }

        if (AnyKey && !HotkeyFormat.IsModifierKey(key))
        {
            if (key == Key.Snapshot) return; // KeyUp で扱う
            Commit(HotkeyFormat.Format(mods, key));
            return;
        }

        if (HotkeyFormat.IsModifierKey(key))
        {
            // 修飾キーだけ押している途中
            Text = HotkeyFormat.Format(mods, null).Replace("+", " + ") + " + …";
            return;
        }

        if (mods == ModifierKeys.None)
        {
            switch (key)
            {
                case Key.Escape:
                    EndRecording();
                    return;
                case Key.Back:
                case Key.Delete:
                    Commit("");
                    return;
            }
        }

        if (key == Key.Snapshot) return; // PrintScreen は KeyUp でしか届かないことがあるので、そちらで扱う

        if (mods == ModifierKeys.None && !HotkeyFormat.CanBeStandalone(key))
        {
            Text = "Ctrl / Alt / Shift / Win と組み合わせてください";
            return;
        }

        Commit(HotkeyFormat.Format(mods, key));
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        e.Handled = true;
        if (RealKey(e) == Key.Snapshot) Commit(HotkeyFormat.Format(Keyboard.Modifiers, Key.Snapshot));
    }

    private void Commit(string hotkey)
    {
        EndRecording();
        HotkeyEntered?.Invoke(this, hotkey);
    }

    private void EndRecording()
    {
        // フォーカスを外す（OnLostKeyboardFocus で表示を戻す）
        Keyboard.ClearFocus();
    }
}
