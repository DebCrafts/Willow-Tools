using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WillowTools.UI.WinUI.Controls;

/// <summary>
/// Shared empty-state block: glyph, title, explanatory copy and an optional
/// action. Pages toggle the control's visibility like any other panel.
/// </summary>
public sealed partial class EmptyState : UserControl
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata("\uE7C3", OnGlyphChanged));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata("Nothing here yet", OnTitleChanged));

    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(
        nameof(Message),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata(string.Empty, OnMessageChanged));

    public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(
        nameof(ActionText),
        typeof(string),
        typeof(EmptyState),
        new PropertyMetadata(string.Empty, OnActionTextChanged));

    public EmptyState()
    {
        InitializeComponent();
    }

    /// <summary>Raised when the optional action button is pressed.</summary>
    public event RoutedEventHandler? ActionClick;

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Message
    {
        get => (string)GetValue(MessageProperty);
        set => SetValue(MessageProperty, value);
    }

    public string ActionText
    {
        get => (string)GetValue(ActionTextProperty);
        set => SetValue(ActionTextProperty, value);
    }

    private static void OnGlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState state)
        {
            state.Icon.Glyph = (string)e.NewValue;
        }
    }

    private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState state)
        {
            state.TitleText.Text = (string)e.NewValue;
        }
    }

    private static void OnMessageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState state)
        {
            state.MessageText.Text = (string)e.NewValue;
        }
    }

    private static void OnActionTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EmptyState state)
        {
            var text = (string)e.NewValue;
            state.ActionButton.Content = text;
            state.ActionButton.Visibility = string.IsNullOrWhiteSpace(text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        ActionClick?.Invoke(this, e);
    }
}
