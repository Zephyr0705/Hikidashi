using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Hikidashi;

/// <summary>タスクトレイのアイコンとメニュー。</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _iconImage;
    private readonly IntPtr _hIcon;

    public TrayIcon(App app)
    {
        (_iconImage, _hIcon) = CreateIcon();

        var menu = new ContextMenuStrip();
        menu.Items.Add("クリップボード画面を開く", null, (_, _) => app.ShowPanel());
        // メニューが閉じて画面から消えてから撮る
        menu.Items.Add("撮影する", null, (_, _) => DelayThen(250, app.StartCapture));
        menu.Items.Add("全画面を撮る", null, (_, _) => DelayThen(250, app.CaptureFullScreen));
        menu.Items.Add("テキスト読み取り", null, (_, _) => DelayThen(250, () => app.StartCapture(CaptureMode.Text)));

        var pause = new ToolStripMenuItem("履歴を一時停止") { CheckOnClick = true };
        pause.CheckedChanged += (_, _) =>
        {
            app.Paused = pause.Checked;
            _icon!.Text = pause.Checked ? "Hikidashi（一時停止中）" : "Hikidashi";
        };
        menu.Items.Add(pause);

        menu.Items.Add("履歴フォルダを開く", null, (_, _) => app.OpenHistoryFolder());
        menu.Items.Add("設定・履歴の管理…", null, (_, _) => app.ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => app.Shutdown());

        _icon = new NotifyIcon
        {
            Icon = _iconImage,
            Text = "Hikidashi",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) app.ShowPanel();
        };
    }

    private static async void DelayThen(int ms, Action action)
    {
        await Task.Delay(ms);
        action();
    }

    public void ShowBalloon(string text, bool isWarning = false) =>
        _icon.ShowBalloonTip(4000, "Hikidashi", text, isWarning ? ToolTipIcon.Warning : ToolTipIcon.Info);

    /// <summary>引き出しの形のアイコンを描く。</summary>
    private static (Icon, IntPtr) CreateIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var body = new SolidBrush(Color.FromArgb(59, 130, 246));
            using var path = RoundedRect(new RectangleF(2, 4, 28, 25), 5);
            g.FillPath(body, path);

            using var line = new Pen(Color.FromArgb(200, 255, 255, 255), 1.6f);
            g.DrawLine(line, 2, 16.5f, 30, 16.5f);

            using var handle = new Pen(Color.White, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawLine(handle, 12, 10.5f, 20, 10.5f);
            g.DrawLine(handle, 12, 22.5f, 20, 22.5f);
        }
        var hIcon = bmp.GetHicon();
        return (Icon.FromHandle(hIcon), hIcon);
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _iconImage.Dispose();
        Native.DestroyIcon(_hIcon);
    }
}
