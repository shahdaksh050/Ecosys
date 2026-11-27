using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;

namespace Ecosys.App.Views;

public sealed class NotificationItemModel
{
    public uint NotificationUid { get; init; }
    public string AppName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string TimeText { get; init; } = "Just now";
    public string? OtpCode { get; init; }
    public Visibility OtpVisibility => string.IsNullOrEmpty(OtpCode) ? Visibility.Collapsed : Visibility.Visible;
    public string OtpBadgeText => string.IsNullOrEmpty(OtpCode) ? string.Empty : $"{OtpCode} Copied";
}

public sealed partial class NotificationsPage : Page
{
    private readonly ObservableCollection<NotificationItemModel> _filtered = [];

    public NotificationsPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        NotificationsList.ItemsSource = _filtered;

        App.NotificationHistory.CollectionChanged += (_, _) =>
            DispatcherQueue.TryEnqueue(ApplyFilter);
        App.StateUpdated += (_, _) =>
            DispatcherQueue.TryEnqueue(() => AncsStatusBanner.Text = App.AncsStatusText);

        AncsStatusBanner.Text = App.AncsStatusText;
        ApplyFilter();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        AncsStatusBanner.Text = App.AncsStatusText;
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        _filtered.Clear();
        bool onlyMessages = FilterMessages.IsChecked == true;
        bool onlyOtp = FilterOtp.IsChecked == true;

        foreach (var item in App.NotificationHistory)
        {
            if (onlyOtp && string.IsNullOrEmpty(item.OtpCode)) continue;
            if (onlyMessages && !item.AppName.Contains("MobileSMS", StringComparison.OrdinalIgnoreCase)
                             && !item.AppName.Contains("Messages", StringComparison.OrdinalIgnoreCase)
                             && !item.AppName.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase))
                continue;

            _filtered.Add(item);
        }

        bool hasItems = _filtered.Count > 0;
        EmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        NotificationsList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Filter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton clicked) return;
        FilterAll.IsChecked = clicked == FilterAll;
        FilterMessages.IsChecked = clicked == FilterMessages;
        FilterOtp.IsChecked = clicked == FilterOtp;
        ApplyFilter();
    }

    private void ClearAll_Click(object sender, RoutedEventArgs e)
    {
        App.NotificationHistory.Clear();
        ApplyFilter();
    }
}
