using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Ryadom.Core;

namespace Ryadom.App;

public partial class DeviceDetailsWindow : Window
{
    public DeviceDetailsWindow(DeviceRowVm device)
    {
        InitializeComponent();
        DeviceName.Text = device.Name;
        DeviceIcon.Text = device.IconGlyph;
        DeviceIcon.Foreground = device.IconForeground;
        DeviceIconBack.Background = device.IconBackground;
        TypeText.Text = $"{device.DeviceTypeLabel} · {(device.IsPhone ? "Android" : "Windows")}";
        IpText.Text = string.IsNullOrWhiteSpace(device.IpAddress) ? Loc.T("неизвестно") : device.IpAddress;
        VersionText.Text = string.IsNullOrWhiteSpace(device.AppVersion)
            ? Loc.T("не сообщается")
            : device.AppVersion.StartsWith("Рядом", StringComparison.OrdinalIgnoreCase)
                ? device.AppVersion
                : $"Рядом {device.AppVersion}";
        LastContactText.Text = device.LastSeenUtc == default
            ? Loc.T("неизвестно")
            : UiText.LastContact(device.LastSeenUtc);
        StatusText.Text =
            $"{Loc.T(device.IsOnline ? "В сети" : "Не в сети")} · " +
            Loc.T(device.IsTrusted ? "доверенное" : "не доверенное");
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
        }
    }
}
