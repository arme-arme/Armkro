using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Armkro.App.Services;
using Armkro.App.Theming;
using Armkro.Core;
using Armkro.Core.Logging;
using Armkro.Core.Themes;
using Microsoft.Web.WebView2.Core;

namespace Armkro.App;

public partial class App : Application
{
    private SingleInstance? _singleInstance;

    public static AppServices Services { get; private set; } = null!;

    public static string Version { get; } =
        typeof(App).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";

    public static string ExecutablePath => Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "Armkro.exe";

#if ARMKRO_TESTHOOKS
    // Before App.xaml is loaded, so its resources are in the trace too (test builds only).
    static App() => Testing.StartupTrace.Start();
#endif

    /// <summary>
    /// True while a version from before the rename (Armchro.exe, 0.5.2 or older) runs on the default data folder that
    /// this start would move. Portable and test copies (their own data folder) are not affected.
    /// </summary>
    private static bool OldNameStillOpen()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ARMKRO_DATA_DIR"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ARMCHRO_DATA_DIR")))
        {
            return false;
        }

        var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Armchro");
        if (!Directory.Exists(legacy) || LegacyDataFolder.IsLink(legacy))
        {
            return false;
        }

        var processes = Process.GetProcessesByName("Armchro");
        try
        {
            return processes.Any(p => p.Id != Environment.ProcessId);
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (OldNameStillOpen())
        {
            // Its data folder is about to be renamed to Armkro's, which cannot happen while it has files open, and
            // the two must never use the same data at the same time.
            MessageBox.Show(
                "Armchro, as Armkro was called before, is still open.\n\nClose it, then start Armkro again. Your tabs, " +
                "bookmarks, profiles and settings move over to Armkro by themselves.",
                "Armkro", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(3);
            return;
        }

        Log.Initialize(AppPaths.LogsDir);
        if (AppPaths.MigrationNote is { } migration)
        {
            Log.Info(migration);
            if (Armkro.Core.Platform.StartupRegistration.MigrateLegacy(ExecutablePath))
            {
                Log.Info("Moved the Windows startup entry to the new name.");
            }
        }

        Infrastructure.StartupTimer.Mark(".NET runtime and WPF ready (OnStartup)");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        Infrastructure.A11y.Register();
        SessionEnding += (_, _) =>
        {
            // Windows is signing out or shutting down: save the session and close without questions.
            Armkro.App.Windows.MainWindow.SessionEnding = true;
            Services?.SaveAllSessions();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("Unhandled exception (fatal).", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };

        if (UpdateService.HelperWork(e.Args) is { } work)
        {
            RunUpdateHelper(work);
            return;
        }

        var arguments = StartupArguments.Parse(e.Args);
        _singleInstance = new SingleInstance();
        if (!_singleInstance.IsFirstInstance)
        {
            // Another Armkro is running: hand the request over and exit.
            if (_singleInstance.SendToFirstInstance(e.Args))
            {
                Shutdown();
                return;
            }
        }

        if (UpdateService.GoBackAfterFailedStarts())
        {
            Shutdown();
            return;
        }

#if ARMKRO_TESTHOOKS
        if (Environment.GetEnvironmentVariable("ARMKRO_E2E_FAIL_BUILD") is { Length: > 0 } broken && broken == UpdateService.BuildNumber.ToString())
        {
            Environment.Exit(71); // simulates an update that cannot start
        }
#endif
        ThemeManager.Apply(Resources, ThemePresets.Default);
        Log.Info($"Armkro {Version} starting (pid {Environment.ProcessId}).");

        string runtimeVersion;
        try
        {
            runtimeVersion = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            var result = MessageBox.Show(
                "Armkro needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC.\n\n" +
                "Open Microsoft's download page now?",
                "Armkro", MessageBoxButton.YesNo, MessageBoxImage.Error);
            if (result == MessageBoxResult.Yes)
            {
                Process.Start(new ProcessStartInfo("https://developer.microsoft.com/microsoft-edge/webview2/") { UseShellExecute = true });
            }

            Shutdown(2);
            return;
        }

        Log.Info($"WebView2 runtime {runtimeVersion}.");
        Infrastructure.StartupTimer.Mark("WebView2 runtime checked");

        try
        {
            Services = new AppServices(this);
            ApplyInterfaceRendering(Services.Settings.GpuInterfaceRendering);
            Infrastructure.StartupTimer.Mark("app services created");
#if ARMKRO_TESTHOOKS
            Testing.StartupTrace.Prewarm();
#endif

            // Before Start: while the profile picker is open, a second launch must reach this instance. If it could
            // not, it would start on the same data folder itself. Requests wait until a profile is open.
            _singleInstance.StartListening(args => Dispatcher.BeginInvoke(() => Services.HandleRemoteArguments(args)));
            Services.Start(arguments);
#if ARMKRO_TESTHOOKS
            Testing.TestHooks.Start();
#endif
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed.", ex);
            MessageBox.Show("Armkro could not start:\n\n" + ex.Message + "\n\nDetails were written to " + AppPaths.LogsDir,
                "Armkro", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <summary>
    /// Software rendering of the interface avoids creating a Direct3D device for WPF, which took ~0.8 s and
    /// ~55 MB on the development PC. Must run before the first window is created. ARMKRO_UI_RENDER
    /// (software|hardware) overrides the setting for measurements.
    /// </summary>
    private static void ApplyInterfaceRendering(bool gpu)
    {
        var overrideMode = Environment.GetEnvironmentVariable("ARMKRO_UI_RENDER");
        if (overrideMode == "hardware")
        {
            gpu = true;
        }
        else if (overrideMode == "software")
        {
            gpu = false;
        }

        System.Windows.Media.RenderOptions.ProcessRenderMode = gpu
            ? System.Windows.Interop.RenderMode.Default
            : System.Windows.Interop.RenderMode.SoftwareOnly;
        Log.Info($"Interface rendering: {(gpu ? "GPU" : "software")}.");
    }

    /// <summary>This process only replaces Armkro.exe after Armkro closed (see UpdateInstaller); it opens no browser window.</summary>
    private async void RunUpdateHelper(Action work)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        ThemeManager.Apply(Resources, ThemePresets.Default);
        var window = new Window
        {
            Title = "Armkro",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ShowActivated = false,
            Style = (Style)FindResource("ThemedWindow"),
            Content = new System.Windows.Controls.StackPanel
            {
                Margin = new Thickness(22, 18, 22, 22),
                Children =
                {
                    new System.Windows.Controls.TextBlock { Text = "Updating Armkro…", FontSize = 16, FontWeight = FontWeights.SemiBold },
                    new System.Windows.Controls.TextBlock
                    {
                        Text = "Your browsing data is backed up first. This takes a few seconds.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14),
                    },
                    new System.Windows.Controls.ProgressBar { IsIndeterminate = true, Height = 4 },
                },
            },
        };
        window.Closing += (_, args) => args.Cancel = _helperRunning;
        _helperRunning = true;
        window.Show();
        try
        {
            await Task.Run(work);
        }
        catch (Exception ex)
        {
            Log.Error("The update helper failed.", ex);
        }

        _helperRunning = false;
        Shutdown();
    }

    private bool _helperRunning;

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Services?.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Error during shutdown.", ex);
        }

        try
        {
            Services?.Updates.OnExit();
        }
        catch (Exception ex)
        {
            Log.Error("The update could not be prepared.", ex);
        }

        _singleInstance?.Dispose();
        Log.Info("Armkro exited.");
        base.OnExit(e);
    }

    private readonly HashSet<string> _reportedErrors = new();
    private bool _errorMessageOpen;

    /// <summary>
    /// Logs and survives an unexpected error. The same error is reported to the user only once, and never while
    /// another report is open: a fault in a timer must not stack a new modal box every 30 seconds (which also
    /// blocked closing Armkro).
    /// </summary>
    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception.", e.Exception);
        e.Handled = true;
        try
        {
            Services?.SaveAllSessions();
        }
        catch
        {
            // ignore
        }

        var key = e.Exception.GetType().FullName + "|" + e.Exception.Message;
        if (_errorMessageOpen || !_reportedErrors.Add(key))
        {
            return;
        }

#if ARMKRO_TESTHOOKS
        Testing.TestHooks.Record("error", e.Exception.Message);
        if (Environment.GetEnvironmentVariable("ARMKRO_TEST_PIPE") is { Length: > 0 })
        {
            return; // tests read the log and events; a modal box would block them
        }
#endif
        _errorMessageOpen = true;
        try
        {
            MessageBox.Show(
                "Something went wrong, but Armkro recovered and your tabs were saved.\n\n" + e.Exception.Message,
                "Armkro", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _errorMessageOpen = false;
        }
    }
}
