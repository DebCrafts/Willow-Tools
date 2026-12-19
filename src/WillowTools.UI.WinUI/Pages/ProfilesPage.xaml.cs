using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WillowTools.Grpc.Client;
using GrpcCommon = WillowTools.Grpc.Common;

namespace WillowTools.UI.WinUI.Pages;

public sealed partial class ProfilesPage : Page
{
    private static readonly CheckBox[] DayBoxes = new CheckBox[7];
    private readonly WillowClient _client = ((App)Application.Current).Client;
    private readonly ObservableCollection<ProfileRow> _profiles = new();
    private readonly ObservableCollection<ScheduleRow> _schedule = new();
    private readonly List<GrpcCommon.ProfileSummary> _profileModels = new();
    private bool _loading;

    public ProfilesPage()
    {
        InitializeComponent();
        ProfilesList.ItemsSource = _profiles;
        ScheduleList.ItemsSource = _schedule;

        SizeChanged += (_, _) => UpdateResponsiveLayout();
        UpdateResponsiveLayout();
    }

    private void UpdateResponsiveLayout()
    {
        var narrow = ActualWidth < 820;

        if (narrow)
        {
            Grid.SetRow(ProfileNameBox, 0);
            Grid.SetColumn(ProfileNameBox, 0);
            Grid.SetColumnSpan(ProfileNameBox, 3);
            Grid.SetRow(ProfileDescriptionBox, 1);
            Grid.SetColumn(ProfileDescriptionBox, 0);
            Grid.SetColumnSpan(ProfileDescriptionBox, 3);
            Grid.SetRow(SaveProfileButton, 2);
            Grid.SetColumn(SaveProfileButton, 0);
            Grid.SetColumnSpan(SaveProfileButton, 3);
            SaveProfileButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        }
        else
        {
            Grid.SetRow(ProfileNameBox, 0);
            Grid.SetColumn(ProfileNameBox, 0);
            Grid.SetColumnSpan(ProfileNameBox, 1);
            Grid.SetRow(ProfileDescriptionBox, 0);
            Grid.SetColumn(ProfileDescriptionBox, 1);
            Grid.SetColumnSpan(ProfileDescriptionBox, 1);
            Grid.SetRow(SaveProfileButton, 0);
            Grid.SetColumn(SaveProfileButton, 2);
            Grid.SetColumnSpan(SaveProfileButton, 1);
            SaveProfileButton.HorizontalAlignment = HorizontalAlignment.Left;
        }

        ScheduleEditorGrid.ColumnDefinitions[0].Width = narrow
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(220);
        ScheduleEditorGrid.ColumnDefinitions[2].Width = narrow
            ? new GridLength(0)
            : new GridLength(1, GridUnitType.Star);

        if (narrow)
        {
            Grid.SetRow(ScheduleProfilePicker, 0);
            Grid.SetColumn(ScheduleProfilePicker, 0);
            Grid.SetColumnSpan(ScheduleProfilePicker, 4);
            ScheduleProfilePicker.HorizontalAlignment = HorizontalAlignment.Stretch;

            Grid.SetRow(ScheduleTime, 1);
            Grid.SetColumn(ScheduleTime, 0);
            Grid.SetColumnSpan(ScheduleTime, 1);
            ScheduleTime.HorizontalAlignment = HorizontalAlignment.Left;

            Grid.SetRow(DayPanel, 2);
            Grid.SetColumn(DayPanel, 0);
            Grid.SetColumnSpan(DayPanel, 4);

            Grid.SetRow(AddScheduleButton, 1);
            Grid.SetColumn(AddScheduleButton, 3);
            Grid.SetColumnSpan(AddScheduleButton, 1);
        }
        else
        {
            Grid.SetRow(ScheduleProfilePicker, 0);
            Grid.SetColumn(ScheduleProfilePicker, 0);
            Grid.SetColumnSpan(ScheduleProfilePicker, 1);
            ScheduleProfilePicker.HorizontalAlignment = HorizontalAlignment.Stretch;

            Grid.SetRow(ScheduleTime, 0);
            Grid.SetColumn(ScheduleTime, 1);
            Grid.SetColumnSpan(ScheduleTime, 1);
            ScheduleTime.HorizontalAlignment = HorizontalAlignment.Stretch;

            Grid.SetRow(DayPanel, 0);
            Grid.SetColumn(DayPanel, 2);
            Grid.SetColumnSpan(DayPanel, 1);

            Grid.SetRow(AddScheduleButton, 0);
            Grid.SetColumn(AddScheduleButton, 3);
            Grid.SetColumnSpan(AddScheduleButton, 1);
        }
    }

