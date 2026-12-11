using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.Logging.Abstractions;
using Overture.Desktop.Logging;
using Overture.Desktop.Views;

namespace Overture.Desktop;

public sealed partial class App : Application
{
    private FileLoggerProvider? _logProvider;
    private ILoggerFactory? _loggerFactory;

    internal string LogFolder => _logProvider?.Directory ?? LogDirectory.Resolve();

    internal ILoggerFactory LoggerFactory => _loggerFactory ?? NullLoggerFactory.Instance;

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
            desktop.MainWindow = new MainWindow();
            desktop.Exit += (_, _) => ShutDownLogging();
        }

        base.OnFrameworkInitializationCompleted();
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
