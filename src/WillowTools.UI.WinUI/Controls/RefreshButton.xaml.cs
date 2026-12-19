using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace WillowTools.UI.WinUI.Controls;

/// <summary>
/// Shared refresh button and choreography used by every section that reloads a
/// card grid. The page supplies its content root, the card host and a reload
/// delegate; this control handles the spin, the whole-page fade, the scroll
/// reset, the reload and the staggered card reveal. Update the animation here
/// once and every section picks it up automatically.
/// </summary>
public sealed partial class RefreshButton : UserControl
{
    private const int FadeOutMs = 360;
    private const int FadeInMs = 240;
    private const int CardRevealMs = 380;
    private const int CardStaggerMs = 55;
    private const double CardSlidePixels = 16;
    // Cap total stagger to 600ms (≈11 cards at 55ms) to avoid long animation chains
    private const int MaxStaggerMs = 600;
    private const int MaxRevealCards = 12;

    private readonly List<Storyboard> _revealStoryboards = new();
    private readonly List<(FrameworkElement Container, TranslateTransform Translate)> _revealTargets = new();
    private Storyboard? _spinStoryboard;
    private FrameworkElement? _surface;
    private bool _running;
    private bool _cancelled;

    public RefreshButton()
    {
        InitializeComponent();
        Unloaded += OnUnloaded;
    }

    /// <summary>Raised when the button is pressed.</summary>
    public event RoutedEventHandler? Click;

    /// <summary>True while a refresh is in progress.</summary>
    public bool IsRefreshing => _running;

    /// <summary>
    /// Refreshes the whole page the way a browser reload does: the complete
    /// page surface fades away, the scroll position returns to the top, the
    /// page's data reloads, and the page fades back in with its visible cards
    /// appearing one by one. The reload itself has no artificial time budget.
    /// </summary>
    /// <param name="pageSurface">The page content root to fade (entire page).</param>
    /// <param name="cardsHost">The items host whose visible cards should stagger in.</param>
    /// <param name="reload">The page's reload delegate.</param>
    public async Task RunAsync(FrameworkElement pageSurface, ItemsControl cardsHost, Func<Task> reload)
    {
        if (_running || reload is null)
        {
            return;
        }

        _running = true;
        _cancelled = false;
        _surface = pageSurface;
        InnerButton.IsEnabled = false;
        pageSurface.IsHitTestVisible = false;
        StartSpin();

        try
        {
            CancelRevealAnimations();

            // Whole page fades out, like a browser document being replaced.
            await FadeAsync(pageSurface, 0.0, FadeOutMs, EasingMode.EaseInOut);
            if (_cancelled)
            {
                return;
            }

            // Move to the top while the page is invisible so there is no visible jump.
            ResetScroll(cardsHost);

            await reload();
            if (_cancelled)
            {
                return;
            }

            ResetScroll(cardsHost);
            pageSurface.UpdateLayout();
            var containers = await CollectContainersAsync(pageSurface, cardsHost);

            // Hide the cards before the page becomes visible again so no card flashes in unanimated.
            foreach (var container in containers)
            {
                var translate = new TranslateTransform { Y = CardSlidePixels };
                container.RenderTransform = translate;
                container.Opacity = 0;
                _revealTargets.Add((container, translate));
            }

            // Bring the page frame back first, then let the cards populate it.
            await FadeAsync(pageSurface, 1.0, FadeInMs, EasingMode.EaseOut);
            if (_cancelled || containers.Count == 0)
            {
                return;
            }

            await RevealCardsAsync(containers);
        }
        finally
        {
            CancelRevealAnimations();
            if (_surface != null)
            {
                _surface.Opacity = 1.0;
                _surface.IsHitTestVisible = true;
            }

            StopSpin();
            InnerButton.IsEnabled = true;
            _surface = null;
            _running = false;
        }
    }

    /// <summary>
    /// Refreshes a page surface that is also the card host. Convenience overload
    /// for sections whose items control fills the whole refreshable area.
    /// </summary>
    public Task RunAsync(ItemsControl surface, Func<Task> reload)
    {
        return RunAsync(surface, surface, reload);
    }

    /// <summary>
    /// Stops any running refresh animation and restores the page. Called
    /// automatically when the hosting page unloads.
    /// </summary>
    public void Cancel()
    {
        _cancelled = true;
        CancelRevealAnimations();

        if (_surface != null)
        {
            _surface.Opacity = 1.0;
            _surface.IsHitTestVisible = true;
        }

        StopSpin();
        InnerButton.IsEnabled = true;
    }

    private void OnInnerButtonClick(object sender, RoutedEventArgs e)
    {
        Click?.Invoke(this, e);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Cancel();
    }

    private static async Task FadeAsync(FrameworkElement surface, double toOpacity, int durationMs, EasingMode easing)
    {
        var completion = new TaskCompletionSource<bool>();
        var animation = new DoubleAnimation
        {
            From = surface.Opacity,
            To = toOpacity,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            EasingFunction = new SineEase { EasingMode = easing }
        };

        Storyboard.SetTarget(animation, surface);
        Storyboard.SetTargetProperty(animation, "Opacity");

        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) => completion.TrySetResult(true);
        storyboard.Begin();

