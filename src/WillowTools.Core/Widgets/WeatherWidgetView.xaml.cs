using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;

namespace WillowTools.Core.Widgets;

public partial class WeatherWidgetView : System.Windows.Controls.UserControl, IDisposable
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    private readonly DispatcherTimer _timer;
    private readonly string _city;
    private bool _isLoading;
    private bool _disposed;

    public WeatherWidgetView(IReadOnlyDictionary<string, string> config)
    {
        InitializeComponent();

        _city = config.TryGetValue("city", out var city) && !string.IsNullOrWhiteSpace(city)
            ? city
            : "London";

        CityText.Text = _city.ToUpperInvariant();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(15) };
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();

        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_isLoading || _disposed)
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

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
    }
}
