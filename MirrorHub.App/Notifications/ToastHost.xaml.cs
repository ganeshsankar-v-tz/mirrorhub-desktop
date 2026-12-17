using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MirrorHub.App.Notifications;

// Toast and ToastStack moved to MirrorHub.Core.Notifications so both shells
// share one implementation; the converters and the host stay here because
// they are WPF.
using MirrorHub.Core.Notifications;

/// <summary>
/// Draws the toast stack. All the rules live in <see cref="ToastStack"/>; this
/// only renders them and turns pointer events into pause and resume.
/// </summary>
public partial class ToastHost : UserControl
{
    private readonly DispatcherTimer _tick;

    public ToastHost()
    {
        InitializeComponent();

        Items.ItemsSource = Stack.Visible;
        Stack.Visible.CollectionChanged += (_, _) => UpdateOverflow();

        // Quarter-second granularity: a toast that lingers 250ms past its dwell
        // is imperceptible, and polling any harder would be a timer running
        // forever behind a dozen live video streams.
        _tick = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250),
        };
        _tick.Tick += (_, _) => Stack.Prune(DateTimeOffset.UtcNow);

        Loaded += (_, _) => _tick.Start();
        Unloaded += (_, _) => _tick.Stop();

        UpdateOverflow();
    }

    /// <summary>The stack being rendered. Exposed so the window can post to it.</summary>
    public ToastStack Stack { get; } = new();

    public static readonly DependencyProperty HiddenProperty =
        DependencyProperty.Register(
            nameof(Hidden), typeof(int), typeof(ToastHost), new PropertyMetadata(0));

    /// <summary>How many are held back, mirrored for the overflow row's binding.</summary>
    public int Hidden
    {
        get => (int)GetValue(HiddenProperty);
        private set => SetValue(HiddenProperty, value);
    }

    /// <summary>Posts a notification. Safe to call from any thread.</summary>
    public void Show(Toast toast)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Show(toast));
            return;
        }

        Stack.Show(toast, DateTimeOffset.UtcNow);
    }

    public void DismissAll() => Stack.DismissAll();

    private void UpdateOverflow()
    {
        Hidden = Stack.Hidden;
        OverflowText.Text = Hidden == 1
            ? "1 more notification"
            : $"{Hidden} more notifications";
    }

    /* ----------------------------------------------------------- events -- */

    private static ToastEntry? EntryOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as ToastEntry;

    /// <summary>
    /// Hovering holds the toast. Someone reading a notification is the one
    /// person who definitely does not want it to vanish.
    /// </summary>
    private void OnToastMouseEnter(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) Stack.Pause(entry);
    }

    private void OnToastMouseLeave(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) Stack.Resume(entry, DateTimeOffset.UtcNow);
    }

    private void OnToastAction(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;

        // The toast goes as soon as the action is taken: leaving it up implies
        // there is still something to do.
        Stack.Dismiss(entry);
        entry.Toast.OnAction?.Invoke();
    }

    private void OnDismiss(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) Stack.Dismiss(entry);
    }
}
