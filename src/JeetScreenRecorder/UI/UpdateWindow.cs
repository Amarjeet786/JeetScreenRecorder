using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using JeetScreenRecorder.Updating;

namespace JeetScreenRecorder.UI;

public sealed class UpdateWindow : Window
{
    private readonly UpdateService _updater;
    private UpdateInfo? _info;
    private readonly TextBlock _headerText;
    private readonly TextBox _notesBox;
    private readonly ProgressBar _bar;
    private readonly TextBlock _statusText;
    private readonly Button _upgradeBtn;
    private readonly Button _closeBtn;

    public UpdateWindow(UpdateService updater, UpdateInfo? info = null)
    {
        _updater = updater;
        _info = info ?? updater.Latest;

        Title = "JS Recorder — Software Update";
        Width = 480;
        Height = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(10, 16, 32));
        Foreground = Brushes.White;

        var root = new StackPanel { Margin = new Thickness(20) };

        _headerText = new TextBlock
        {
            Text = "🔄 Checking for updates...",
            FontSize = 17,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(_headerText);

        root.Children.Add(new TextBlock
        {
            Text = "What's New / Added Features:",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
            Margin = new Thickness(0, 0, 0, 4)
        });

        _notesBox = new TextBox
        {
            Height = 165,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = new SolidColorBrush(Color.FromRgb(17, 27, 51)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(37, 52, 92)),
            Padding = new Thickness(10),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 12)
        };
        root.Children.Add(_notesBox);

        _bar = new ProgressBar
        {
            Height = 10,
            Minimum = 0,
            Maximum = 100,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 6)
        };
        root.Children.Add(_bar);

        _statusText = new TextBlock
        {
            Text = "",
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(56, 189, 248)),
            Margin = new Thickness(0, 0, 0, 10)
        };
        root.Children.Add(_statusText);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
        _upgradeBtn = new Button
        {
            Content = "⬆ Upgrade Now",
            Padding = new Thickness(16, 8, 16, 8),
            Background = new SolidColorBrush(Color.FromRgb(34, 197, 94)),
            Foreground = Brushes.Black,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 10, 0),
            IsEnabled = false
        };
        _upgradeBtn.Click += OnUpgradeClick;
        btnRow.Children.Add(_upgradeBtn);

        _closeBtn = new Button
        {
            Content = "Later",
            Padding = new Thickness(14, 8, 14, 8),
            Background = new SolidColorBrush(Color.FromRgb(30, 41, 59)),
            Foreground = Brushes.White
        };
        _closeBtn.Click += (_, _) => Close();
        btnRow.Children.Add(_closeBtn);
        root.Children.Add(btnRow);

        Content = root;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_info == null)
        {
            _info = await _updater.CheckForUpdatesAsync();
        }
        if (_info == null)
        {
            _headerText.Text = "Could not check for updates";
            _notesBox.Text = "Please check your internet connection and try again.";
            return;
        }
        if (_info.IsUpdateAvailable)
        {
            _headerText.Text = $"✨ New Update Available: v{_info.LatestVersion} (Current: v{_info.CurrentVersion})";
            _notesBox.Text = _info.ReleaseNotes;
            _upgradeBtn.IsEnabled = true;
            _statusText.Text = _info.SizeBytes > 0
                ? $"Package size: {_info.SizeBytes / 1048576.0:0.1} MB — ready to upgrade."
                : "Ready to upgrade.";
        }
        else
        {
            _headerText.Text = $"✅ You are on the latest version (v{_info.CurrentVersion})";
            _notesBox.Text = _info.ReleaseNotes;
            _upgradeBtn.Visibility = Visibility.Collapsed;
            _closeBtn.Content = "Close";
        }
    }

    private async void OnUpgradeClick(object sender, RoutedEventArgs e)
    {
        if (_info == null) return;
        _upgradeBtn.IsEnabled = false;
        _closeBtn.IsEnabled = false;
        _bar.Visibility = Visibility.Visible;

        var prog = new Progress<(double Percent, string Status)>(p =>
        {
            _bar.Value = p.Percent;
            _statusText.Text = p.Status;
        });

        try
        {
            await UpdateService.DownloadAndApplyUpdateAsync(_info, prog);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Update failed: {ex.Message}", "JS Recorder Update", MessageBoxButton.OK, MessageBoxImage.Error);
            _upgradeBtn.IsEnabled = true;
            _closeBtn.IsEnabled = true;
        }
    }
}
