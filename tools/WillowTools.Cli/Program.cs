using WillowTools.Common.Services;
using WillowTools.Grpc.Client;
using GrpcCommon = WillowTools.Grpc.Common;

var command = args.Length > 0 ? args[0].ToLowerInvariant() : "status";

// Commands that don't require Core connection
var noCoreCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "help", "--help", "-h", "version", "--version", "-v"
};

if (noCoreCommands.Contains(command))
{
    PrintHelp();
    return 0;
}

using var client = new WillowClient();
if (!await client.EnsureCoreAsync())
{
    Console.Error.WriteLine("Willow Tools Core is not running and could not be started.");
    return 1;
}

try
{
    switch (command)
    {
        case "status":
            await PrintStatusAsync(client);
            break;
        case "displays":
            await PrintDisplaysAsync(client);
            break;
        case "wallpapers" when args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase):
            await PrintWallpapersAsync(client);
            break;
        case "wallpapers" when args.Length >= 4 && args[1].Equals("set", StringComparison.OrdinalIgnoreCase):
        {
            var result = await client.SetWallpaperAsync(args[2], int.Parse(args[3]));
            Console.WriteLine(result.Message);
            break;
        }
        case "wallpapers" when args.Length >= 3 && args[1].Equals("close", StringComparison.OrdinalIgnoreCase):
        {
            var result = await client.CloseWallpaperAsync(int.Parse(args[2]));
            Console.WriteLine(result.Message);
            break;
        }
        case "widgets" when args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase):
            await PrintWidgetsAsync(client);
            break;
        case "widgets" when args.Length >= 3 && args[1].Equals("add", StringComparison.OrdinalIgnoreCase):
        {
            var monitor = args.Length >= 4 ? int.Parse(args[3]) : 0;
            var result = await client.LoadWidgetAsync(args[2], monitor);
            Console.WriteLine(result.Message);
            break;
        }
        case "widgets" when args.Length >= 3 && args[1].Equals("remove", StringComparison.OrdinalIgnoreCase):
        {
            var result = await client.UnloadWidgetAsync(args[2]);
            Console.WriteLine(result.Message);
            break;
        }
        case "widgets" when args.Length >= 4 && args[1].Equals("lock", StringComparison.OrdinalIgnoreCase):
        {
            var result = await client.SetWidgetLockedAsync(args[2], bool.Parse(args[3]));
            Console.WriteLine(result.Message);
            break;
        }
        case "widgets" when args.Length >= 3 && args[1].Equals("import", StringComparison.OrdinalIgnoreCase):
        {
            var result = await client.ImportRainmeterSkinAsync(args[2]);
            Console.WriteLine(result.Message);
            break;
        }
        case "theme" when args.Length >= 2:
        {
            var settings = await client.GetSettingsAsync();
            settings.Theme = args[1].ToLowerInvariant();
            var result = await client.UpdateSettingsAsync(settings);
            Console.WriteLine(result.Message);
            break;
        }
        case "taskbar" when args.Length >= 2 && args[1].Equals("reset", StringComparison.OrdinalIgnoreCase):
        {
            await client.SetTaskbarVisibleAsync(true);
            await client.SetTaskbarAutoHideAsync(false);
            await client.SetTaskbarModeAsync(TaskbarMode.None);
            await client.SetTaskbarOpacityAsync(100);
            Console.WriteLine("Taskbar restored.");
            break;
        }
        case "taskbar" when args.Length >= 2 && args[1].Equals("match", StringComparison.OrdinalIgnoreCase):
            Console.WriteLine((await client.MatchTaskbarColorAsync()).Message);
            break;
        case "taskbar" when args.Length >= 3:
        {
            switch (args[1].ToLowerInvariant())
            {
                case "mode":
                    Console.WriteLine((await client.SetTaskbarModeAsync(Enum.Parse<TaskbarMode>(args[2], true))).Message);
                    break;
                case "opacity":
                    Console.WriteLine((await client.SetTaskbarOpacityAsync(int.Parse(args[2]))).Message);
                    break;
                case "color":
                    Console.WriteLine((await client.SetTaskbarColorAsync(args[2])).Message);
                    break;
                case "autohide":
                    Console.WriteLine((await client.SetTaskbarAutoHideAsync(bool.Parse(args[2]))).Message);
                    break;
                case "visible":
                    Console.WriteLine((await client.SetTaskbarVisibleAsync(bool.Parse(args[2]))).Message);
                    break;
                case "match":
                    Console.WriteLine((await client.MatchTaskbarColorAsync()).Message);
                    break;
                default:
                    Console.WriteLine("Unknown taskbar command.");
                    break;
            }

            break;
        }
        case "profiles" when args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase):
            await PrintProfilesAsync(client);
            break;
        case "profiles" when args.Length >= 3 && args[1].Equals("save", StringComparison.OrdinalIgnoreCase):
        {
            var description = args.Length >= 4 ? args[3] : string.Empty;
            Console.WriteLine((await client.SaveProfileAsync(args[2], description)).Message);
            break;
        }
        case "profiles" when args.Length >= 3 && args[1].Equals("apply", StringComparison.OrdinalIgnoreCase):
            Console.WriteLine((await client.ApplyProfileAsync(args[2])).Message);
            break;
        case "profiles" when args.Length >= 3 && args[1].Equals("delete", StringComparison.OrdinalIgnoreCase):
            Console.WriteLine((await client.DeleteProfileAsync(args[2])).Message);
            break;
        case "schedule" when args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase):
            await PrintScheduleAsync(client);
            break;
        case "schedule" when args.Length >= 4 && args[1].Equals("add", StringComparison.OrdinalIgnoreCase):
        {
            var days = args.Length >= 5 ? args[4] : "daily";
            var entries = (await client.GetScheduleAsync()).ToList();
            entries.Add(new GrpcCommon.ScheduleEntry
            {
                Id = string.Empty,
                ProfileId = args[2],
                Time = args[3],
                Days = days,
                Enabled = true
            });
            Console.WriteLine((await client.UpdateScheduleAsync(entries)).Message);
            break;
        }
        case "schedule" when args.Length >= 2 && args[1].Equals("clear", StringComparison.OrdinalIgnoreCase):
            Console.WriteLine((await client.UpdateScheduleAsync(Array.Empty<GrpcCommon.ScheduleEntry>())).Message);
            break;
        case "gallery" when args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase):
            await PrintGalleryAsync(client);
            break;
        case "gallery" when args.Length >= 3 && args[1].Equals("install", StringComparison.OrdinalIgnoreCase):
            Console.WriteLine((await client.InstallGalleryItemAsync(args[2])).Message);
            break;
        default:
            PrintHelp();
            return 2;
    }

    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static async Task PrintStatusAsync(WillowClient client)
{
    // Run independent status queries in parallel
    var displaysTask = client.GetDisplaysAsync();
    var wallpapersTask = client.GetWallpapersAsync();
    var widgetsTask = client.GetWidgetsAsync();
    var taskbarTask = client.GetTaskbarStateAsync();
    var settingsTask = client.GetSettingsAsync();

    await Task.WhenAll(displaysTask, wallpapersTask, widgetsTask, taskbarTask, settingsTask).ConfigureAwait(false);

    var displays = displaysTask.Result;
    var wallpapers = wallpapersTask.Result;
    var widgets = widgetsTask.Result;
    var taskbar = taskbarTask.Result;
    var settings = settingsTask.Result;

    Console.WriteLine("Willow Tools");
    Console.WriteLine($"  Displays        : {displays.Count}");
    foreach (var display in displays)
    {
        Console.WriteLine($"    #{display.Index} {display.Width}x{display.Height} @ {display.X},{display.Y}{(display.IsPrimary ? " (primary)" : string.Empty)}");
    }

    Console.WriteLine($"  Wallpapers      : {wallpapers.Count} ({wallpapers.Count(w => w.IsActive)} active)");
    foreach (var active in wallpapers.Where(w => w.IsActive))
    {
        Console.WriteLine($"    monitor {active.MonitorIndex + 1}: {active.Name}");
    }

    Console.WriteLine($"  Widgets         : {widgets.Count(w => w.IsActive)} active of {widgets.Count}");
    Console.WriteLine($"  Taskbar         : {taskbar.Mode}, opacity {taskbar.Opacity}%, visible={taskbar.IsVisible}, auto-hide={taskbar.AutoHide}");
    Console.WriteLine($"  Start at login  : {settings.StartWithWindows}");
}