    private CheckBox[] Days => new[]
    {
        DaySun, DayMon, DayTue, DayWed, DayThu, DayFri, DaySat
    };

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_loading)
        {
            return;
        }

        _loading = true;
        try
        {
            var profiles = await _client.GetProfilesAsync();
            var schedule = await _client.GetScheduleAsync();

            _profileModels.Clear();
            _profileModels.AddRange(profiles);

            _profiles.Clear();
            foreach (var profile in profiles)
            {
                _profiles.Add(new ProfileRow(profile));
            }

            NoProfilesText.Visibility = profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            ScheduleProfilePicker.ItemsSource = _profileModels;
            if (ScheduleProfilePicker.SelectedItem == null && _profileModels.Count > 0)
            {
                ScheduleProfilePicker.SelectedIndex = 0;
            }

            _schedule.Clear();
            foreach (var entry in schedule)
            {
                var profileName = profiles.FirstOrDefault(p => p.Id == entry.ProfileId)?.Name ?? "Missing profile";
                _schedule.Add(new ScheduleRow
                {
                    Id = entry.Id,
                    ProfileId = entry.ProfileId,
                    Time = entry.Time,
                    Days = entry.Days,
                    Enabled = entry.Enabled,
                    TimeLabel = entry.Time,
                    ProfileName = profileName,
                    DaysLabel = FormatDays(entry.Days)
                });
            }

            NoScheduleText.Visibility = schedule.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            StatusBar.IsOpen = false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            Ui.ShowStatus(StatusBar, false, "Willow Core is offline", "Profiles could not be loaded. Reconnect and try again.");
        }
        finally
        {
            _loading = false;
        }
    }

    private async void OnSaveProfileClick(object sender, RoutedEventArgs e)
    {
        var name = ProfileNameBox.Text.Trim();
        if (name.Length == 0)
        {
            Ui.ShowStatus(StatusBar, false, "Give the profile a name", "The name is used to identify the saved setup.");
            return;
        }

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not save",
            () => _client.SaveProfileAsync(name, ProfileDescriptionBox.Text.Trim()),
            "Profile saved",
            null,
            async () =>
            {
                ProfileNameBox.Text = string.Empty;
                ProfileDescriptionBox.Text = string.Empty;
                await RefreshAsync();
            });
    }

    private async void OnApplyProfileClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ProfileRow row)
        {
            return;
        }

        Ui.ShowStatus(StatusBar, true, "Applying…", $"Switching the desktop to “{row.Name}”.");

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not apply",
            () => _client.ApplyProfileAsync(row.Id),
            "Profile applied",
            null,
            async () =>
            {
                await RefreshAsync();
                await ((App)Application.Current).ApplyThemeFromSettingsAsync();
            });
    }

    private async void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ProfileRow row)
        {
            return;
        }

        if (!await Ui.ConfirmAsync(
                this,
                $"Delete “{row.Name}”?",
                "The saved setup is removed. Your current desktop stays as it is.",
                "Delete",
                "Keep"))
        {
            return;
        }

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not delete",
            () => _client.DeleteProfileAsync(row.Id),
            "Profile deleted",
            null,
            RefreshAsync);
    }

    private async void OnAddScheduleClick(object sender, RoutedEventArgs e)
    {
        if (ScheduleProfilePicker.SelectedItem is not GrpcCommon.ProfileSummary profile)
        {
            Ui.ShowStatus(StatusBar, false, "Pick a profile first", "Save a profile, then choose it for the schedule.");
            return;
        }

        var time = ScheduleTime.SelectedTime ?? TimeSpan.FromHours(9);
        var days = Days
            .Where(box => box.IsChecked == true)
            .Select(box => (string)box.Tag)
            .ToList();

        if (days.Count == 0)
        {
            days.Add("daily");
        }

        var entry = new GrpcCommon.ScheduleEntry
        {
            Id = string.Empty,
            ProfileId = profile.Id,
            Time = time.ToString(@"hh\:mm"),
            Days = days.Contains("daily") ? "daily" : string.Join(",", days),
            Enabled = true
        };

        var entries = _schedule
            .Select(row => new GrpcCommon.ScheduleEntry
            {
                Id = row.Id,
                ProfileId = row.ProfileId,
                Time = row.Time,
                Days = row.Days,
                Enabled = row.Enabled
            })
            .Append(entry)
            .ToList();

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not update",
            () => _client.UpdateScheduleAsync(entries),
            "Schedule updated",
            null,
            RefreshAsync);
    }

    private async void OnRemoveScheduleClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ScheduleRow row)
        {
            return;
        }

        var entries = _schedule
            .Where(item => item.Id != row.Id)
            .Select(item => new GrpcCommon.ScheduleEntry
            {
                Id = item.Id,
                ProfileId = item.ProfileId,
                Time = item.Time,
                Days = item.Days,
                Enabled = item.Enabled
            })
            .ToList();

        await Ui.RunCoreAsync(
            StatusBar,
            "Could not update",
            () => _client.UpdateScheduleAsync(entries),
            "Schedule updated",
            null,
            RefreshAsync);
    }

    private static string FormatDays(string days)
    {
        if (string.IsNullOrWhiteSpace(days) ||
            days.Equals("daily", StringComparison.OrdinalIgnoreCase))
        {
            return "Every day";
        }

        string[] names = { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" };
        var parts = days
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(token => int.TryParse(token, out var index) && index >= 0 && index < 7 ? names[index] : null)
            .Where(name => name != null);
        return string.Join(" · ", parts);
    }
}

