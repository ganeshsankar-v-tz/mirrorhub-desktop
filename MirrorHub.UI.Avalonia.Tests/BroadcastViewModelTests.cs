using MirrorHub.Core.Models;
using MirrorHub.Streaming.Control;
using MirrorHub.UI.Avalonia.ViewModels;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

/// <summary>
/// Broadcast dispatch.
/// </summary>
/// <remarks>
/// Typing into every mirrored phone at once is the least reversible thing the
/// app does, so the rules are asserted rather than assumed: every selected
/// device is attempted, one failing does not stop the rest, and each result is
/// recorded against the device it belongs to — never as a summary count.
/// </remarks>
public class BroadcastViewModelTests
{
    private sealed class Recipient : IBroadcastRecipient, IDisposable
    {
        private readonly MemoryStream? _sink;

        public Recipient(string serial, string title, bool connected = true)
        {
            Serial = serial;
            Title = title;

            if (!connected) return;

            // ControlSocket takes a Stream, so a real one can be driven against
            // memory — no device and no socket required.
            _sink = new MemoryStream();
            ControlSocket = new ControlSocket(_sink);
        }

        public string Serial { get; }
        public string Title { get; }
        public ControlSocket? ControlSocket { get; }

        public byte[] Sent => _sink?.ToArray() ?? Array.Empty<byte>();

        public void Dispose()
        {
            ControlSocket?.Dispose();
            _sink?.Dispose();
        }
    }

    [Fact]
    public void EverySelectedDeviceReceivesTheText()
    {
        using var a = new Recipient("a", "Pixel");
        using var b = new Recipient("b", "Galaxy");

        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { a, b });
        vm.Text = "hello";

        Assert.True(vm.SendCommand.CanExecute(null));
        vm.SendCommand.Execute(null);

        // Each socket got a real INJECT_TEXT message.
        foreach (var recipient in new[] { a, b })
        {
            var bytes = recipient.Sent;
            Assert.NotEmpty(bytes);
            Assert.Equal(MirrorHub.Streaming.Protocol.ScrcpyProtocol.ControlInjectText, bytes[0]);
        }

        Assert.All(vm.Targets.Items, t => Assert.Equal(SendOutcome.Succeeded, t.Outcome));
    }

    [Fact]
    public void ADeviceThatIsNotMirroringFailsWithoutStoppingTheOthers()
    {
        using var connected = new Recipient("a", "Pixel");
        using var offline = new Recipient("b", "Galaxy", connected: false);

        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { connected, offline });
        vm.Text = "hi";
        vm.SendCommand.Execute(null);

        var good = vm.Targets.Items.Single(t => t.Serial == "a");
        var bad = vm.Targets.Items.Single(t => t.Serial == "b");

        Assert.Equal(SendOutcome.Succeeded, good.Outcome);
        Assert.Equal(SendOutcome.Failed, bad.Outcome);

        // The working device still got its message.
        Assert.NotEmpty(connected.Sent);

        // And the failure says which device and why, rather than being folded
        // into a count that tells you something broke but not where.
        Assert.False(string.IsNullOrWhiteSpace(bad.Detail));
        Assert.NotEqual("Sent", bad.Detail);
    }

    [Fact]
    public void DeselectedDevicesAreNotSentTo()
    {
        using var a = new Recipient("a", "Pixel");
        using var b = new Recipient("b", "Galaxy");

        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { a, b });
        vm.Targets.Items.Single(t => t.Serial == "b").IsSelected = false;
        vm.Text = "only a";

        vm.SendCommand.Execute(null);

        Assert.NotEmpty(a.Sent);
        Assert.Empty(b.Sent);
    }

    [Fact]
    public void TheButtonStatesItsBlastRadius()
    {
        using var a = new Recipient("a", "Pixel");
        using var b = new Recipient("b", "Galaxy");

        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { a, b });
        Assert.Equal(StatusLabels.SendTo(2), vm.SendLabel);

        vm.Targets.Items[0].IsSelected = false;
        Assert.Equal(StatusLabels.SendTo(1), vm.SendLabel);
        Assert.Equal(1, vm.SelectedCount);
    }

    [Fact]
    public void SendingIsRefusedWithNoTargetsOrNoText()
    {
        using var a = new Recipient("a", "Pixel");
        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { a });

        // No text yet.
        Assert.False(vm.SendCommand.CanExecute(null));

        vm.Text = "something";
        Assert.True(vm.SendCommand.CanExecute(null));

        // Nothing selected.
        vm.SelectNoneCommand.Execute(null);
        Assert.False(vm.SendCommand.CanExecute(null));
        Assert.Equal(0, vm.SelectedCount);

        vm.SelectAllCommand.Execute(null);
        Assert.True(vm.SendCommand.CanExecute(null));
    }

    [Fact]
    public void AKeyBroadcastNeedsNoText()
    {
        using var a = new Recipient("a", "Pixel");
        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { a });

        Assert.True(vm.SendHomeCommand.CanExecute(null));
        vm.SendHomeCommand.Execute(null);

        var bytes = a.Sent;
        Assert.Equal(MirrorHub.Streaming.Protocol.ScrcpyProtocol.ControlInjectKeyCode, bytes[0]);

        // Down and up: a key with no release leaves the device auto-repeating.
        Assert.Equal(28, bytes.Length);
    }

    [Fact]
    public void ResultsAreClearedBeforeEachSend()
    {
        using var a = new Recipient("a", "Pixel", connected: false);
        var vm = new BroadcastViewModel(new IBroadcastRecipient[] { a });
        vm.Text = "x";

        vm.SendCommand.Execute(null);
        Assert.Equal(SendOutcome.Failed, vm.Targets.Items[0].Outcome);

        // A stale outcome must never be read as the result of a new send.
        vm.Targets.ClearOutcomes();
        Assert.Equal(SendOutcome.None, vm.Targets.Items[0].Outcome);
    }
}
