using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MirrorHub.Core.Models;

namespace MirrorHub.App.Controls;

/// <summary>
/// A device status drawn as shape + colour + word.
///
/// Replaces the bare coloured <c>Ellipse</c> the device list and the wizard
/// used, which communicated by hue alone: indistinguishable in greyscale, on a
/// monochrome printout, under Windows High Contrast, and to roughly one man in
/// twelve.
///
/// The shape is vector geometry rather than an icon-font glyph on purpose. A
/// missing codepoint renders as a box, and the shape is the cue that has to
/// survive everything else being stripped away.
/// </summary>
public partial class StatusIndicator : UserControl
{
    public StatusIndicator()
    {
        InitializeComponent();
        Refresh();
    }

    public static readonly DependencyProperty StatusProperty =
        DependencyProperty.Register(
            nameof(Status), typeof(DeviceStatus), typeof(StatusIndicator),
            new FrameworkPropertyMetadata(DeviceStatus.Detecting, OnAnyChanged));

    public DeviceStatus Status
    {
        get => (DeviceStatus)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    /// <summary>
    /// Whether the word is rendered beside the shape. Off only where the word
    /// is already adjacent in the layout — never because space is tight.
    /// </summary>
    public static readonly DependencyProperty ShowWordProperty =
        DependencyProperty.Register(
            nameof(ShowWord), typeof(bool), typeof(StatusIndicator),
            new FrameworkPropertyMetadata(true, OnAnyChanged));

    public bool ShowWord
    {
        get => (bool)GetValue(ShowWordProperty);
        set => SetValue(ShowWordProperty, value);
    }

    /// <summary>Extra detail appended to the word, such as a recording timer.</summary>
    public static readonly DependencyProperty DetailProperty =
        DependencyProperty.Register(
            nameof(Detail), typeof(string), typeof(StatusIndicator),
            new FrameworkPropertyMetadata(null, OnAnyChanged));

    public string? Detail
    {
        get => (string?)GetValue(DetailProperty);
        set => SetValue(DetailProperty, value);
    }

    /// <summary>The vector shape currently drawn. Exposed so it can be asserted on.</summary>
    public Geometry? ShapeGeometry => ShapePath?.Data;

    /// <summary>The label, with any detail appended.</summary>
    public string Word => WordText?.Text ?? string.Empty;

    private static void OnAnyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((StatusIndicator)d).Refresh();

    private void Refresh()
    {
        // Set by InitializeComponent; a property change can arrive first when
        // the values come from XAML attributes.
        if (ShapePath is null || WordText is null) return;

        var status = Status;

        var word = status.Word();
        if (!string.IsNullOrWhiteSpace(Detail)) word = $"{word} {Detail}";
        WordText.Text = word;
        WordText.Visibility = ShowWord ? Visibility.Visible : Visibility.Collapsed;

        ShapePath.Data = TryFindResource("StatusShape" + status.Shape()) as Geometry;

        // SetResourceReference rather than a fetched brush, so the colour
        // follows a live theme switch like everything else does.
        ShapePath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, BrushKeyFor(status.Severity()));
        WordText.SetResourceReference(TextBlock.ForegroundProperty, BrushKeyFor(status.Severity()));
        SetResourceReference(ForegroundProperty, BrushKeyFor(status.Severity()));

        // The accessible name is the sentence, not the enum. A screen reader
        // announcing "Warning" tells nobody what to do.
        AutomationProperties.SetName(this, status.Explain());
        ToolTip = status.Explain();
    }

    private static string BrushKeyFor(StatusSeverity severity) => severity switch
    {
        StatusSeverity.Success => "StatusSuccessIndicator",
        StatusSeverity.Warning => "StatusWarningIndicator",
        StatusSeverity.Danger => "StatusDangerIndicator",
        StatusSeverity.Info => "StatusInfoIndicator",
        _ => "TextDisabled",
    };
}
