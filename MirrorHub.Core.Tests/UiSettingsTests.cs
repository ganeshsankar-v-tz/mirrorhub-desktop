using System.Text.Json;
using MirrorHub.Core.Settings;
using Xunit;

namespace MirrorHub.Core.Tests;

public class UiSettingsTests
{
    [Fact]
    public void FirstRunCreatesTheSettingsFolderAndRemembersTheme()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var store = new SettingsStore(Path.Combine(root.FullName, "MirrorHubDesktop", "settings.json"));
            var settings = store.Load();
            Assert.Equal(AppTheme.Light, settings.Ui.Theme);
            settings.Ui.Theme = AppTheme.Dark;
            store.Save(settings);
            Assert.Equal(AppTheme.Dark, store.Load().Ui.Theme);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(1.0, 1.0)]
    [InlineData(1.15, 1.15)]
    [InlineData(1.3, 1.3)]
    // A hand-edited settings file must not be able to make the interface
    // unusable in either direction.
    [InlineData(0.1, 1.0)]
    [InlineData(0, 1.0)]
    [InlineData(-4, 1.0)]
    [InlineData(9, 1.5)]
    public void TextScaleIsClampedToAUsableRange(double stored, double expected)
    {
        var ui = new UiSettings { TextScale = stored };

        Assert.Equal(expected, ui.SafeTextScale, precision: 3);
    }

    [Fact]
    public void DefaultTextScaleIsTheDesignedSize()
        => Assert.Equal(1.0, new UiSettings().SafeTextScale, precision: 3);

    [Fact]
    public void WindowPlacementSurvivesARoundTrip()
    {
        var settings = new MirrorHubSettings();
        settings.Ui.Window = new WindowPlacement
        {
            Left = -1280, Top = 40, Width = 1600, Height = 900, Maximized = true,
        };

        var restored = JsonSerializer.Deserialize<MirrorHubSettings>(
            JsonSerializer.Serialize(settings))!;

        Assert.NotNull(restored.Ui.Window);
        Assert.Equal(-1280, restored.Ui.Window!.Left);   // a left-hand second monitor
        Assert.Equal(1600, restored.Ui.Window.Width);
        Assert.True(restored.Ui.Window.Maximized);
    }

    [Fact]
    public void NoWindowPlacementIsTheDefault()
    {
        // Absent rather than zeroed, so a fresh install centres itself instead
        // of restoring a 0x0 window at the top-left corner.
        Assert.Null(new MirrorHubSettings().Ui.Window);
    }

    [Fact]
    public void PresetsSurviveASettingsRoundTrip()
    {
        // The settings dialog rebuilt MirrorHubSettings field by field and left
        // Presets out, so saving any setting wiped every saved workspace.
        var settings = new MirrorHubSettings();
        settings.Presets.Add(new WorkspacePreset
        {
            Name = "Lab bench",
            ViewMode = ViewMode.Tabs,
            GridColumns = 3,
            DeviceSerials = new List<string> { "abc123", "10.0.0.5:5555" },
        });

        var restored = JsonSerializer.Deserialize<MirrorHubSettings>(
            JsonSerializer.Serialize(settings))!;

        var preset = Assert.Single(restored.Presets);
        Assert.Equal("Lab bench", preset.Name);
        Assert.Equal(ViewMode.Tabs, preset.ViewMode);
        Assert.Equal(2, preset.DeviceSerials.Count);
    }
}
