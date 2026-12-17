using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace MirrorHub.App.Controls;

/// <summary>
/// Builds a control's tooltip from an action and, where there is one, the
/// command that owns its shortcut.
///
/// The keycap is read off the command rather than written beside it. A tooltip
/// here once advertised Ctrl+Shift+R for the Recording Gallery, which is Record
/// All — pressing what the interface said started a recording. That is only
/// possible while the shortcut shown and the shortcut bound are two separate
/// strings.
///
/// It also sets the accessible name, because these are icon-only controls and a
/// screen reader has nothing else to announce.
/// </summary>
public static class Hint
{
    /// <summary>What the control does, as a verb phrase. "Refresh device list".</summary>
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(Hint),
            new PropertyMetadata(null, OnChanged));

    public static void SetText(DependencyObject o, string? v) => o.SetValue(TextProperty, v);
    public static string? GetText(DependencyObject o) => (string?)o.GetValue(TextProperty);

    /// <summary>
    /// The command whose gesture is shown. Optional: plenty of controls have no
    /// shortcut, and a tooltip must not invent one.
    /// </summary>
    public static readonly DependencyProperty CommandProperty =
        DependencyProperty.RegisterAttached(
            "Command", typeof(ICommand), typeof(Hint),
            new PropertyMetadata(null, OnChanged));

    public static void SetCommand(DependencyObject o, ICommand? v) => o.SetValue(CommandProperty, v);
    public static ICommand? GetCommand(DependencyObject o) => (ICommand?)o.GetValue(CommandProperty);

    /// <summary>
    /// A gesture that is genuinely bound but not through a command — the window
    /// handles it directly. Use sparingly; a command is better.
    /// </summary>
    public static readonly DependencyProperty GestureProperty =
        DependencyProperty.RegisterAttached(
            "Gesture", typeof(string), typeof(Hint),
            new PropertyMetadata(null, OnChanged));

    public static void SetGesture(DependencyObject o, string? v) => o.SetValue(GestureProperty, v);
    public static string? GetGesture(DependencyObject o) => (string?)o.GetValue(GestureProperty);

    private static void OnChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not FrameworkElement element) return;

        var text = GetText(element);
        if (string.IsNullOrWhiteSpace(text))
        {
            element.ToolTip = null;
            return;
        }

        // The command wins: it is the binding that actually fires.
        var gesture = GestureText.Primary(GetCommand(element)) ?? GetGesture(element);

        element.ToolTip = Build(text!, gesture);
        AutomationProperties.SetName(element, text!);

        if (!string.IsNullOrWhiteSpace(gesture))
            AutomationProperties.SetAcceleratorKey(element, gesture);
    }

    private static object Build(string text, string? gesture)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };

        row.Children.Add(new TextBlock
        {
            Text = text,
            VerticalAlignment = VerticalAlignment.Center,
        });

        if (string.IsNullOrWhiteSpace(gesture)) return row;

        var cap = new TextBlock { Text = gesture };
        if (Application.Current?.TryFindResource("KbdText") is Style capStyle)
            cap.Style = capStyle;

        var border = new Border
        {
            Child = cap,
            Margin = new Thickness(10, 0, 0, 0),
        };
        if (Application.Current?.TryFindResource("Kbd") is Style borderStyle)
            border.Style = borderStyle;

        row.Children.Add(border);
        return row;
    }
}
