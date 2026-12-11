using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Grpc.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Svc = WillowTools.Common.Services;
using GrpcCommon = WillowTools.Grpc.Common;
using WillowTools.Core.Services;
using WillowTools.Core.GrpcServices;

namespace WillowTools.Core;

/// <summary>
/// Core application entry point. Runs as a headless WPF application (no main window)
/// that hosts the gRPC server for inter-process communication.
/// </summary>
public partial class App : System.Windows.Application
{
    private const string AppMutexName = "Global\\WillowTools_Core_SingleInstance";
    private const string GrpcPipeName = "WillowToolsGrpcPipe";
    
    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex = false;
    private IHost? _host;
    private Server? _grpcServer;
    private readonly CancellationTokenSource _shutdownCts = new();
    private static readonly string AppDataPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WillowTools");

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        
        // Initialize logging first
        InitializeLogging();
        
        Log.Information("Starting Willow Tools Core v{Version}", Assembly.GetExecutingAssembly().GetName().Version);
        
        // Single-instance enforcement
        if (!AcquireSingleInstanceMutex())
        {
            Log.Warning("Another instance is already running. Forwarding arguments and exiting.");
            await ForwardToExistingInstance(e.Args);
            Shutdown();
            return;
        }
        
        // Ensure app data directory exists
        Directory.CreateDirectory(AppDataPath);
        
        // Build host with DI and configuration
        _host = BuildHost(e.Args);
        
        // Start gRPC server
        StartGrpcServer();
        
        // Start hosted services
        await _host.StartAsync(_shutdownCts.Token);
        
        Log.Information("Willow Tools Core started successfully");
    }

    private void InitializeLogging()
    {
        var logPath = Path.Combine(AppDataPath, "Logs", "core-.log");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
        
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .WriteTo.File(logPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: 7)
            .CreateLogger();
    }

    private bool AcquireSingleInstanceMutex()
    {
        try
        {
            _singleInstanceMutex = new Mutex(true, AppMutexName, out _ownsMutex);
            
            if (!_ownsMutex)
            {
                Log.Warning("Failed to acquire single-instance mutex");
                return false;
            }
            
            Log.Debug("Acquired single-instance mutex");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error acquiring single-instance mutex");
            return false;
        }
    }

    private async Task ForwardToExistingInstance(string[] args)
    {
        try
        {
            // Connect to existing instance via gRPC and forward command
            var channel = new Channel(GrpcPipeName, ChannelCredentials.Insecure);
            var client = new GrpcCommon.Commands.CommandsClient(channel);
            
            var request = new GrpcCommon.ForwardCommandRequest
            {
                Args = { args }
            };
            
            await client.ForwardCommandAsync(request);
            Log.Debug("Forwarded command to existing instance");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to forward command to existing instance");
        }
    }

    private IHost BuildHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        
        // Configuration
        builder.Configuration
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
            .AddJsonFile("appsettings.Development.json", optional: true, reloadOnChange: true)
            .AddEnvironmentVariables("WILLOWTOOLS_")
            .AddCommandLine(args);
        
        // Logging
        builder.Logging.ClearProviders();
        builder.Logging.AddSerilog(dispose: true);
        
        // Services
        builder.Services.AddSingleton<IConfiguration>(builder.Configuration);
        builder.Services.AddSingleton<Svc.IWallpaperEngine, WallpaperEngine>();
        builder.Services.AddSingleton<Svc.ISettingsService, SettingsService>();
        builder.Services.AddSingleton<Svc.IDisplayManager, DisplayManager>();
        builder.Services.AddSingleton<Svc.IWidgetHostService, WidgetHostService>();
        builder.Services.AddSingleton<Svc.ITaskbarManager, TaskbarManager>();
        builder.Services.AddSingleton<Svc.IPlaybackService, PlaybackService>();
        builder.Services.AddSingleton<Svc.IWatchdogService, WatchdogService>();
        
        // Grpc services
        builder.Services.AddSingleton<DesktopServiceImpl>();
        builder.Services.AddSingleton<SettingsServiceImpl>();
        builder.Services.AddSingleton<DisplayServiceImpl>();
        builder.Services.AddSingleton<WidgetServiceImpl>();
        builder.Services.AddSingleton<TaskbarServiceImpl>();
        builder.Services.AddSingleton<CommandsServiceImpl>();
        
        return builder.Build();
    }

    private void StartGrpcServer()
    {
        try
        {
            // Use standard gRPC with named pipes via Grpc.Core
            // For named pipes on Windows, we use a custom implementation
            // For now, use a simple in-process approach
            _grpcServer = new Server
            {
                Services = 
                {
                    GrpcCommon.DesktopService.BindService(_host!.Services.GetRequiredService<DesktopServiceImpl>()),
                    GrpcCommon.SettingsService.BindService(_host!.Services.GetRequiredService<SettingsServiceImpl>()),
                    GrpcCommon.DisplayService.BindService(_host!.Services.GetRequiredService<DisplayServiceImpl>()),
                    GrpcCommon.WidgetService.BindService(_host!.Services.GetRequiredService<WidgetServiceImpl>()),
                    GrpcCommon.TaskbarService.BindService(_host!.Services.GetRequiredService<TaskbarServiceImpl>()),
                    GrpcCommon.Commands.BindService(_host!.Services.GetRequiredService<CommandsServiceImpl>()),
                },
                Ports = { new ServerPort("localhost", 50051, ServerCredentials.Insecure) }
            };
            
            _grpcServer.Start();
            Log.Information("gRPC server started on port 50051");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start gRPC server");
            throw;
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        Log.Information("Shutting down Willow Tools Core...");
        
        _shutdownCts.Cancel();
        
        try
        {
            if (_grpcServer != null)
            {
                await _grpcServer.ShutdownAsync();
                Log.Debug("gRPC server stopped");
            }
            
            if (_host != null)
            {
                await _host.StopAsync(TimeSpan.FromSeconds(10));
                _host.Dispose();
                Log.Debug("Host stopped");
            }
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
                Log.Debug("Released single-instance mutex");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error releasing mutex");
        }
    }

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        // Handled in OnStartup
    }

    private void Application_Exit(object sender, ExitEventArgs e)
    {
        // Handled in OnExit
    }
}