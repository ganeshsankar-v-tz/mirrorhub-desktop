using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MirrorHub.App.Controls;

/// <summary>Which of the three a state block is showing.</summary>
public enum BlockKind
{
    /// <summary>There is nothing here yet, and that is normal.</summary>
    Empty,

    /// <summary>Working. The only kind that spins.</summary>
    Loading,

    /// <summary>It failed, and there is something to say about it.</summary>
    Problem,
}

/// <summary>
/// The place where a list would be, when the list is empty, loading, or broken.
///
/// Every one of these had been written by hand where it was needed, so they
/// disagreed about everything — and two lists had none at all and simply drew
/// nothing, which reads as a rendering fault rather than as an answer.
/// </summary>
public partial class StateBlock : UserControl
{
    public StateBlock()
    {
        InitializeComponent();
        Refresh();
    }

    /// <summary>Raised when the action is pressed.</summary>
    public event RoutedEventHandler? ActionInvoked;

    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(nameof(Kind), typeof(BlockKind), typeof(StateBlock),
            new PropertyMetadata(BlockKind.Empty, OnAnyChanged));

    public BlockKind Kind
    {
        get => (BlockKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>What is absent, in the user's terms. Not "0 items".</summary>
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(StateBlock),
            new PropertyMetadata(string.Empty, OnAnyChanged));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// <summary>Why, or what to do about it.</summary>
    public static readonly DependencyProperty BodyProperty =
        DependencyProperty.Register(nameof(Body), typeof(string), typeof(StateBlock),
            new PropertyMetadata(string.Empty, OnAnyChanged));

    public string Body
    {
        get => (string)GetValue(BodyProperty);
        set => SetValue(BodyProperty, value);
    }

    /// <summary>The way forward. Empty when there genuinely is not one.</summary>
    public static readonly DependencyProperty ActionLabelProperty =
        DependencyProperty.Register(nameof(ActionLabel), typeof(string), typeof(StateBlock),
            new PropertyMetadata(string.Empty, OnAnyChanged));

    public string ActionLabel
    {
        get => (string)GetValue(ActionLabelProperty);
        set => SetValue(ActionLabelProperty, value);
    }

    private static void OnAnyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StateBlock)d).Refresh();

    private void Refresh()
    {
        if (TitleText is null) return;

        TitleText.Text = Title;

        BodyText.Text = Body;
        BodyText.Visibility = string.IsNullOrWhiteSpace(Body)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ActionButton.Content = ActionLabel;
        ActionButton.Visibility = string.IsNullOrWhiteSpace(ActionLabel)
            ? Visibility.Collapsed
            : Visibility.Visible;

        // Named explicitly rather than relying on Content happening to be a
        // string. It is one today; a future icon beside the label would make
        // it a panel and the name would vanish without anything failing.
        AutomationProperties.SetName(ActionButton, ActionLabel);

        var (glyph, brush) = Kind switch
        {
            BlockKind.Loading => ("IconSync", "TextTertiary"),
            BlockKind.Problem => ("IconWarning", "StatusWarningFg"),
            _ => ("IconPhone", "TextTertiary"),
        };

        Glyph.Text = (string)FindResource(glyph);
        Glyph.Foreground = (Brush)FindResource(brush);

        // Only Loading spins. A spinner on an empty list is a promise that
        // something is about to arrive.
        if (Kind == BlockKind.Loading) StartSpin(); else StopSpin();

        // Read as one thing, in the order it is shown.
        //
        // Joined with a full stop only where there is not one already: a title
        // ends without punctuation and a body usually ends with it, so a plain
        // ". " join produces "…were mirrored.. Save current workspace", which
        // a screen reader reads as a stutter.
        AutomationProperties.SetName(this, Announcement(Title, Body, ActionLabel));
    }

    /// <summary>
    /// Joins the parts into one spoken sentence, adding a full stop only where
    /// there is not one already.
    /// </summary>
    internal static string Announcement(params string?[] parts)
    {
        var text = new System.Text.StringBuilder();

        foreach (var part in parts)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;

            var piece = part.Trim();

            if (text.Length > 0)
            {
                if (!".!?:".Contains(text[^1])) text.Append('.');
                text.Append(' ');
            }

            text.Append(piece);
        }

        return text.ToString();
    }

    private void StartSpin()
    {
        Glyph.RenderTransformOrigin = new Point(0.5, 0.5);
        Motion.Spin(Spin);
    }

    private void StopSpin() => Motion.StopSpin(Spin);

    private void OnAction(object sender, RoutedEventArgs e) => ActionInvoked?.Invoke(this, e);
}
