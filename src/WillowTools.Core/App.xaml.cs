using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using GrpcDotNetNamedPipes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;
using WillowTools.Common;
using WillowTools.Core.GrpcServices;
using WillowTools.Core.Native;
using WillowTools.Core.Services;
using WillowTools.Core.Shell;
using WillowTools.Core.Wallpaper;

namespace WillowTools.Core;

/// <summary>
/// Headless WPF host for the Willow Tools engine. Owns the wallpaper layer,
/// widget windows, taskbar customisation and the named-pipe gRPC server.
/// </summary>
public partial class App : System.Windows.Application
{
    private const string AppMutexName = "Global\\WillowTools_Core_SingleInstance";
    private const string GrpcPipeName = "WillowToolsGrpcPipe";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;
    private IHost? _host;
    private NamedPipeServer? _grpcServer;
    private TrayIcon? _trayIcon;
    private readonly CancellationTokenSource _shutdownCts = new();

    /// <summary>
    /// Entry point of the background host.
    /// </summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Directory.CreateDirectory(AppPaths.AppData);
        InitializeLogging();

        Log.Information("Starting Willow Tools Core v{Version}", Assembly.GetExecutingAssembly().GetName().Version);

        if (!AcquireSingleInstanceMutex())
        {
            Log.Warning("Another Core instance is already running; forwarding command and exiting");
            await ForwardToExistingInstance(e.Args);
            Shutdown();
            return;
        }

        try
        {
            _host = BuildHost(e.Args);
            StartGrpcServer();
            await _host.StartAsync(_shutdownCts.Token);

            var settingsService = _host.Services.GetRequiredService<Svc.ISettingsService>();
            var settings = await settingsService.GetSettingsAsync();
            StartupRegistration.Apply(settings.StartWithWindows, !settings.StartMinimized);
            settingsService.SettingsChanged += (_, args) =>
            {
                if (args.Section is "General" or "All")
                {
                    var current = settingsService.CurrentSettings;
                    StartupRegistration.Apply(current.StartWithWindows, !current.StartMinimized);
                }
            };

            // Parallelize independent startup tasks
            var widgetHost = _host.Services.GetRequiredService<Svc.IWidgetHostService>();
            var wallpaperEngine = _host.Services.GetRequiredService<Svc.IWallpaperEngine>();
            var previewService = _host.Services.GetRequiredService<WallpaperPreviewService>();

            await Task.WhenAll(
                widgetHost.InitializeAsync(),
                wallpaperEngine is WallpaperEngine concreteWallpaperEngine
                    ? concreteWallpaperEngine.RestoreStateAsync()
                    : Task.CompletedTask,
                Task.Run(() => previewService.Prewarm())
            );

            _trayIcon = _host.Services.GetRequiredService<TrayIcon>();
            Log.Information("Willow Tools Core started successfully");
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Willow Tools Core failed to start");
            System.Windows.MessageBox.Show(
                "Willow Tools could not start. Check the log for details.\n\n" + ex.Message,
                "Willow Tools",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void InitializeLogging()
    {
        Directory.CreateDirectory(AppPaths.Logs);
        var logPath = Path.Combine(AppPaths.Logs, "core-.log");

        var isDevelopment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") == "Development" ||
                            Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") == "Development" ||
                            System.Diagnostics.Debugger.IsAttached;

        var config = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(new Serilog.Core.LoggingLevelSwitch(isDevelopment ? Serilog.Events.LogEventLevel.Debug : Serilog.Events.LogEventLevel.Information))
            .Enrich.FromLogContext()
            .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7, buffered: true, flushToDiskInterval: TimeSpan.FromSeconds(5));

        if (isDevelopment)
        {
            config.WriteTo.Console();
        }

        Log.Logger = config.CreateLogger();
    }

    private bool AcquireSingleInstanceMutex()
    {
        try
        {
            _singleInstanceMutex = new Mutex(true, AppMutexName, out _ownsMutex);
            return _ownsMutex;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error acquiring the single-instance mutex");
            return false;
        }
    }

    private async Task ForwardToExistingInstance(string[] args)
    {
        try
        {
            var channel = new NamedPipeChannel(".", GrpcPipeName);
            var client = new GrpcCommon.Commands.CommandsClient(channel);
            var request = new GrpcCommon.ForwardCommandRequest();
            request.Args.AddRange(args);
            await client.ForwardCommandAsync(request);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to forward command to the running instance");
        }
    }

    private IHost BuildHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);

