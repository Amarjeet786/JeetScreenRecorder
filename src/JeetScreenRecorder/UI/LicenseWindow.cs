using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JeetScreenRecorder.Licensing;

namespace JeetScreenRecorder.UI;

public sealed class LicenseWindow : Window
{
    private readonly LicenseService _lic;
    private readonly TextBlock _statusText;
    private readonly TextBox _keyBox;
    private readonly Button _actBtn;
    private readonly Button _deactBtn;

    public LicenseWindow(LicenseService lic)
    {
        _lic = lic;
        Title = "JS Recorder — License";
        Width = 440;
        Height = 290;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(10, 16, 32));
        Foreground = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(20) };

        root.Children.Add(new TextBlock
        {
            Text = "🔑 License & Trial Status",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8)
        });

        _statusText = new TextBlock
        {
            Text = _lic.Current.DetailText,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 14)
        };
        root.Children.Add(_statusText);

        root.Children.Add(new TextBlock
        {
            Text = "Enter License Key:",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            Margin = new Thickness(0, 0, 0, 4)
        });

        _keyBox = new TextBox
        {
            FontFamily = new FontFamily("Consolas"),
            FontSize = 14,
            Padding = new Thickness(8),
            Background = new SolidColorBrush(Color.FromRgb(17, 27, 51)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(37, 52, 92)),
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(_keyBox);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        _actBtn = new Button
        {
            Content = "Activate License",
            Padding = new Thickness(16, 8, 16, 8),
            Background = new SolidColorBrush(Color.FromRgb(37, 99, 235)),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _actBtn.Click += OnActivate;
        btnRow.Children.Add(_actBtn);

        _deactBtn = new Button
        {
            Content = "Deactivate PC",
            Padding = new Thickness(12, 8, 12, 8),
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Foreground = new SolidColorBrush(Color.FromRgb(252, 165, 165)),
            Visibility = _lic.Current.HasActivationToken ? Visibility.Visible : Visibility.Collapsed
        };
        _deactBtn.Click += OnDeactivate;
        btnRow.Children.Add(_deactBtn);
        root.Children.Add(btnRow);

        var buyBtn = new Button
        {
            Content = "🛒 Buy / Renew License at jsrecorder.com",
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        buyBtn.Click += (_, _) => Process.Start(new ProcessStartInfo(LicenseService.BuyUrl) { UseShellExecute = true });
        root.Children.Add(buyBtn);

        Content = root;
    }

    private async void OnActivate(object sender, RoutedEventArgs e)
    {
        var key = _keyBox.Text.Trim();
        if (string.IsNullOrEmpty(key)) { MessageBox.Show("Please enter a license key."); return; }
        _actBtn.IsEnabled = false;
        _actBtn.Content = "Activating...";
        try
        {
            var st = await _lic.ActivateAsync(key);
            _statusText.Text = st.DetailText;
            _deactBtn.Visibility = st.HasActivationToken ? Visibility.Visible : Visibility.Collapsed;
            MessageBox.Show("License activated successfully!", "JS Recorder", MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Activation Failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _actBtn.IsEnabled = true;
            _actBtn.Content = "Activate License";
        }
    }

    private async void OnDeactivate(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("Deactivate this PC so you can use the license on another PC?", "Confirm", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        var st = await _lic.DeactivateAsync();
        _statusText.Text = st.DetailText;
        _deactBtn.Visibility = Visibility.Collapsed;
    }
}
