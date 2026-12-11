using Microsoft.UI.Xaml;
using Microsoft.Extensions.Logging;

namespace WillowTools.UI.WinUI;

/// <summary>
/// An empty window that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly ILogger<MainWindow> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    public MainWindow(ILogger<MainWindow> logger)
    {
        _logger = logger;
        this.InitializeComponent();
        _logger.LogInformation("MainWindow initialized");
    }
}