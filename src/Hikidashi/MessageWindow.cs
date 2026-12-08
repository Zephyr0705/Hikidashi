using System.Windows.Interop;

namespace Hikidashi;

/// <summary>
/// 画面に出ない「メッセージ専用ウィンドウ」。
/// クリップボードの変化とショートカットキーの通知を受け取る。
/// </summary>
internal sealed class MessageWindow : IDisposable
{
    private readonly HwndSource _source;
    private readonly HashSet<int> _hotkeyIds = new();
    private bool _listening;

    public event Action? ClipboardUpdated;
    public event Action<int>? HotkeyPressed;

    public MessageWindow()
    {
        var p = new HwndSourceParameters("HikidashiMessageWindow")
        {
            ParentWindow = Native.HWND_MESSAGE,
            WindowStyle = 0,
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    public IntPtr Handle => _source.Handle;

    public bool StartClipboardListener()
    {
        _listening = Native.AddClipboardFormatListener(Handle);
        return _listening;
    }

    /// <summary>"Ctrl+Alt+V" のような文字列でショートカットキーを登録する。</summary>
    public bool RegisterHotkey(int id, string text)
    {
        UnregisterHotkey(id);
        if (!HotkeyFormat.TryParse(text, out var mods, out var vk)) return false;
        if (!Native.RegisterHotKey(Handle, id, mods | Native.MOD_NOREPEAT, vk)) return false;
        _hotkeyIds.Add(id);
        return true;
    }

    public void UnregisterHotkey(int id)
    {
        if (_hotkeyIds.Remove(id)) Native.UnregisterHotKey(Handle, id);
    }

    public void UnregisterAllHotkeys()
    {
        foreach (var id in _hotkeyIds) Native.UnregisterHotKey(Handle, id);
        _hotkeyIds.Clear();
    }

    /// <summary>ほかのアプリが使っていないか、いったん登録して確かめる。</summary>
    public bool IsHotkeyFree(string text)
    {
        const int testId = 0x7F00;
        if (!HotkeyFormat.TryParse(text, out var mods, out var vk)) return false;
        if (!Native.RegisterHotKey(Handle, testId, mods | Native.MOD_NOREPEAT, vk)) return false;
        Native.UnregisterHotKey(Handle, testId);
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_CLIPBOARDUPDATE:
                ClipboardUpdated?.Invoke();
                handled = true;
                break;
            case Native.WM_HOTKEY:
                HotkeyPressed?.Invoke(wParam.ToInt32());
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_listening) Native.RemoveClipboardFormatListener(Handle);
        UnregisterAllHotkeys();
        _source.RemoveHook(WndProc);
        _source.Dispose();
    }
}
