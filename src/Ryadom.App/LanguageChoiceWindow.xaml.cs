using System.Windows;
using System.Windows.Input;
using Ryadom.Core;

namespace Ryadom.App;

public partial class LanguageChoiceWindow : Window
{
    public LanguageChoiceWindow(AppLanguage currentLanguage)
    {
        InitializeComponent();
        CurrentLanguage = currentLanguage;
    }

    public AppLanguage CurrentLanguage { get; }
    public AppLanguage? SelectedLanguage { get; private set; }

    private void EnglishButton_Click(object sender, RoutedEventArgs e) => Choose(AppLanguage.English);

    private void RussianButton_Click(object sender, RoutedEventArgs e) => Choose(AppLanguage.Russian);

    private void Choose(AppLanguage language)
    {
        SelectedLanguage = language;
        Close();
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
