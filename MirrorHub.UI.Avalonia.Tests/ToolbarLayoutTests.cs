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
    [InlineData(880)]
    [InlineData(1024)]
    [InlineData(1280)]
    public void AllActionsFitAtSupportedWidths(int width) => ui.OnUi(() =>
    {
        var window = new MainWindow();
        try
        {
            Assert.NotNull(window.FindControl<WrapPanel>("WorkspaceToolbar"));
            foreach (var name in new[] { "WorkspaceToolbar", "StageToolbar" })
            {
                var toolbar = window.FindControl<WrapPanel>(name)!;
                var available = width - 28 - (name == "WorkspaceToolbar" ? 200 : 236);
                toolbar.Measure(new Size(available, double.PositiveInfinity));
                toolbar.Arrange(new Rect(0, 0, available, toolbar.DesiredSize.Height));
                var buttons = toolbar.Children.OfType<Button>().ToList();
                var expected = name == "WorkspaceToolbar"
                    ? new[] { "Workspace", "Settings", "Recordings" }
                    : new[] { "Grid", "Focus", "Tabs" };
                foreach (var label in expected)
                    Assert.Contains(buttons, b => b.Content as string == label);
                foreach (var button in buttons)
                {
                    Assert.True(button.Bounds.Width > 0);
                    Assert.InRange(button.Bounds.Right, 0, available);
                    Assert.InRange(button.Bounds.Bottom, 0, toolbar.Bounds.Height);
                }
            }
        }
        finally { window.Close(); }
    });
}