static async Task PrintDisplaysAsync(WillowClient client)
{
    foreach (var display in await client.GetDisplaysAsync())
    {
        Console.WriteLine($"#{display.Index} {display.FriendlyName} {display.Width}x{display.Height} at {display.X},{display.Y} (primary={display.IsPrimary})");
    }
}

static async Task PrintWallpapersAsync(WillowClient client)
{
    foreach (var wallpaper in await client.GetWallpapersAsync())
    {
        Console.WriteLine($"{wallpaper.Id}\t{wallpaper.Type}\t{(wallpaper.IsActive ? "*" : " ")}\t{wallpaper.Name}\t{wallpaper.Path}");
    }
}

static async Task PrintWidgetsAsync(WillowClient client)
{
    foreach (var widget in await client.GetWidgetsAsync())
    {
        Console.WriteLine($"{widget.Id}\t{widget.Type}\t{(widget.IsActive ? "*" : " ")}\t{widget.Name}\tmonitor={widget.MonitorIndex}\t{widget.X},{widget.Y}\t{(widget.Locked ? "locked" : "unlocked")}");
    }
}

static async Task PrintProfilesAsync(WillowClient client)
{
    foreach (var profile in await client.GetProfilesAsync())
    {
        Console.WriteLine($"{profile.Id}\t{(profile.IsActive ? "*" : " ")}\t{profile.Name}\t{profile.WallpaperCount} wallpapers\t{profile.WidgetCount} widgets\t{profile.TaskbarMode}\t{profile.Description}");
    }
}

