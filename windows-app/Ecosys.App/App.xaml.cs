using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading;
using H.NotifyIcon;
using Microsoft.Toolkit.Uwp.Notifications;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

using Ecosys.AirDrop;
using Ecosys.AirDrop.Shell;
using Ecosys.App.ViewModels;
using Ecosys.App.Views;
using Ecosys.BleAncs;
using Ecosys.Core.Otp;
using Ecosys.Core.Protocol;
using Ecosys.Core.Services;
using Ecosys.Core.Transport;
using Ecosys.Transport;

namespace Ecosys.App;

/// <summary>
/// Ecosys WinUI 3 Application entry point — coordinates all Continuity services and shared UI state.
/// </summary>
public partial class App : Application
{
    public static PairingManager          PairingManager  { get; private set; } = null!;
    public static MdnsService             MdnsService     { get; private set; } = null!;
    public static EcosysWebSocketServer   WebSocketServer { get; private set; } = null!;
    public static AncsClient              AncsClient      { get; private set; } = null!;
    public static BleHidService           BleHid          { get; private set; } = null!;
    public static AirPlayMirrorService    AirPlayMirror   { get; private set; } = null!;
    public static AirDropServer           AirDropServer   { get; private set; } = null!;
    public static NamedPipeControlServer  NamedPipeServer { get; private set; } = null!;
    public static ClipboardSyncService    ClipboardSync   { get; private set; } = null!;
    public static FocusStateService       FocusState      { get; private set; } = null!;

    public static string? DiscoveredIPhoneHost { get; private set; }
    public static string  AncsStatusText       { get; private set; } = "BLE ANCS Standby";
    public static bool    IsAncsConnected      { get; private set; }

    public static ObservableCollection<NotificationItemModel> NotificationHistory { get; } = [];
    public static ObservableCollection<TransferItemModel>     TransferHistory     { get; } = [];
    public static ObservableCollection<RecentActivityItem>    ActivityLog         { get; } = [];

    public static event EventHandler? StateUpdated;