        builder.Configuration
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
            .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: true)
            .AddEnvironmentVariables("WILLOWTOOLS_")
            .AddCommandLine(args);

        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(dispose: false);

        builder.Services.AddSingleton<IConfiguration>(builder.Configuration);
        builder.Services.AddSingleton<WallpaperLibrary>();
        builder.Services.AddSingleton<WallpaperPreviewService>();
        builder.Services.AddSingleton<DesktopWallpaperController>();
        builder.Services.AddSingleton<WallpaperEngine>();
        builder.Services.AddSingleton<Svc.IWallpaperEngine>(sp => sp.GetRequiredService<WallpaperEngine>());
        builder.Services.AddSingleton<Svc.ISettingsService, SettingsService>();
        builder.Services.AddSingleton<Svc.IDisplayManager, DisplayManager>();
        builder.Services.AddSingleton<WidgetHostService>();
        builder.Services.AddSingleton<Svc.IWidgetHostService>(sp => sp.GetRequiredService<WidgetHostService>());
        builder.Services.AddSingleton<TaskbarManager>();
        builder.Services.AddSingleton<Svc.ITaskbarManager>(sp => sp.GetRequiredService<TaskbarManager>());
        builder.Services.AddSingleton<PlaybackService>();
        builder.Services.AddSingleton<Svc.IPlaybackService>(sp => sp.GetRequiredService<PlaybackService>());
        builder.Services.AddSingleton<Svc.IWatchdogService, WatchdogService>();
        builder.Services.AddSingleton<TrayIcon>();
        builder.Services.AddSingleton<ProfileService>();
        builder.Services.AddSingleton<Svc.IProfileService>(sp => sp.GetRequiredService<ProfileService>());
        builder.Services.AddSingleton<GalleryService>();
        builder.Services.AddSingleton<Svc.IGalleryService>(sp => sp.GetRequiredService<GalleryService>());

        builder.Services.AddSingleton<DesktopServiceImpl>();
        builder.Services.AddSingleton<SettingsServiceImpl>();
        builder.Services.AddSingleton<DisplayServiceImpl>();
        builder.Services.AddSingleton<WidgetServiceImpl>();
        builder.Services.AddSingleton<TaskbarServiceImpl>();
        builder.Services.AddSingleton<CommandsServiceImpl>();
        builder.Services.AddSingleton<ProfileServiceImpl>();
        builder.Services.AddSingleton<GalleryServiceImpl>();

        return builder.Build();
    }

    private void StartGrpcServer()
    {
        _grpcServer = new NamedPipeServer(GrpcPipeName);
        var services = _host!.Services;

        GrpcCommon.DesktopService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<DesktopServiceImpl>());
        GrpcCommon.SettingsService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<SettingsServiceImpl>());
        GrpcCommon.DisplayService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<DisplayServiceImpl>());
        GrpcCommon.WidgetService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<WidgetServiceImpl>());
        GrpcCommon.TaskbarService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<TaskbarServiceImpl>());
        GrpcCommon.Commands.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<CommandsServiceImpl>());
        GrpcCommon.ProfileService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<ProfileServiceImpl>());
        GrpcCommon.GalleryService.BindService(_grpcServer.ServiceBinder, services.GetRequiredService<GalleryServiceImpl>());

        _grpcServer.Start();
        Log.Information("gRPC server started on named pipe {PipeName}", GrpcPipeName);
    }

    /// <summary>
    /// Application shutdown: restore the taskbar if it was hidden, close live
    /// wallpaper windows and dispose the host.
    /// </summary>
    protected override async void OnExit(ExitEventArgs e)
    {
        Log.Information("Shutting down Willow Tools Core...");
        _shutdownCts.Cancel();

        try
        {
            _trayIcon?.Dispose();
            _trayIcon = null;

            if (_host != null)
            {
                var taskbar = _host.Services.GetService<Svc.ITaskbarManager>();
                taskbar?.SetVisibleAsync(true).GetAwaiter().GetResult();

                await _host.StopAsync(TimeSpan.FromSeconds(8));
                _host.Dispose();
                _host = null;
            }

            _grpcServer?.Dispose();
            _grpcServer = null;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during shutdown");
        }
        finally
        {
            ReleaseSingleInstanceMutex();
            Log.CloseAndFlush();
        }

        base.OnExit(e);
    }

    private void ReleaseSingleInstanceMutex()
    {
        try
        {
            if (_ownsMutex && _singleInstanceMutex != null)
            {
                _singleInstanceMutex.ReleaseMutex();
                _singleInstanceMutex.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error releasing the single-instance mutex");
        }
    }
}
