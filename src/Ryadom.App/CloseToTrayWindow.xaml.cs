using System.Windows;
using System.Windows.Input;

namespace Ryadom.App;

public partial class CloseToTrayWindow : Window
{
    public CloseToTrayWindow(bool alwaysMinimizeToTray)
    {
        InitializeComponent();
        RememberCheck.IsChecked = alwaysMinimizeToTray;
        Loaded += (_, _) => RememberCheck.Focus();
    }

    public bool KeepInTray { get; private set; }
    public bool ExitApplication { get; private set; }
    public bool Cancelled { get; private set; } = true;
    public bool AlwaysMinimizeToTray => RememberCheck.IsChecked == true;

    private void KeepButton_Click(object sender, RoutedEventArgs e)
    {
        Cancelled = false;
        KeepInTray = true;
        ExitApplication = false;
        DialogResult = true;
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        Cancelled = false;
        KeepInTray = false;
        ExitApplication = true;
        DialogResult = false;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