    private static Mutex? _singleInstanceMutex;
    private const string MutexName = "Ecosys_SingleInstance_{F3A7C4D1-9B2E-4A8F-B65C-123456789ABC}";
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const int AsfwAny = -1;
    private TaskbarIcon? _trayIcon;
    private string? _lastRemoteClipboardText;
    public static MainWindow? MainWindowInstance { get; private set; }
    public static bool IsTrayIconActive { get; private set; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ecosys_crash.txt"), e.ExceptionObject?.ToString() ?? "Unknown"); } catch { }
        };
        this.UnhandledException += (_, e) =>
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(), "ecosys_crash.txt"), $"{e.Message}\n{e.Exception}"); } catch { }
        };
        this.InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            var cmdArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
            string? initialAirDropFile = ParseAirDropArg(cmdArgs);
            string[] dispatchPayload = !string.IsNullOrEmpty(initialAirDropFile) && File.Exists(initialAirDropFile)
                ? [initialAirDropFile]
                : [NamedPipeControlServer.ShowCommand];

            _singleInstanceMutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                try { AllowSetForegroundWindow(AsfwAny); } catch { }

                bool dispatched = Task.Run(async () =>
                {
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        if (await EcosysContextMenu.DispatchToRunningDaemonAsync(dispatchPayload))
                            return true;
                        await Task.Delay(300);
                    }
                    return false;
                }).GetAwaiter().GetResult();

                if (dispatched)
                {
                    _singleInstanceMutex.Dispose();
                    Current.Exit();
                    return;
                }

                // Existing instance is frozen/unreachable; replace it so opening the app never silently fails
                _singleInstanceMutex.Dispose();
                int currentPid = Environment.ProcessId;
                foreach (var proc in Process.GetProcessesByName("Ecosys.App"))
                {
                    try
                    {
                        if (proc.Id != currentPid)
                            proc.Kill(entireProcessTree: true);
                    }
                    catch { }
                    finally { proc.Dispose(); }
                }
                Thread.Sleep(250);
                _singleInstanceMutex = new Mutex(true, MutexName, out _);
            }

            AirPlayMirrorService.CleanupOrphanedProcesses();
            InitialiseServices();
            WireServiceEvents();
            NamedPipeServer.Start();
            _ = StartServicesAsync();
            try { BuildTrayIcon(); } catch { IsTrayIconActive = false; }

            MainWindowInstance = new MainWindow();
            ShowMainWindow();

            if (!string.IsNullOrEmpty(initialAirDropFile) && File.Exists(initialAirDropFile))
            {
                AirDropServer.StageFileForPhone(initialAirDropFile);
                MainWindowInstance.NavigateTo("AirDrop");
            }
        }
        catch (Exception ex)
        {
            try
            {
                File.WriteAllText(
                    Path.Combine(Path.GetTempPath(), "ecosys_crash.txt"),
                    ex.ToString());
            }
            catch { }
            throw;
        }
    }

    private static string? ParseAirDropArg(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--airdrop", StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }

    private static void InitialiseServices()
    {
        PairingManager  = new PairingManager();
        MdnsService     = new MdnsService();
        WebSocketServer = new EcosysWebSocketServer(() => PairingManager.GetCurrentSharedKey());
        AncsClient      = new AncsClient();
        BleHid          = new BleHidService();
        AirPlayMirror   = new AirPlayMirrorService();
        AirDropServer   = new AirDropServer(sessionKeyProvider: () => PairingManager.GetCurrentSharedKey());
        NamedPipeServer = new NamedPipeControlServer();
        ClipboardSync   = new ClipboardSyncService();
        FocusState      = new FocusStateService();

        LogActivity("\uE8B7", "AirDrop & Safari Portal Ready", $"LAN port {AirDropServer.Port} active");
        LogActivity("\uE7E7", "BLE ANCS Listening", "Scanning paired Bluetooth LE iPhones");
    }

    private void WireServiceEvents()
    {
        AncsClient.OnStatusChanged += (_, status) =>
        {
            AncsStatusText = status;
            IsAncsConnected = status.Contains("Connected and subscribed", StringComparison.OrdinalIgnoreCase);
            MainWindowInstance?.DispatcherQueue.TryEnqueue(() => StateUpdated?.Invoke(null, EventArgs.Empty));
        };

        // 1. BLE ANCS Notifications + 2FA OTP Auto-Copier (Zero-App!)
        AncsClient.OnNotificationReceived += (_, notif) =>
        {
            if (notif.EventId == AncsEventId.NotificationRemoved) return;

            string? otp = OtpExtractor.ExtractCode($"{notif.Title} {notif.Message}");
            if (!string.IsNullOrEmpty(otp))
            {
                MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                {
                    var pkg = new DataPackage();
                    pkg.SetText(otp);
                    Clipboard.SetContent(pkg);
                });
                ShowToast($"2FA Code Copied: {otp}", $"From {notif.AppId}");
            }
            else if (!string.IsNullOrWhiteSpace(notif.Title) || !string.IsNullOrWhiteSpace(notif.Message))
            {
                ShowToast(notif.Title, notif.Message);
            }

            MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
            {
                NotificationHistory.Insert(0, new NotificationItemModel
                {
                    NotificationUid = notif.NotificationUid,
                    AppName = string.IsNullOrWhiteSpace(notif.AppId) ? "iPhone" : notif.AppId,
                    Title = string.IsNullOrWhiteSpace(notif.Title) ? "Notification" : notif.Title,
                    Message = notif.Message,
                    TimeText = DateTime.Now.ToString("HH:mm"),
                    OtpCode = otp
                });
                LogActivity("\uE7E7", string.IsNullOrEmpty(otp) ? notif.Title : $"2FA OTP {otp} copied", notif.AppId);
            });
        };

        // 2. AirDrop Incoming File
        AirDropServer.FileReceived += (_, e) =>
        {
            var subFolder = Path.GetFileName(Path.GetDirectoryName(e.FilePath));
            var folderLabel = string.IsNullOrWhiteSpace(subFolder)
                ? "Ecosys AirDrop"
                : $"Ecosys AirDrop\\{subFolder}";

            ShowToast("AirDrop Received", $"{e.FileName} saved to {folderLabel}");
            MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
            {
                TransferHistory.Insert(0, new TransferItemModel
                {
                    FileName = e.FileName,
                    StatusText = $"Received from iPhone · {Math.Max(1, e.SizeBytes / 1024)} KB",
                    Progress = 100
                });
                LogActivity("\uE8B7", $"Received {e.FileName}", $"Saved to {folderLabel}");
            });
        };

        // 3. Windows Explorer Shell Menu & Single-Instance Show IPC
        NamedPipeServer.ShowWindowRequested += (_, _) =>
            MainWindowInstance?.DispatcherQueue.TryEnqueue(ShowMainWindow);

        NamedPipeServer.AirDropFilesRequested += (_, paths) =>
        {
            foreach (var p in paths)
            {
                if (File.Exists(p))
                {
                    var staged = AirDropServer.StageFileForPhone(p);
                    MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                        TransferHistory.Insert(0, new TransferItemModel
                        {
                            FileName = staged.FileName,
                            StatusText = "Ready in Zero-App Safari Portal",
                            Progress = 100
                        }));
                }
            }
            MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
            {
                ShowMainWindow();
                MainWindowInstance?.NavigateTo("AirDrop");
            });
        };

        // 4. Encrypted WebSocket Control Plane
        WebSocketServer.ClientConnectionChanged += (_, _) =>
            MainWindowInstance?.DispatcherQueue.TryEnqueue(() => StateUpdated?.Invoke(null, EventArgs.Empty));

        WebSocketServer.MessageReceived += (_, env) =>
        {
            var key = PairingManager.GetCurrentSharedKey();
            if (key is null) return;

            try
            {
                switch (env.Type)
                {
                    case EcosysMessageTypes.ClipboardSync:
                        var clip = env.Open<ClipboardSyncPayload>(key);
                        if (!string.IsNullOrEmpty(clip.Text))
                        {
                            _lastRemoteClipboardText = clip.Text;
                            ClipboardSync.HandleIncoming(clip);
                            MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                            {
                                var pkg = new DataPackage();
                                pkg.SetText(clip.Text);
                                Clipboard.SetContent(pkg);
                                LogActivity("\uF0E3", "Clipboard Synced from iPhone", clip.Text.Length > 40 ? clip.Text[..40] + "…" : clip.Text);
                            });
                        }
                        break;

                    case EcosysMessageTypes.HandoffOpen:
                        var handoff = env.Open<HandoffOpenPayload>(key);
                        if (Uri.TryCreate(handoff.Value, UriKind.Absolute, out var uri) &&
                            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                        {
                            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
                            MainWindowInstance?.DispatcherQueue.TryEnqueue(() =>
                                LogActivity("\uE774", "Handoff Opened", uri.Host));
                        }
                        break;

                    case EcosysMessageTypes.FocusSync:
                        var focus = env.Open<FocusSyncPayload>(key);
                        FocusState.SetRemoteFocus(focus.Enabled, focus.ModeName);
                        ShowToast("Focus Mode Synced", $"{focus.ModeName}: {(focus.Enabled ? "ON" : "OFF")}");
                        break;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[EcosysWS] Decrypt/dispatch error: {ex.Message}");
            }
        };

        // 5. Auto-push Windows Clipboard changes to iPhone
        Clipboard.ContentChanged += async (_, _) =>
        {
            var key = PairingManager.GetCurrentSharedKey();
            if (key is null || WebSocketServer.ConnectedClientCount == 0) return;
            try
            {
                var view = Clipboard.GetContent();
                if (!view.Contains(StandardDataFormats.Text)) return;
                var text = await view.GetTextAsync();
                if (string.IsNullOrWhiteSpace(text) || text == _lastRemoteClipboardText) return;

                var payload = new ClipboardSyncPayload(
                    Guid.NewGuid().ToString("D"),
                    "text/plain",
                    text,
                    null,
                    Environment.MachineName,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                var env = EcosysEnvelope.Seal(
                    payload,
                    Guid.NewGuid().ToString("D"),
                    Environment.MachineName,
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    EcosysMessageTypes.ClipboardSync,
                    key);
                await WebSocketServer.BroadcastAsync(env);
            }
            catch { }
        };
    }

    public static void LogActivity(string glyph, string title, string subtitle)
    {
        ActivityLog.Insert(0, new RecentActivityItem(glyph, title, subtitle, DateTime.Now.ToString("HH:mm")));
        while (ActivityLog.Count > 10) ActivityLog.RemoveAt(ActivityLog.Count - 1);
    }

    private static void ShowToast(string title, string body)
    {
        try
        {
            new ToastContentBuilder()
                .AddText(title)
                .AddText(body)
                .Show();
        }
        catch { }
    }

    private static async Task StartServicesAsync()
    {
        TryRunSync(() => MdnsService.StartAdvertising(Environment.MachineName, WebSocketServer.Port));
        TryRunSync(() => MdnsService.StartDiscovery(peer => DiscoveredIPhoneHost = peer.IpAddress));
        await TryRunAsync(() => WebSocketServer.StartAsync());
        await TryRunAsync(() => AirDropServer.StartAsync());
        TryRunSync(() => ClipboardSync.Start());
        TryRunSync(() => FocusState.Start());

        var targetName = PairingManager.PairedDevice?.DeviceName ?? "iPhone";
        _ = AncsClient.StartAsync(targetName);
    }

    private static void TryRunSync(Action action)
    {
        try { action(); }
        catch (Exception ex) { Debug.WriteLine($"[Ecosys] Service start error: {ex}"); }
    }

    private static async Task TryRunAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Debug.WriteLine($"[Ecosys] Service start error: {ex}"); }
    }

    private void BuildTrayIcon()
    {
        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        _trayIcon = new TaskbarIcon
        {
            Icon          = File.Exists(icoPath) ? new System.Drawing.Icon(icoPath) : System.Drawing.SystemIcons.Application,
            ToolTipText   = "Ecosys — Windows & iPhone Continuity",
            ContextFlyout = BuildTrayContextMenu()
        };
        _trayIcon.ForceCreate();
        _trayIcon.LeftClickCommand = new RelayTrayCommand(ShowMainWindow);
        IsTrayIconActive = true;
    }

    private MenuFlyout BuildTrayContextMenu()
    {
        var flyout = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = "Open Ecosys", Icon = new FontIcon { Glyph = "\uE80F" } };
        openItem.Click += (_, _) => ShowMainWindow();

        var airDropItem = new MenuFlyoutItem { Text = "AirDrop Files…", Icon = new FontIcon { Glyph = "\uE8B7" } };
        airDropItem.Click += (_, _) => { ShowMainWindow(); MainWindowInstance?.NavigateTo("AirDrop"); };

        var mirrorItem = new MenuFlyoutItem { Text = "Mirror iPhone", Icon = new FontIcon { Glyph = "\uE8A7" } };
        mirrorItem.Click += (_, _) => { ShowMainWindow(); MainWindowInstance?.NavigateTo("Mirror"); };

        var notifItem = new MenuFlyoutItem { Text = "Notifications", Icon = new FontIcon { Glyph = "\uE7E7" } };
        notifItem.Click += (_, _) => { ShowMainWindow(); MainWindowInstance?.NavigateTo("Notifications"); };

        var settingsItem = new MenuFlyoutItem { Text = "Settings", Icon = new FontIcon { Glyph = "\uE713" } };
        settingsItem.Click += (_, _) => { ShowMainWindow(); MainWindowInstance?.NavigateTo("Settings"); };

        flyout.Items.Add(openItem);
        flyout.Items.Add(airDropItem);
        flyout.Items.Add(mirrorItem);
        flyout.Items.Add(notifItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(settingsItem);
        flyout.Items.Add(new MenuFlyoutSeparator());

        var quitItem = new MenuFlyoutItem { Text = "Quit Ecosys", Icon = new FontIcon { Glyph = "\uE711" } };
        quitItem.Click += (_, _) => QuitApp();
        flyout.Items.Add(quitItem);

        return flyout;
    }

    private static void ShowMainWindow()
    {
        MainWindowInstance ??= new MainWindow();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(MainWindowInstance);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        AppWindow.GetFromWindowId(windowId)?.Show();
        ShowWindow(hwnd, IsIconic(hwnd) ? SwRestore : SwShow);
        SetForegroundWindow(hwnd);
        MainWindowInstance.Activate();
    }

    internal static void ShutdownFromWindowClose() => (Current as App)?.QuitApp();

    private void QuitApp()
    {
        _trayIcon?.Dispose();
        Task.Run(async () =>
        {
            try
            {
                FocusState.Stop();
                ClipboardSync.Stop();
                await NamedPipeServer.DisposeAsync();
                await AirDropServer.StopAsync();
                await AirPlayMirror.StopAsync();
                BleHid.Stop();
                await AncsClient.StopAsync();
                await WebSocketServer.StopAsync();
                MdnsService.StopAll();
            }
            catch { }
        }).Wait(1500);

        AirPlayMirrorService.CleanupOrphanedProcesses();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Current.Exit();
    }

    private sealed class RelayTrayCommand(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
