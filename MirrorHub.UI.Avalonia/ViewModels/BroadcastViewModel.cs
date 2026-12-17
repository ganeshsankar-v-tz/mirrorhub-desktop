using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Models;
using MirrorHub.Streaming.Control;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// Type once, send to several devices.
/// </summary>
/// <remarks>
/// <para>
/// Reuses <see cref="BroadcastTargets"/> and <see cref="StatusLabels"/> from
/// Core, which the WPF build also uses. Typing into every phone at once is the
/// least reversible thing the app does, and the rules around it — the target
/// set is visible, a device you deselected stays deselected across a refresh,
/// every result is reported per device — were worked out once and should not
/// be worked out again differently here.
/// </para>
/// <para>
/// Over the control socket this is now genuinely simultaneous: each device
/// gets the same bytes on a connection that is already open, rather than a
/// serialised queue of <c>adb shell</c> invocations.
/// </para>
/// </remarks>
public sealed partial class BroadcastViewModel : ObservableObject
{
    private readonly IReadOnlyList<IBroadcastRecipient> _recipients;

    public BroadcastTargets Targets { get; } = new();

    [ObservableProperty] private string _text = string.Empty;
    [ObservableProperty] private bool _isSending;

    public BroadcastViewModel(IEnumerable<IBroadcastRecipient> recipients)
    {
        _recipients = recipients.ToList();

        Targets.Reconcile(_recipients.Select(t => (t.Serial, t.Title)));
        Targets.Items.CollectionChanged += (_, _) => NotifyTargetCountChanged();

        foreach (var target in Targets.Items)
            target.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(BroadcastTarget.IsSelected))
                    NotifyTargetCountChanged();
            };
    }

    public int SelectedCount => Targets.SelectedCount;

    /// <summary>The send button's label, stating its blast radius.</summary>
    public string SendLabel => StatusLabels.SendTo(SelectedCount);

    public bool CanSend => !IsSending && SelectedCount > 0 && Text.Length > 0;
    public bool CanSendKey => !IsSending && SelectedCount > 0;

    partial void OnTextChanged(string value) => SendCommand.NotifyCanExecuteChanged();

    partial void OnIsSendingChanged(bool value)
    {
        SendCommand.NotifyCanExecuteChanged();
        SendHomeCommand.NotifyCanExecuteChanged();
        SendBackCommand.NotifyCanExecuteChanged();
    }

    private void NotifyTargetCountChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SendLabel));
        SendCommand.NotifyCanExecuteChanged();
        SendHomeCommand.NotifyCanExecuteChanged();
        SendBackCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand] private void SelectAll() => Targets.SetAll(true);
    [RelayCommand] private void SelectNone() => Targets.SetAll(false);

    [RelayCommand(CanExecute = nameof(CanSend))]
    private Task SendAsync() => DispatchAsync(socket => socket.SendTextAsync(Text));

    [RelayCommand(CanExecute = nameof(CanSendKey))]
    private Task SendHomeAsync() => DispatchAsync(s => s.SendKeyClickAsync(AndroidKeyCodes.Home));

    [RelayCommand(CanExecute = nameof(CanSendKey))]
    private Task SendBackAsync() => DispatchAsync(s => s.SendKeyClickAsync(AndroidKeyCodes.Back));

    /// <summary>
    /// Sends to every selected device and records each result separately.
    /// </summary>
    /// <remarks>
    /// One device failing must not stop the others, and must not be reported as
    /// a count. "Sent to 3 devices, 1 failed" tells you something went wrong
    /// but not where, so the only way to find out was to try them one at a time.
    /// </remarks>
    private async Task DispatchAsync(Func<ControlSocket, Task> send)
    {
        IsSending = true;
        Targets.ClearOutcomes();

        var selected = Targets.Selected;

        foreach (var target in selected)
            target.Outcome = SendOutcome.Sending;

        await Task.WhenAll(selected.Select(async target =>
        {
            var socket = _recipients.FirstOrDefault(t => t.Serial == target.Serial)?.ControlSocket;

            if (socket is null)
            {
                target.Fail("Not mirroring, or input is disabled.");
                return;
            }

            try
            {
                await send(socket);
                target.Outcome = SendOutcome.Succeeded;
            }
            catch (Exception ex)
            {
                target.Fail(ex.Message);
            }
        }));

        IsSending = false;
    }
}
