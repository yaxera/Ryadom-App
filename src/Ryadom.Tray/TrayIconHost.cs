using System;
using System.Drawing;
using System.Windows.Forms;

namespace Ryadom.Tray;

/// <summary>
/// Owns the Windows notification-area icon and its context menu.
/// Kept in a separate project so WinForms and WPF implicit usings do not clash.
/// </summary>
public sealed class TrayIconHost : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? ExitRequested;

    public TrayIconHost(string toolTip, string openText = "Открыть Рядом", string exitText = "Выход")
    {
        Icon? icon = null;
        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath))
            {
                icon = Icon.ExtractAssociatedIcon(processPath);
            }
        }
        catch
        {
        }

        _menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem(openText);
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenRequested?.Invoke();
        var exitItem = new ToolStripMenuItem(exitText);
        exitItem.Click += (_, _) => ExitRequested?.Invoke();
        _menu.Items.Add(openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = icon ?? SystemIcons.Application,
            Text = toolTip,
            Visible = true,
            ContextMenuStrip = _menu
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                OpenRequested?.Invoke();
            }
        };
    }

    public void ShowBalloon(string title, string text, int timeoutMilliseconds = 3500)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _notifyIcon.ShowBalloonTip(timeoutMilliseconds, title, text, ToolTipIcon.Info);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
    }
}
