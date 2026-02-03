using System;
using System.Drawing;
using System.Windows.Forms;

namespace Lightility;

static class Program
{
    [STAThread]
    static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new TrayAppContext());
    }
}

internal sealed class TrayAppContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly MonitorManager _manager = new();
    private readonly Icon _trayIcon;
    private readonly Form _keepAlive;
    private bool _exiting;

    public TrayAppContext()
    {
        Application.ThreadException += (_, e) =>
        {
            Logger.Error("UI thread exception.", e.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            Logger.Error("Unhandled exception.", e.ExceptionObject as Exception);
        };

        _keepAlive = new Form
        {
            ShowInTaskbar = false,
            WindowState = FormWindowState.Minimized,
            FormBorderStyle = FormBorderStyle.FixedToolWindow,
            Opacity = 0,
        };
        _keepAlive.Load += (_, _) => _keepAlive.Hide();
        _keepAlive.FormClosing += (_, e) =>
        {
            if (!_exiting)
            {
                e.Cancel = true;
                _keepAlive.Hide();
            }
        };
        MainForm = _keepAlive;

        _menu = new ContextMenuStrip();
        _menu.Opening += (_, _) => BuildMenu();
        _menu.Renderer = new ToolStripProfessionalRenderer(new MenuColorTable());
        _menu.ShowImageMargin = false;
        _menu.BackColor = MenuColorTable.MenuBackground;
        _menu.Padding = new Padding(6, 4, 6, 4);

        _trayIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;

        _icon = new NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Lightility",
            Visible = true,
            ContextMenuStrip = _menu,
        };

        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowContextMenu();
            }
        };
        _icon.DoubleClick += (_, _) => ShowContextMenu();
        BuildMenu();
    }

    private void BuildMenu()
    {
        _menu.SuspendLayout();
        _menu.Items.Clear();

        try
        {
            var monitors = _manager.Refresh();
            if (monitors.Count == 0)
            {
                _menu.Items.Add(new ToolStripMenuItem(Strings.NoMonitors) { Enabled = false });
            }
            else if (monitors.Count == 1)
            {
                var monitor = monitors[0];
                var currentValue = ClampUtil.Clamp(monitor.GetBrightness(), monitor.Min, monitor.Max);
                var currentPercent = ToPercent(monitor, currentValue);
                var header = new ToolStripMenuItem($"{monitor.Name} ({currentPercent}%)") { Enabled = false };
                _menu.Items.Add(header);
                AddPercentItems(_menu.Items, monitor, percent =>
                {
                    header.Text = $"{monitor.Name} ({percent}%)";
                });
            }
            else
            {
                foreach (var monitor in monitors)
                {
                    _menu.Items.Add(CreateMonitorItem(monitor));
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to build menu.", ex);
            _menu.Items.Add(new ToolStripMenuItem(Strings.MenuError) { Enabled = false });
        }
        finally
        {
            var exitItem = new ToolStripMenuItem(Strings.Exit);
            exitItem.Click += (_, _) => ExitThread();
            _menu.Items.Add(exitItem);
            _menu.ResumeLayout();
        }
    }

    private ToolStripMenuItem CreateMonitorItem(IMonitorBrightness monitor)
    {
        var currentValue = ClampUtil.Clamp(monitor.GetBrightness(), monitor.Min, monitor.Max);
        var currentPercent = ToPercent(monitor, currentValue);
        var item = new ToolStripMenuItem($"{monitor.Name} ({currentPercent}%)");

        if (item.DropDown is ToolStripDropDownMenu dropDown)
        {
            dropDown.ShowImageMargin = false;
            dropDown.ShowCheckMargin = false;
        }

        AddPercentItems(item.DropDownItems, monitor, percent =>
        {
            item.Text = $"{monitor.Name} ({percent}%)";
        });

        return item;
    }

    private static int ToPercent(IMonitorBrightness monitor, int value)
    {
        if (monitor.Max <= monitor.Min)
        {
            return value;
        }

        var percent = (value - monitor.Min) * 100.0 / (monitor.Max - monitor.Min);
        return ClampUtil.Clamp((int)Math.Round(percent), 0, 100);
    }

    protected override void ExitThreadCore()
    {
        _exiting = true;
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _manager.Dispose();
        _trayIcon.Dispose();
        _keepAlive.Dispose();
        base.ExitThreadCore();
    }

    private void AddPercentItems(ToolStripItemCollection items, IMonitorBrightness monitor, Action<int>? onUpdated)
    {
        for (var percent = 100; percent >= 10; percent -= 10)
        {
            var value = FromPercent(monitor, percent);
            var subItem = new ToolStripMenuItem($"{percent}%");
            subItem.Click += (_, _) =>
            {
                var ok = monitor.SetBrightness(value);
                if (ok)
                {
                    onUpdated?.Invoke(percent);
                }
                else
                {
                    Logger.Error($"Failed to set brightness to {percent}% for '{monitor.Name}'.");
                }
            };
            items.Add(subItem);
        }
    }

    private static int FromPercent(IMonitorBrightness monitor, int percent)
    {
        var clamped = ClampUtil.Clamp(percent, 0, 100);
        if (monitor.Max <= monitor.Min)
        {
            return monitor.Min;
        }

        var value = monitor.Min + (monitor.Max - monitor.Min) * clamped / 100.0;
        return ClampUtil.Clamp((int)Math.Round(value), monitor.Min, monitor.Max);
    }

    private void ShowContextMenu()
    {
        try
        {
            var method = typeof(NotifyIcon).GetMethod("ShowContextMenu",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (method != null)
            {
                method.Invoke(_icon, null);
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to invoke NotifyIcon.ShowContextMenu.", ex);
        }

        _menu.Show(Cursor.Position);
    }

    private sealed class MenuColorTable : ProfessionalColorTable
    {
        public static readonly Color MenuBackground = Color.FromArgb(248, 248, 248);

        public override Color ToolStripDropDownBackground => MenuBackground;
        public override Color ImageMarginGradientBegin => MenuBackground;
        public override Color ImageMarginGradientMiddle => MenuBackground;
        public override Color ImageMarginGradientEnd => MenuBackground;
        public override Color MenuBorder => Color.FromArgb(200, 200, 200);
        public override Color MenuItemBorder => Color.FromArgb(150, 190, 240);
        public override Color MenuItemSelected => Color.FromArgb(225, 238, 255);
        public override Color SeparatorDark => Color.FromArgb(210, 210, 210);
        public override Color SeparatorLight => Color.FromArgb(250, 250, 250);
    }
}
