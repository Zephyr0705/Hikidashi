using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Hikidashi;

/// <summary>
/// デスクトップとスタートアップ（Windows の起動時に自動で起動）のショートカットを作る・消す。
/// オンかどうかは、ショートカットのファイルがあるかどうかで決まる。
/// </summary>
internal static class Shortcuts
{
    private const string FileName = "Hikidashi.lnk";

    public static string DesktopPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), FileName);

    public static string StartupPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), FileName);

    /// <summary>
    /// zip を展開せずに中の exe を開くと、一時フォルダから起動される。
    /// その場所はあとで消えるので、ショートカットを作ってはいけない。
    /// </summary>
    public static bool IsRunningFromTemp =>
        (Environment.ProcessPath ?? "").StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);

    public static bool Exists(string path) => File.Exists(path);

    /// <summary>ショートカットを作る（on）・消す（off）。できたら true。</summary>
    public static bool Set(string path, bool on)
    {
        try
        {
            if (on) Create(path, Environment.ProcessPath ?? throw new InvalidOperationException("exe の場所が分かりません"));
            else File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"ショートカットを変更できませんでした：{path}", ex);
            return false;
        }
    }

    /// <summary>exe のフォルダを移動・更新してショートカットの先がなくなっていたら、今の exe に直す。</summary>
    public static void RepairBroken()
    {
        if (IsRunningFromTemp) return;
        foreach (var path in new[] { DesktopPath, StartupPath })
        {
            try
            {
                if (File.Exists(path) && !File.Exists(ReadTarget(path))) Set(path, true);
            }
            catch (Exception ex)
            {
                Log.Error($"ショートカットを確認できませんでした：{path}", ex);
            }
        }
    }

    internal static void Create(string path, string target)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetWorkingDirectory(Path.GetDirectoryName(target) ?? "");
            link.SetDescription("クリップボードの履歴と撮影");
            link.SetIconLocation(target, 0);
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    internal static string ReadTarget(string path)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(1024);
            link.GetPath(target, target.Capacity, IntPtr.Zero, 0);
            return target.ToString();
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    // ───── Windows のショートカット（.lnk）を扱う COM ─────

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink
    {
    }

    // メソッドの順番は Windows の定義どおり（使わないものも省けない）
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idList);
        void SetIDList(IntPtr idList);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("0000010b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
