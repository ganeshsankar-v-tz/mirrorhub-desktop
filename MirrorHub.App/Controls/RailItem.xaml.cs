using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MirrorHub.App.Controls;

/// <summary>
/// One item on the app rail: a destination, or a utility like Settings.
///
/// The rail answers "where am I", so its items are app-scope only. A control
/// that acts on the fleet, the workspace or a single device belongs in the
/// zone that owns that scope, not here.
/// </summary>
public partial class RailItem : UserControl
{
    public RailItem()
    {
        InitializeComponent();
        Refresh();
    }

    /// <summary>The icon-font glyph drawn in the 40px hit target.</summary>
    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(
            nameof(Glyph), typeof(string), typeof(RailItem),
            new PropertyMetadata(null, OnAnyChanged));

    public string? Glyph
    {
        get => (string?)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    /// <summary>
    /// What the item is. Not drawn — the rail is too narrow — but it is the
    /// tooltip and the accessible name, so an icon-only control is never
    /// nameless.
    /// </summary>
    public static readonly DependencyProperty LabelProperty =
        DependencyProperty.Register(
            nameof(Label), typeof(string), typeof(RailItem),
            new PropertyMetadata(null, OnAnyChanged));

    public string? Label
    {
        get => (string?)GetValue(LabelProperty);
        set => SetValue(LabelProperty, value);
    }

    /// <summary>The command whose gesture the tooltip shows. Optional.</summary>
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.Register(
            nameof(Command), typeof(ICommand), typeof(RailItem),
            new PropertyMetadata(null, OnAnyChanged));

    public ICommand? Command
    {
        get => (ICommand?)GetValue(CommandProperty);
        set => SetValue(CommandProperty, value);
    }

    /// <summary>The current destination. Drawn as a bar and a fill, never colour alone.</summary>
    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.Register(
            nameof(IsSelected), typeof(bool), typeof(RailItem),
            new PropertyMetadata(false, OnAnyChanged));

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <summary>Something is waiting here. The tooltip says what.</summary>
    public static readonly DependencyProperty HasBadgeProperty =
        DependencyProperty.Register(
            nameof(HasBadge), typeof(bool), typeof(RailItem),
            new PropertyMetadata(false, OnAnyChanged));

    public bool HasBadge
    {
        get => (bool)GetValue(HasBadgeProperty);
        set => SetValue(HasBadgeProperty, value);
    }

    public event RoutedEventHandler? Click;

    private static void OnAnyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((RailItem)d).Refresh();

    private void Refresh()
    {
        if (Hit is null) return;

        Hit.Content = Glyph;

        // Hint gives it the tooltip, the accessible name and the accelerator,
        // with the keycap read off the command rather than written beside it.
        Controls.Hint.SetText(Hit, Label);
        Controls.Hint.SetCommand(Hit, Command);

        SelectionBar.Visibility = IsSelected ? Visibility.Visible : Visibility.Collapsed;

        // Ghost's rest state is transparent, so there is no role to reference
        // for it — the palette has ActionGhostHover/Active/Text and nothing for
        // rest, deliberately.
        if (IsSelected)
            Hit.SetResourceReference(BackgroundProperty, "SurfaceSelected");
        else
            Hit.Background = System.Windows.Media.Brushes.Transparent;

        Hit.SetResourceReference(
            ForegroundProperty, IsSelected ? "TextPrimary" : "ActionGhostText");

        Badge.Visibility = HasBadge ? Visibility.Visible : Visibility.Collapsed;

        System.Windows.Automation.AutomationProperties.SetName(this, Label ?? string.Empty);
    }

    private void OnClick(object sender, RoutedEventArgs e) => Click?.Invoke(this, e);
}
