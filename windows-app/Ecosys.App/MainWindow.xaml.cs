using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Windows.Graphics;

using Ecosys.App.Views;

namespace Ecosys.App;

/// <summary>
/// MainWindow — shell with Mica backdrop, custom title bar, NavigationView sidebar.
/// </summary>
public sealed partial class MainWindow : Window
{
    // Maps tag strings → page types
    private static readonly Dictionary<string, Type> _pageMap = new()
    {
        { "Home",          typeof(HomePage) },
        { "Mirror",        typeof(MirrorPage) },
        { "Notifications", typeof(NotificationsPage) },
        { "AirDrop",       typeof(AirDropPage) },
        { "Clipboard",     typeof(ClipboardPage) },
        { "Settings",      typeof(SettingsPage) },
    };

    // Maps tag strings → human-readable titles
    private static readonly Dictionary<string, string> _titleMap = new()
    {
        { "Home",          "" },          // no subtitle on home
        { "Mirror",        "Mirror iPhone" },
        { "Notifications", "Notifications" },
        { "AirDrop",       "AirDrop" },
        { "Clipboard",     "Clipboard" },
        { "Settings",      "Settings" },
    };

    public MainWindow()
    {
        InitializeComponent();

        // ── Mica backdrop ─────────────────────────────────────────────────────
        SystemBackdrop = new MicaBackdrop
        {
            Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.BaseAlt
        };

        // ── Custom title bar / extend content ─────────────────────────────────
        ConfigureTitleBar();

        // ── Minimum window size ───────────────────────────────────────────────
        SetMinimumWindowSize(900, 640);

        // ── Activation changed: update tray ───────────────────────────────────
        this.Activated += MainWindow_Activated;
        this.Closed    += MainWindow_Closed;
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Title bar
    // ─────────────────────────────────────────────────────────────────────────
    private void ConfigureTitleBar()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var appWindow = GetAppWindow();
        if (appWindow is null) return;

        appWindow.Title = "Ecosys";

        // TitleBar colours to match Mica
        var titleBar = appWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.ButtonBackgroundColor         = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor         = Colors.Gray;

        // Set interactive drag region to cover the whole AppTitleBar row
        appWindow.Changed += AppWindow_Changed;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidSizeChange) return;
        UpdateDragRegion();
    }

    private void UpdateDragRegion()
    {
        var appWindow = GetAppWindow();
        if (appWindow is null) return;

        var scale = GetScaleAdjustment();
        int height = (int)(40 * scale);
        int width  = (int)(appWindow.ClientSize.Width * scale);

        // Full title bar is draggable, but caption buttons are excluded automatically.
        appWindow.TitleBar.SetDragRectangles(
        [
            new RectInt32(0, 0, (int)(220 * scale), height),  // sidebar area
            new RectInt32((int)(220 * scale), 0, width - (int)(220 * scale), height)
        ]);
    }

    private double GetScaleAdjustment()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        var displayArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary);
        var hmonitor = Win32Interop.GetMonitorFromDisplayId(displayArea.DisplayId);

        int result = PInvoke.GetDpiForMonitor(hmonitor, PInvoke.Monitor_DPI_Type.MDT_Default, out uint dpiX, out uint _);
        return result != 0 ? 1.0 : (dpiX / 96.0);
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Navigation
    // ─────────────────────────────────────────────────────────────────────────
    private void NavView_Loaded(object sender, RoutedEventArgs e)
    {
        // Select Home by default
        NavView.SelectedItem = NavHome;
        NavView_Navigate("Home");
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItemContainer is NavigationViewItem item && item.Tag is string tag)
        {
            NavView_Navigate(tag);
        }
    }

    private void NavView_Navigate(string tag)
    {
        if (!_pageMap.TryGetValue(tag, out var pageType)) return;

        // Update subtitle in title bar
        PageTitleText.Text = _titleMap.TryGetValue(tag, out var title) ? title : tag;

        ContentFrame.Navigate(pageType, null, new Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionInfo
        {
            Effect = Microsoft.UI.Xaml.Media.Animation.SlideNavigationTransitionEffect.FromRight
        });
    }

    /// <summary>Programmatic navigation called from tray/other places.</summary>
    public void NavigateTo(string tag)
    {
        // Select the matching item
        foreach (var obj in NavView.MenuItems)
        {
            if (obj is NavigationViewItem nvi && nvi.Tag as string == tag)
            {
                NavView.SelectedItem = nvi;
                return;
            }
        }
        foreach (var obj in NavView.FooterMenuItems)
        {
            if (obj is NavigationViewItem nvi && nvi.Tag as string == tag)
            {
                NavView.SelectedItem = nvi;
                return;
            }
        }
    }

    private void ContentFrame_NavigationFailed(object sender, NavigationFailedEventArgs e)
    {
        System.Diagnostics.Debug.WriteLine($"[Ecosys] Navigation failed: {e.SourcePageType.FullName} — {e.Exception}");
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  Window helpers
    // ─────────────────────────────────────────────────────────────────────────
    private AppWindow? GetAppWindow()
    {
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        return AppWindow.GetFromWindowId(windowId);
    }

    private void SetMinimumWindowSize(int minWidth, int minHeight)
    {
        var appWindow = GetAppWindow();
        if (appWindow?.Presenter is OverlappedPresenter presenter)
        {
            // AppWindow doesn't expose SetMinimumSize directly; we use the
            // SizeChanged event to enforce it.
            this.SizeChanged += (_, args) =>
            {
                if (appWindow.Size.Width < minWidth || appWindow.Size.Height < minHeight)
                {
                    appWindow.Resize(new SizeInt32(
                        Math.Max(appWindow.Size.Width, minWidth),
                        Math.Max(appWindow.Size.Height, minHeight)));
                }
            };
        }
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args) { }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        // Only hide to tray if a tray icon actually exists; otherwise quit cleanly so the app doesn't stay invisible.
        if (App.IsTrayIconActive)
        {
            args.Handled = true;
            GetAppWindow()?.Hide();
            return;
        }

        App.ShutdownFromWindowClose();
    }

    // ─────────────────────────────────────────────────────────────────────────
    //  P/Invoke shim for DPI
    // ─────────────────────────────────────────────────────────────────────────
    private static class PInvoke
    {
        public enum Monitor_DPI_Type { MDT_Default = 0 }

        [System.Runtime.InteropServices.DllImport("Shcore.dll", SetLastError = true)]
        public static extern int GetDpiForMonitor(
            IntPtr hmonitor,
            Monitor_DPI_Type dpiType,
            out uint dpiX,
            out uint dpiY);
    }
}
