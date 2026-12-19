using System.Net.Http;
using System.Text.Json;

namespace WillowTools.Core.Widgets;

public partial class WeatherWidgetView : TimedWidgetView
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly string _city;
    private bool _isLoading;

    public WeatherWidgetView(IReadOnlyDictionary<string, string> config)
    {
        InitializeComponent();

        _city = config.TryGetValue("city", out var city) && !string.IsNullOrWhiteSpace(city)
            ? city
            : "London";

        CityText.Text = _city.ToUpperInvariant();

        StartTimer(TimeSpan.FromMinutes(15), updateImmediately: false);

        Loaded += async (_, _) => await RefreshAsync();
    }

    protected override Task UpdateAsync() => RefreshAsync();

    private async Task RefreshAsync()
    {
        if (_isLoading || IsDisposed)
        {
            return;
        }

        _isLoading = true;
        StatusText.Text = "updating";
        try
        {
            var url = $"https://wttr.in/{Uri.EscapeDataString(_city)}?format=j1";
            using var response = await Http.GetAsync(url);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);

            var current = document.RootElement.GetProperty("current_condition")[0];
            var temp = current.GetProperty("temp_C").GetString() ?? "--";
            var feels = current.GetProperty("FeelsLikeC").GetString() ?? "--";
            var humidity = current.GetProperty("humidity").GetString() ?? "--";
            var wind = current.GetProperty("windspeedKmph").GetString() ?? "--";
            var description = current.GetProperty("weatherDesc")[0].GetProperty("value").GetString() ?? "Unknown";
            var code = current.GetProperty("weatherCode").GetString() ?? "113";

            TempText.Text = $"{temp}°";
            ConditionText.Text = description;
            DetailText.Text = $"Feels like {feels}°   •   Humidity {humidity}%   •   Wind {wind} km/h";
            SymbolText.Text = GetGlyph(code);
            StatusText.Text = "live";
        }
        catch
        {
            StatusText.Text = "offline";
            if (string.IsNullOrEmpty(TempText.Text) || TempText.Text == "--°")
            {
                ConditionText.Text = "Weather is unavailable right now.";
                DetailText.Text = "Willow will retry automatically.";
            }
        }
        finally
        {
            _isLoading = false;
        }
    }

    private static string GetGlyph(string code)
    {
        return code switch
        {
            "113" => "☀",
            "116" => "⛅",
            "119" or "122" => "☁",
            "143" or "248" or "260" => "🌫",
            "176" or "263" or "266" or "293" or "296" => "🌦",
            "299" or "302" or "305" or "308" or "356" or "359" => "🌧",
            "200" or "386" or "389" or "392" or "395" => "⛈",
            "179" or "182" or "185" or "227" or "230" or "320" or "323" or "326" or "329" or "332" or "335" or "338" or "368" or "371" => "❄",
            _ => "◐"
        };
    }
}
