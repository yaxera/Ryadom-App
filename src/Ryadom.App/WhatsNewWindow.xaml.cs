using System.Windows;
using System.Windows.Input;

namespace Ryadom.App;

public partial class WhatsNewWindow : Window
{
    public WhatsNewWindow(string version)
    {
        InitializeComponent();
        VersionText.Text = Loc.T($"Версия {version}");
        ChangesText.Text = WhatsNewContent.Load(version, Loc.Current);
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
