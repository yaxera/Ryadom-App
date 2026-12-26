using System.Windows;
using System.Windows.Input;
using Ryadom.Core;

namespace Ryadom.App;

public partial class UpdateChoiceWindow : Window
{
    private bool _initializing = true;

    public UpdateChoiceWindow(UpdateInstallMode currentMode, UpdateRelease release)
    {
        InitializeComponent();
        VersionTitleText.Text = $"Рядом {release.DisplayVersion}";
        if (currentMode == UpdateInstallMode.Automatic)
        {
            AutomaticRadio.IsChecked = true;
        }
        else if (currentMode == UpdateInstallMode.PromptToInstall)
        {
            PromptUpdateRadio.IsChecked = true;
        }
        else
        {
            ManualRadio.IsChecked = true;
        }

        _initializing = false;
    }

    public UpdateInstallMode? SelectedMode { get; private set; }
    public bool Cancelled { get; private set; } = true;

    private void Choice_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing)
        {
            return;
        }

        // The radio buttons themselves show the selection; nothing else to update.
    }

    private void ContinueButton_Click(object sender, RoutedEventArgs e)
    {
        if (AutomaticRadio.IsChecked != true && PromptUpdateRadio.IsChecked != true && ManualRadio.IsChecked != true)
        {
            return;
        }

        SelectedMode = AutomaticRadio.IsChecked == true
            ? UpdateInstallMode.Automatic
            : PromptUpdateRadio.IsChecked == true
                ? UpdateInstallMode.PromptToInstall
                : UpdateInstallMode.Manual;
        Cancelled = false;
        DialogResult = true;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) => Close();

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
