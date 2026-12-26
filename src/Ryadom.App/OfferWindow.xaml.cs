using System.Windows;
using System.Windows.Input;
using Ryadom.Core;

namespace Ryadom.App;

public partial class OfferWindow : Window
{
    private sealed class OfferFileRow
    {
        public string Name { get; init; } = "";
        public string SizeText { get; init; } = "";
    }

    public OfferWindow(OfferRequest offer, string receiveFolder)
    {
        InitializeComponent();

        SenderNameText.Text = offer.SenderName;
        SenderEyebrowText.Text = string.IsNullOrWhiteSpace(offer.SenderIpAddress)
            ? "ВХОДЯЩАЯ ПЕРЕДАЧА"
            : $"ВХОДЯЩАЯ ПЕРЕДАЧА · {offer.SenderIpAddress}";
        FilesSummaryText.Text = $"{offer.Files.Count} {UiText.Files(offer.Files.Count)} · {UiText.FormatSize(offer.TotalBytes)}";
        FilesList.ItemsSource = offer.Files
            .Take(6)
            .Select(file => new OfferFileRow
            {
                Name = file.RelativePath.Replace("/", "  ›  "),
                SizeText = UiText.FormatSize(file.Size)
            })
            .ToList();

        if (offer.Files.Count > 6)
        {
            var remaining = offer.Files.Count - 6;
            MoreText.Text = $"и ещё {remaining} {UiText.Files(remaining)}";
            MoreText.Visibility = Visibility.Visible;
        }

        FolderHintText.Text = $"Сохраним в «{UiText.FolderName(receiveFolder)}»";
        FolderHintText.ToolTip = receiveFolder;
    }

    public bool Accepted { get; private set; }
    public bool Remember => RememberCheck.IsChecked == true;

    private void AcceptButton_Click(object sender, RoutedEventArgs e)
    {
        Accepted = true;
        DialogResult = true;
    }

    private void DeclineButton_Click(object sender, RoutedEventArgs e) => DeclineAndClose();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => DeclineAndClose();

    private void DeclineAndClose()
    {
        Accepted = false;
        if (IsVisible)
        {
            DialogResult = false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DeclineAndClose();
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