        await Task.WhenAny(completion.Task, Task.Delay(durationMs + 250));
        storyboard.Stop();
        surface.Opacity = toOpacity;
    }

    private async Task RevealCardsAsync(List<FrameworkElement> containers)
    {
        if (containers.Count == 0)
        {
            return;
        }

        var completion = new TaskCompletionSource<bool>();
        var pending = 0;

        // Cap the number of animated cards and total stagger duration
        var revealCount = Math.Min(containers.Count, MaxRevealCards);
        var totalMs = CardRevealMs + CardStaggerMs * (revealCount - 1);
        if (totalMs > MaxStaggerMs)
        {
            totalMs = MaxStaggerMs;
        }

        // Single shared storyboard for all cards
        var storyboard = new Storyboard();

        for (var i = 0; i < revealCount; i++)
        {
            var container = containers[i];
            var translate = _revealTargets[i].Translate;
            var maxDelay = Math.Max(0, totalMs - CardRevealMs);
            var stagger = revealCount > 1
                ? Math.Min(CardStaggerMs, maxDelay / (revealCount - 1.0))
                : 0;
            var delay = TimeSpan.FromMilliseconds(i * stagger);
            var duration = new Duration(TimeSpan.FromMilliseconds(CardRevealMs));
            var easing = new SineEase { EasingMode = EasingMode.EaseOut };

            var fadeIn = new DoubleAnimation
            {
                From = 0,
                To = 1,
                BeginTime = delay,
                Duration = duration,
                EasingFunction = easing
            };
            Storyboard.SetTarget(fadeIn, container);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");

            var slideUp = new DoubleAnimation
            {
                From = CardSlidePixels,
                To = 0,
                BeginTime = delay,
                Duration = duration,
                EasingFunction = easing
            };
            Storyboard.SetTarget(slideUp, translate);
            Storyboard.SetTargetProperty(slideUp, "Y");

            storyboard.Children.Add(fadeIn);
            storyboard.Children.Add(slideUp);
            pending++;
        }

        storyboard.Completed += (_, _) =>
        {
            storyboard.Stop();
            // Reset all animated containers
            for (var i = 0; i < revealCount; i++)
            {
                var container = containers[i];
                var translate = _revealTargets[i].Translate;
                container.Opacity = 1;
                translate.Y = 0;
            }
            completion.TrySetResult(true);
        };

        _revealStoryboards.Add(storyboard);
        storyboard.Begin();

        await Task.WhenAny(completion.Task, Task.Delay(totalMs + 300));
    }

    private static async Task<List<FrameworkElement>> CollectContainersAsync(
        FrameworkElement pageSurface,
        ItemsControl cardsHost)
    {
        var containers = CollectContainers(cardsHost);
        if (containers.Count > 0)
        {
            return containers;
        }

        // The layout pass has not realized containers yet; let the dispatcher pump once.
        var layoutReady = new TaskCompletionSource<bool>();
        pageSurface.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            pageSurface.UpdateLayout();
            layoutReady.TrySetResult(true);
        });
        await layoutReady.Task;

        return CollectContainers(cardsHost);
    }

    private static List<FrameworkElement> CollectContainers(ItemsControl cardsHost)
    {
        var containers = new List<FrameworkElement>();

        // Prefer iterating realized panel children (recycling-aware) over all indices
        if (cardsHost.ItemsPanelRoot is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is FrameworkElement fe)
                {
                    containers.Add(fe);
                }
            }

            return containers;
        }

        // Fallback for non-panel hosts
        for (var i = 0; i < cardsHost.Items.Count; i++)
        {
            if (cardsHost.ContainerFromIndex(i) is FrameworkElement container)
            {
                containers.Add(container);
            }
        }

        return containers;
    }

    /// <summary>
    /// Finds the ScrollViewer that owns the card list. GridView hosts its own
    /// ScrollViewer in its template; a plain ItemsControl usually sits inside one.
    /// </summary>
    private static ScrollViewer? FindScrollViewer(DependencyObject start)
    {
        var parent = VisualTreeHelper.GetParent(start);
        while (parent != null)
        {
            if (parent is ScrollViewer ancestor)
            {
                return ancestor;
            }

            parent = VisualTreeHelper.GetParent(parent);
        }

        return FindDescendantScrollViewer(start);
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scrollViewer)
            {
                return scrollViewer;
            }

            var nested = FindDescendantScrollViewer(child);
            if (nested != null)
            {
                return nested;
            }
        }

        return null;
    }

    private static void ResetScroll(ItemsControl cardsHost)
    {
        FindScrollViewer(cardsHost)?.ChangeView(null, 0.0, null, disableAnimation: true);
    }

    private void CancelRevealAnimations()
    {
        foreach (var storyboard in _revealStoryboards)
        {
            storyboard.Stop();
        }

        foreach (var (container, translate) in _revealTargets)
        {
            container.Opacity = 1;
            translate.Y = 0;
        }

        _revealStoryboards.Clear();
        _revealTargets.Clear();
    }

    private void StartSpin()
    {
        StopSpin();

        var animation = new DoubleAnimation
        {
            From = 0,
            To = 360,
            Duration = new Duration(TimeSpan.FromMilliseconds(1150)),
            RepeatBehavior = RepeatBehavior.Forever
        };

        Storyboard.SetTarget(animation, RefreshIconRotation);
        Storyboard.SetTargetProperty(animation, "Angle");

        _spinStoryboard = new Storyboard();
        _spinStoryboard.Children.Add(animation);
        _spinStoryboard.Begin();
    }

    private void StopSpin()
    {
        if (_spinStoryboard != null)
        {
            _spinStoryboard.Stop();
            _spinStoryboard = null;
        }

        RefreshIconRotation.Angle = 0;
    }
}
