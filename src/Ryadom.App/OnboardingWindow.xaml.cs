using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Ryadom.Core;

namespace Ryadom.App;

public partial class OnboardingWindow : Window
{
    private readonly TransferCoordinator _coordinator;
    private int _step;

    public OnboardingWindow(TransferCoordinator coordinator)
    {
        _coordinator = coordinator;
        InitializeComponent();
        NameBox.Text = coordinator.DisplayName;
        FolderPathText.Text = coordinator.ReceiveFolder;
        FolderPathText.ToolTip = coordinator.ReceiveFolder;
        AllowDiscoveryCheck.IsChecked = coordinator.AllowDiscovery;
        ClipboardOnboardingCheck.IsChecked = coordinator.ClipboardSyncEnabled;
        BroadcastOnboardingCheck.IsChecked = coordinator.BroadcastEnabled;
        ShowStep(0);
    }

    private void ShowStep(int step)
    {
        _step = Math.Clamp(step, 0, 3);
        OnboardingError.Visibility = Visibility.Collapsed;
        Step1Panel.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step4Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        StepText.Text = Loc.T($"Шаг {_step + 1} из 4");
        SkipButton.Visibility = _step == 0 ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = _step is 1 or 2 ? Visibility.Visible : Visibility.Collapsed;
        NextButton.Content = _step == 3 ? Loc.T("Открыть Рядом") : Loc.T("Далее");
        UpdateDot(StepDot1, 0);
        UpdateDot(StepDot2, 1);
        UpdateDot(StepDot3, 2);
        UpdateDot(StepDot4, 3);
    }

    private void UpdateDot(System.Windows.Controls.Border dot, int index)
    {
        var active = index == _step;
        dot.Width = active ? 23 : 7;
        dot.Background = (Brush)FindResource(active ? "AccentBrush" : "LineStrongBrush");
    }

    private void ShowError(string message)
    {
        OnboardingError.Text = Loc.T(message);
        OnboardingError.Visibility = Visibility.Visible;
    }

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_step == 1)
            {
                _coordinator.UpdateDisplayName(NameBox.Text);
                _coordinator.SetAllowDiscovery(AllowDiscoveryCheck.IsChecked == true);
            }
            else if (_step == 2)
            {
                _coordinator.SetClipboardSyncEnabled(ClipboardOnboardingCheck.IsChecked == true);
                _coordinator.SetBroadcastEnabled(BroadcastOnboardingCheck.IsChecked == true);
            }
            else if (_step == 3)
            {
                _coordinator.SetOnboardingCompleted(true);
                Close();
                return;
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            return;
        }

        ShowStep(_step + 1);
    }

    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 0)
        {
            ShowStep(_step - 1);
        }
    }

    private void SkipButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _coordinator.SetOnboardingCompleted(true);
            Close();
        }
        catch (Exception ex)
        {
            ShowError("Не удалось сохранить настройки мастера: " + ex.Message);
        }
    }

    private void ChooseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Куда сохранять входящие файлы",
            Multiselect = false,
            InitialDirectory = _coordinator.ReceiveFolder
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            _coordinator.SetReceiveFolder(dialog.FolderName);
            FolderPathText.Text = _coordinator.ReceiveFolder;
            FolderPathText.ToolTip = _coordinator.ReceiveFolder;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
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

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
