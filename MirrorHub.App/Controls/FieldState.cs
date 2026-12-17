using System.Windows;
using System.Windows.Controls;

namespace MirrorHub.App.Controls;

/// <summary>
/// Marks an input as being in error, so the style can draw it and a screen
/// reader can announce it.
///
/// MirrorHub validates imperatively — a Connect click calls a parser — rather
/// than through binding validation rules, so there is no
/// <c>Validation.HasError</c> to hang a trigger off. This is the equivalent:
/// one attached flag, set by the dialog, read by the TextBox style.
/// </summary>
public static class FieldState
{
    /// <summary>True while the field's current contents are not acceptable.</summary>
    public static readonly DependencyProperty HasErrorProperty =
        DependencyProperty.RegisterAttached(
            "HasError", typeof(bool), typeof(FieldState),
            new PropertyMetadata(false, OnHasErrorChanged));

    public static void SetHasError(DependencyObject o, bool value) =>
        o.SetValue(HasErrorProperty, value);

    public static bool GetHasError(DependencyObject o) =>
        (bool)o.GetValue(HasErrorProperty);

    /// <summary>
    /// The message shown under the field. Kept here rather than in the view's
    /// code-behind so the announcement and the visible text cannot drift.
    /// </summary>
    public static readonly DependencyProperty ErrorProperty =
        DependencyProperty.RegisterAttached(
            "Error", typeof(string), typeof(FieldState),
            new PropertyMetadata(null, OnErrorChanged));

    public static void SetError(DependencyObject o, string? value) =>
        o.SetValue(ErrorProperty, value);

    public static string? GetError(DependencyObject o) =>
        (string?)o.GetValue(ErrorProperty);

    /// <summary>
    /// Setting the message is enough: the flag follows it. Two properties that
    /// can disagree is a bug waiting to happen, so only one of them is the
    /// input.
    /// </summary>
    private static void OnErrorChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        var message = e.NewValue as string;
        SetHasError(o, !string.IsNullOrWhiteSpace(message));

        if (o is FrameworkElement fe)
        {
            // A red border is a colour-only cue. The message is what a screen
            // reader has to reach, so it rides along on the element itself.
            System.Windows.Automation.AutomationProperties.SetHelpText(fe, message ?? string.Empty);
        }
    }

    private static void OnHasErrorChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is Control c)
            System.Windows.Automation.AutomationProperties.SetItemStatus(
                c, (bool)e.NewValue ? "invalid" : string.Empty);
    }

    /// <summary>Clears the error, typically as soon as the user edits the field.</summary>
    public static void Clear(DependencyObject o) => SetError(o, null);
}