static async Task PrintScheduleAsync(WillowClient client)
{
    foreach (var entry in await client.GetScheduleAsync())
    {
        Console.WriteLine($"{entry.Id}\t{entry.Time}\t{entry.Days}\t{(entry.Enabled ? "on" : "off")}\t{entry.ProfileId}");
    }
}

static async Task PrintGalleryAsync(WillowClient client)
{
    foreach (var item in await client.GetGalleryAsync())
    {
        Console.WriteLine($"{item.Id}\t{item.Kind}\t{(item.Installed ? "installed" : "available")}\t{item.Name}\t{item.Author}\t{item.Description}");
    }
}

static void PrintHelp()
{
    Console.WriteLine("""
        Willow Tools CLI

        status
        displays
        wallpapers list
        wallpapers set <id> <monitor>
        wallpapers close <monitor>
        widgets list
        widgets add <id> [monitor]
        widgets remove <id>
        widgets import <skin-folder-or-ini>
        theme <system|light|dark>
        taskbar mode <None|Clear|Blur|Acrylic|Fluent|Color|Wallpaper>
        taskbar opacity <0-100>
        taskbar color <#RRGGBB>
        taskbar autohide <true|false>
        taskbar visible <true|false>
        taskbar match
        taskbar reset
        profiles list
        profiles save <name> [description]
        profiles apply <id>
        profiles delete <id>
        schedule list
        schedule add <profile-id> <HH:mm> [daily|0,1,2]
        schedule clear
        gallery list
        gallery install <id>
        """);
}
