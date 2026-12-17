using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MirrorHub.Core.Settings;

namespace MirrorHub.App.Controls;

/// <summary>
/// A theme, shown rather than named.
///
/// The picker was a dropdown reading "Nordic Slate (Developer Dark)", which
/// tells you nothing about what you are about to do to your screen — so
/// choosing meant applying all four and comparing from memory. The card paints
/// a miniature of the real layout from that theme's own palette, while the
/// window is still wearing the current one.
/// </summary>
public partial class ThemeCard : UserControl
{
    public ThemeCard()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        GotKeyboardFocus += (_, _) => Refresh();
        LostKeyboardFocus += (_, _) => Refresh();
    }

    /// <summary>Raised when the user picks this theme.</summary>
    public event Action<AppTheme>? Picked;

    /// <summary>
    /// Raised when an arrow key asks to move to the card before or after this
    /// one. The card does not know where its siblings are; its parent does.
    /// </summary>
    public event Action<ThemeCard, int>? Navigate;

    public static readonly DependencyProperty ChoiceProperty =
        DependencyProperty.Register(
            nameof(Choice), typeof(ThemeChoice), typeof(ThemeCard),
            new PropertyMetadata(default(ThemeChoice), OnAnyChanged));

    public ThemeChoice Choice
    {
        get => (ThemeChoice)GetValue(ChoiceProperty);
        set => SetValue(ChoiceProperty, value);
    }

    public static readonly DependencyProperty IsSelectedProperty =
        DependencyProperty.Register(
            nameof(IsSelected), typeof(bool), typeof(ThemeCard),
            new PropertyMetadata(false, OnAnyChanged));

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <summary>
    /// Whether Windows is currently light, for the "Match Windows" card.
    /// Passed in rather than read here, so the card has no opinion about where
    /// that fact comes from.
    /// </summary>
    public static readonly DependencyProperty SystemIsLightProperty =
        DependencyProperty.Register(
            nameof(SystemIsLight), typeof(bool), typeof(ThemeCard),
            new PropertyMetadata(false, OnAnyChanged));

    public bool SystemIsLight
    {
        get => (bool)GetValue(SystemIsLightProperty);
        set => SetValue(SystemIsLightProperty, value);
    }

    private static void OnAnyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ThemeCard)d).Refresh();

    private void Refresh()
    {
        if (NameText is null) return;

        NameText.Text = Choice.Name;
        DescriptionText.Text = Choice.Description;

        Paint(Palettes.Resolve(Choice.Theme, SystemIsLight));

        Tick.Visibility = IsSelected ? Visibility.Visible : Visibility.Collapsed;

        Outer.SetResourceReference(
            Border.BorderBrushProperty,
            IsSelected ? "BorderFocus"
            : IsKeyboardFocusWithin ? "BorderStrong"
            : "BorderSubtle");

        // The whole card is one control to a screen reader, and the state has
        // to be a word: a ring and a tick are not readable.
        AutomationProperties.SetName(
            this,
            IsSelected
                ? $"{Choice.Name} theme, selected. {Choice.Description}"
                : $"{Choice.Name} theme. {Choice.Description}");
    }

    /// <summary>
    /// Paints the thumbnail from a palette that is not the active one.
    ///
    /// Read by key rather than bound, because binding would resolve against
    /// the application's current theme — which would make every card look
    /// identical and exactly as useless as the dropdown.
    /// </summary>
    private void Paint(AppTheme resolved)
    {
        ResourceDictionary palette;
        try
        {
            palette = Palettes.Load(resolved);
        }
        catch
        {
            // A missing palette is a build problem, not a reason for the
            // settings dialog to fail to open.
            return;
        }

        Brush? Get(string key) => palette[key] as Brush;

        MiniRail.Background = Get("SurfacePanel");
        MiniPanel.Background = Get("SurfaceCanvas");
        MiniStage.Background = Get("SurfaceCanvas");

        MiniRow1.Background = Get("SurfaceSelected");
        MiniRow2.Background = Get("SurfaceRaised");
        MiniRow3.Background = Get("SurfaceRaised");

        // The device video is invariant in the real window, so it is invariant
        // here: a theme does not change what a phone screen looks like, and a
        // preview implying otherwise would be lying about the main thing.
        MiniTile.Background = Get("InvariantVideoBackdrop");

        MiniButton.Background = Get("ActionPrimaryRest");
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        Focus();
        Picked?.Invoke(Choice.Theme);
    }

    /// <summary>
    /// Space and Enter pick; the arrows move between cards.
    ///
    /// Five themes are one choice, not five separate controls, so they are one
    /// tab stop and the arrows move within it — the same shape as a radio
    /// group, which is what this is. Tabbing through five previews to reach
    /// the next setting is five presses of nothing happening.
    /// </summary>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space or Key.Enter:
                Picked?.Invoke(Choice.Theme);
                break;

            // Not MoveFocus: that walks the tab order, and the unselected
            // cards are deliberately not in it. The parent knows the order
            // they are actually in.
            case Key.Left or Key.Up:
                Navigate?.Invoke(this, -1);
                break;

            case Key.Right or Key.Down:
                Navigate?.Invoke(this, 1);
                break;

            default:
                return;
        }

        e.Handled = true;
    }
}