public sealed class ProfileRow
{
    public ProfileRow(GrpcCommon.ProfileSummary profile)
    {
        Id = profile.Id;
        Name = profile.Name;
        Description = profile.Description;
        ActiveVisibility = profile.IsActive ? Visibility.Visible : Visibility.Collapsed;
        DescriptionVisibility = string.IsNullOrWhiteSpace(profile.Description)
            ? Visibility.Collapsed
            : Visibility.Visible;

        var updated = DateTimeOffset.TryParse(profile.UpdatedAt, out var when)
            ? when.LocalDateTime.ToString("g")
            : "recently";
        Meta = $"{profile.WallpaperCount} wallpaper{(profile.WallpaperCount == 1 ? string.Empty : "s")} · " +
               $"{profile.WidgetCount} widget{(profile.WidgetCount == 1 ? string.Empty : "s")} · " +
               $"{profile.TaskbarMode} taskbar · saved {updated}";
    }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public string Meta { get; }
    public Visibility ActiveVisibility { get; }
    public Visibility DescriptionVisibility { get; }
}

public sealed class ScheduleRow
{
    public string Id { get; init; } = string.Empty;
    public string ProfileId { get; init; } = string.Empty;
    public string Time { get; init; } = string.Empty;
    public string Days { get; init; } = "daily";
    public bool Enabled { get; init; } = true;
    public string TimeLabel { get; init; } = string.Empty;
    public string ProfileName { get; init; } = string.Empty;
    public string DaysLabel { get; init; } = string.Empty;
}
