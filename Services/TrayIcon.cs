using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Pulse.Services;

/// <summary>Notification-area icon that draws a live CPU mini-graph.</summary>
public sealed class TrayIcon : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly Queue<double> _history = new();
    IntPtr _hIcon;

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    public TrayIcon(Action open, Action exit)
    {
        var menu = new Forms.ContextMenuStrip { ShowImageMargin = false };
        menu.Items.Add("Open Pulse", null, (_, _) => open());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());
        _icon = new Forms.NotifyIcon { Text = "Pulse", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        Draw();
    }

    public void Update(Snapshot s)
    {
        _history.Enqueue(s.Cpu.Total);
        while (_history.Count > 8) _history.Dequeue();
        var gpu = s.Gpus.Count == 0 ? "" : $" · GPU {s.Gpus.Max(g => g.Util):0}%";
        var text = $"Pulse\nCPU {s.Cpu.Total:0}% · Mem {s.Mem.Percent:0}%{gpu}";
        _icon.Text = text.Length > 127 ? text[..127] : text;
        Draw();
    }

    void Draw()
    {
        const int size = 32;
        using var bmp = new Drawing.Bitmap(size, size);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Drawing.Color.Transparent);
            using var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 35, 35, 37));
            using var path = RoundRect(new Drawing.RectangleF(0, 0, size - 1, size - 1), 7);
            g.FillPath(bg, path);
            using var bar = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 90, 169, 248));
            var values = _history.ToArray();
            const float pad = 4, bw = 3;
            for (var i = 0; i < values.Length; i++)
            {
                var h = Math.Max(2f, (float)(values[i] / 100 * (size - pad * 2)));
                var x = size - pad - (values.Length - i) * bw;
                g.FillRectangle(bar, x, size - pad - h, bw - 0.6f, h);
            }
            if (values.Length == 0)
            {
                using var pen = new Drawing.Pen(Drawing.Color.FromArgb(255, 90, 169, 248), 2.5f);
                g.DrawLines(pen, new Drawing.PointF[] { new(5, 17), new(11, 17), new(14, 9), new(18, 24), new(21, 15), new(27, 15) });
            }
        }
        var handle = bmp.GetHicon();
        var old = _hIcon;
        _icon.Icon = Drawing.Icon.FromHandle(handle);
        _hIcon = handle;
        if (old != IntPtr.Zero) DestroyIcon(old);
    }

    static Drawing.Drawing2D.GraphicsPath RoundRect(Drawing.RectangleF r, float radius)
    {
        var p = new Drawing.Drawing2D.GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
    }
}
