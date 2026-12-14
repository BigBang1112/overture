using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Contracts;
using Overture.Desktop.Logging;
using Overture.Desktop.Updates;
using Overture.Desktop.Views;

namespace Overture.Desktop;

public sealed partial class App : Application
{
    private FileLoggerProvider? _logProvider;
    private ILoggerFactory? _loggerFactory;
    private DesktopLock? _lock;

    internal string LogFolder => _logProvider?.Directory ?? LogDirectory.Resolve();

    internal ILoggerFactory LoggerFactory => _loggerFactory ?? NullLoggerFactory.Instance;

    /// <summary>
    /// The desktop's logger, for controls that XAML creates and that log only failures of fire-and-forget work, such
    /// as copying to the clipboard. What the window creates gets its logger passed in instead.
    /// </summary>
    internal static ILogger CurrentLogger =>
        (Current as App)?.LoggerFactory.CreateLogger("Overture.Desktop") ?? NullLogger.Instance;

    /// <summary>Receives complete JSON log lines from child processes.</summary>
    internal Action<string> ChildDiagnostics => line => _logProvider?.Write(line);

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        _logProvider = new FileLoggerProvider(LogDirectory.Resolve());
        _loggerFactory = Microsoft.Extensions.Logging.LoggerFactory.Create(logging => logging.AddProvider(_logProvider));
        DesktopLog.Starting(
            _loggerFactory.CreateLogger("Overture.Desktop"),
            typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Exit += (_, _) =>
            {
                _lock?.Dispose();
                ShutDownLogging();
            };

            // Usually nothing else holds the lock, and the window opens without waiting.
            var data = DataFolder.FromEnvironment();
            _lock = DesktopLock.TryTake(data);
            if (_lock is not null)
            {
                desktop.MainWindow = new MainWindow(data, updates: GitHubUpdates.ForThisCopy());
            }
            else
            {
                var logger = LoggerFactory.CreateLogger("Overture.Desktop");
                HandOverAsync(desktop, data, logger).Forget(logger);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Brings the running app to the front and exits, or opens the window if that app has exited meanwhile.</summary>
    private async Task HandOverAsync(IClassicDesktopStyleApplicationLifetime desktop, DataFolder data, ILogger logger)
    {
        try
        {
            _lock = await DesktopLock.TakeOrHandOverAsync(data, logger, CancellationToken.None);
        }
        finally
        {
            // Without a window the app would never exit.
            if (_lock is null)
            {
                desktop.Shutdown();
            }
        }

        var window = new MainWindow(data, updates: GitHubUpdates.ForThisCopy());
        desktop.MainWindow = window;
        window.Show();
    }

    private void ShutDownLogging()
    {
        if (_loggerFactory is not null)
        {
            DesktopLog.Stopping(_loggerFactory.CreateLogger("Overture.Desktop"));
            _loggerFactory.Dispose();
        }

        _logProvider?.Dispose();
    }
}
