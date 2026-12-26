using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using QRCoder;

namespace Ryadom.App;

public partial class PhoneQrWindow : Window
{
    private readonly string _url;

    public PhoneQrWindow(string url)
    {
        InitializeComponent();
        _url = url;
        UrlText.Text = url;
        QrImage.Source = BuildQr(url);
    }

    private static BitmapImage BuildQr(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(12);
        using var stream = new MemoryStream(png);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private void UrlButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_url);
            CopyStatusText.Text = Loc.T("Ссылка скопирована.");
            CopyStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
        }
        catch (Exception ex)
        {
            CopyStatusText.Text = Loc.T("Не удалось скопировать ссылку: ") + Loc.T(ex.Message);
            CopyStatusText.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }

        CopyStatusText.Visibility = Visibility.Visible;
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
