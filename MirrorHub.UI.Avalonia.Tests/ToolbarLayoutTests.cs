using Avalonia;
using Avalonia.Controls;
using MirrorHub.UI.Avalonia.Views;
using Xunit;

namespace MirrorHub.UI.Avalonia.Tests;

[Collection(HeadlessCollection.Name)]
public class ToolbarLayoutTests(HeadlessFixture ui)
{
    [Theory]
    [InlineData(640)]
    [InlineData(1024)]
    [InlineData(1280)]
    public void AllActionsFitAtSupportedWidths(int width) => ui.OnUi(() =>
    {
        var window = new MainWindow();
        try
        {
            var toolbar = window.FindControl<WrapPanel>("WorkspaceToolbar")!;
            var available = width - 28;
            toolbar.Measure(new Size(available, double.PositiveInfinity));
            toolbar.Arrange(new Rect(0, 0, available, toolbar.DesiredSize.Height));
            var buttons = toolbar.Children.OfType<Button>().ToList();
            Assert.Contains(buttons, b => b.Content as string == "Settings");
            Assert.Contains(buttons, b => b.Content as string == "Pair Wi-Fi");
            foreach (var button in buttons)
            {
                Assert.True(button.Bounds.Width > 0);
                Assert.InRange(button.Bounds.Right, 0, available);
                Assert.InRange(button.Bounds.Bottom, 0, toolbar.Bounds.Height);
            }
        }
        finally { window.Close(); }
    });
}
