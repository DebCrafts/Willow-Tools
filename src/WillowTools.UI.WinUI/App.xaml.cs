using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using System;

namespace WillowTools.UI.WinUI;

/// <summary>
/// Provides application-specific behavior to supplement the default Application class.
/// </summary>
public partial class App : Application
{
    private IServiceProvider? _services;
    private ILogger<App>? _logger;
    private Window? _mainWindow;

    /// <summary>
    /// Initializes a new instance of the <see cref="App"/> class.
    /// </summary>
    public App()
    {
        // Initialize Serilog for early startup logging
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Console()
            .WriteTo.File("logs/willowtools-.txt", rollingInterval: RollingInterval.Day)
            .CreateLogger();

        this.InitializeComponent();
    }

    /// <summary>
    /// Invoked when the application is launched.
    /// </summary>
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Log.Information("Application launched");

        // Set up DI container for the application lifetime
        var services = new ServiceCollection();
        ConfigureServices(services);
        _services = services.BuildServiceProvider();
        
        _logger = _services.GetService<ILogger<App>>();
        _logger?.LogInformation("DI container configured");

        _mainWindow = _services.GetRequiredService<MainWindow>();
        _mainWindow.Activate();
    }

    private void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(logging =>
        {
            logging.ClearProviders();
            logging.AddSerilog(dispose: true);
        });

        // Register application services
        services.AddSingleton<App>(this);
        services.AddSingleton<MainWindow>();
        
        // Add other services from referenced projects
        // services.AddWillowToolsCore();
        // services.AddWillowToolsGrpcClient();
    }
}