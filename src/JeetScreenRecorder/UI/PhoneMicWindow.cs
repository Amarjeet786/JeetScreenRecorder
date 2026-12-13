using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JeetScreenRecorder.Audio;

namespace JeetScreenRecorder.UI;

public sealed class PhoneMicWindow : Window
{
    private readonly PhoneMicServer _server;
    private readonly TextBlock _connText;

    public PhoneMicWindow(PhoneMicServer server)
    {
        _server = server;
        _server.Start();

        Title = "JS Recorder — Wi-Fi Phone Mic";
        Width = 460;
        Height = 260;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(10, 16, 32));
        Foreground = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock
        {
            Text = "📱 Connect Mobile Mic over Wi-Fi",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        root.Children.Add(new TextBlock
        {
            Text = "1. Connect your phone and PC to the same Wi-Fi.\n2. Open this URL in your phone browser (accept local SSL warning):",
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });

        var urlBox = new TextBox
        {
            Text = _server.MobileUrl,
            IsReadOnly = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 14,
            Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromRgb(17, 27, 51)),
            Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(37, 52, 92)),
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(urlBox);

        _connText = new TextBlock
        {
            Text = _server.PhoneConnected ? "● Phone Connected (Streaming 48 kHz)" : "○ Waiting for phone connection...",
            FontWeight = FontWeights.SemiBold,
            Foreground = _server.PhoneConnected ? Brushes.LightGreen : Brushes.Orange,
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(_connText);

        var copyBtn = new Button
        {
            Content = "Copy URL",
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(14, 7, 14, 7),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White
        };
        copyBtn.Click += (_, _) => { Clipboard.SetText(_server.MobileUrl); copyBtn.Content = "Copied!"; };
        root.Children.Add(copyBtn);

        _server.ConnectionChanged += OnConnChanged;
        Closed += (_, _) => _server.ConnectionChanged -= OnConnChanged;
        Content = root;
    }

    private void OnConnChanged(bool connected)
    {
        Dispatcher.Invoke(() =>
        {
            _connText.Text = connected ? "● Phone Connected (Streaming 48 kHz)" : "○ Waiting for phone connection...";
            _connText.Foreground = connected ? Brushes.LightGreen : Brushes.Orange;
        });
    }
}
