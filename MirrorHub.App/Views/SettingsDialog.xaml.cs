using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using MirrorHub.App.Logging;
using MirrorHub.Core.Access;
using MirrorHub.App;
using MirrorHub.Core.Settings;
using Microsoft.Win32;

namespace MirrorHub.App.Views;

public partial class SettingsDialog : Window
{
    /// <summary>
    /// Text scale as it was when the dialog opened. The picker previews live,
    /// so Cancel has to put it back — otherwise "have a look, then cancel"
    /// silently keeps the change.
    /// </summary>
    private readonly double _originalTextScale;

    /// <summary>Theme as it was when the dialog opened; restored on Cancel.</summary>
    private readonly AppTheme _originalTheme;

    private bool _loaded;

    public SettingsDialog()
    {
        InitializeComponent();
        _originalTextScale = App.MainVm.Settings.Ui.SafeTextScale;
        _originalTheme = App.MainVm.Settings.Ui.Theme;
        Load(App.MainVm.Settings);
        _loaded = true;
        LocationHint.Text = "Stored at: " + App.MainVm.SettingsFilePath;
        VersionText.Text = $"Current version: {App.CurrentVersion}";
        CheatSheetList.ItemsSource = AppCommands.CheatSheet
            .Select(x => new { x.Gesture, x.Description }).ToArray();
    }

    // ----- Interface text size -----

    private void OnTextScaleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loaded) return;
        App.ApplyTextScale(SelectedTextScale());
    }

    private double SelectedTextScale()
        => TextScaleBox.SelectedItem is ComboBoxItem cbi
           && double.TryParse((string?)cbi.Tag, System.Globalization.NumberStyles.Float,
                              System.Globalization.CultureInfo.InvariantCulture, out var v)
            ? v
            : 1.0;

    // ----- Theme -----

    private AppTheme _selectedTheme = AppTheme.Dark;

    /// <summary>
    /// Builds one card per theme.
    ///
    /// The cards are created rather than templated because each has to paint
    /// itself from a palette that is not the active one, and a DataTemplate
    /// binding would resolve every colour against the current theme - making
    /// all five look identical and exactly as useless as the dropdown they
    /// replace.
    /// </summary>
    private void BuildThemeCards()
    {
        var systemIsLight = App.IsWindowsInLightMode();

        ThemeCards.Items.Clear();

        foreach (var choice in Palettes.All)
        {
            var display = choice;

            // "Match Windows" on its own does not say what you are about to
            // get, or whether picking it changed anything. Naming the current
            // resolution does both.
            if (choice.Theme == AppTheme.System)
                display = choice with
                {
                    Name = $"Match Windows",
                    Description = $"Currently {(systemIsLight ? "Light" : "Dark")}. " +
                                  "Follows the system setting.",
                };

            var card = new Controls.ThemeCard
            {
                Choice = display,
                SystemIsLight = systemIsLight,
                IsSelected = choice.Theme == _selectedTheme,
                Margin = new Thickness(0, 0, 10, 10),

                // One tab stop for the whole choice: only the selected card is
                // in the tab order, and the arrows move between them. Five
                // previews as five tab stops is five presses of nothing
                // happening on the way to the next setting.
                IsTabStop = choice.Theme == _selectedTheme,
            };

            card.Picked += PickTheme;
            card.Navigate += MoveBetweenThemeCards;
            ThemeCards.Items.Add(card);
        }
    }

    /// <summary>
    /// Applies the theme immediately. Choosing a theme from a picture of it
    /// and then having to press Save to see it would defeat the picture.
    /// </summary>
    private void PickTheme(AppTheme theme)
    {
        _selectedTheme = theme;

        foreach (var item in ThemeCards.Items)
            if (item is Controls.ThemeCard card)
            {
                card.IsSelected = card.Choice.Theme == theme;

                // The tab stop follows the selection, so returning to this
                // group later lands on the chosen theme rather than the first.
                card.IsTabStop = card.IsSelected;
            }

        if (_loaded) App.ApplyTheme(theme);
    }

    /// <summary>
    /// Moves focus to the card beside this one.
    ///
    /// Done here rather than with MoveFocus, because MoveFocus walks the tab
    /// order and the unselected cards are deliberately not in it — the whole
    /// group is one tab stop. Wraps at both ends, so walking off the last
    /// theme lands on the first rather than on nothing.
    /// </summary>
    private void MoveBetweenThemeCards(Controls.ThemeCard from, int delta)
    {
        var cards = ThemeCards.Items.OfType<Controls.ThemeCard>().ToList();
        if (cards.Count == 0) return;

        var i = cards.IndexOf(from);
        if (i < 0) return;

        var next = ((i + delta) % cards.Count + cards.Count) % cards.Count;
        cards[next].Focus();
    }

    private AppTheme SelectedTheme() => _selectedTheme;

    private void SelectTheme(AppTheme theme)
    {
        _selectedTheme = theme;
        BuildThemeCards();
    }

    private void SelectTextScale(double scale)
    {
        for (var i = 0; i < TextScaleBox.Items.Count; i++)
        {
            if (TextScaleBox.Items[i] is ComboBoxItem cbi
                && double.TryParse((string?)cbi.Tag, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out var v)
                && Math.Abs(v - scale) < 0.01)
            {
                TextScaleBox.SelectedIndex = i;
                return;
            }
        }
        TextScaleBox.SelectedIndex = 0;
    }

    private void OnShowWelcome(object sender, RoutedEventArgs e)
    {
        if (Owner is MainWindow mw)
        {
            Close();
            mw.ShowWelcomeWizard();
        }
    }

    private void OnOpenLogs(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppLog.LogDir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppLog.LogDir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Could not open logs folder:\n\n" + ex.Message,
                "MirrorHub", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Load(MirrorHubSettings s)
    {
        MaxSizeBox.Text        = s.Video.MaxSize;
        BitRateBox.Text        = s.Video.BitRate;
        SelectCodec(s.Video.Codec);
        AudioEnabledBox.IsChecked = s.Audio.Enabled;
        OutputFolderBox.Text   = s.Recording.OutputFolder;
        ClipboardSyncBox.IsChecked = s.Mirroring.ClipboardSync;
        StayAwakeBox.IsChecked     = s.Mirroring.StayAwake;
        TurnScreenOffBox.IsChecked = s.Mirroring.TurnScreenOff;
        SelectTextScale(s.Ui.SafeTextScale);
        SelectTheme(s.Ui.Theme);

    }

    private void SelectCodec(string codec)
    {
        for (var i = 0; i < CodecBox.Items.Count; i++)
        {
            if (CodecBox.Items[i] is ComboBoxItem cbi
                && string.Equals((string)cbi.Content, codec, StringComparison.OrdinalIgnoreCase))
            {
                CodecBox.SelectedIndex = i;
                return;
            }
        }
        CodecBox.SelectedIndex = 0;
    }

    private MirrorHubSettings Collect()
    {
        // Preserve non-UI state (aliases, overrides, wizard flag, Ui) from
        // the current settings; overwrite only the sections the dialog owns.
        var existing = App.MainVm.Settings;
        return new MirrorHubSettings
        {
            Video = new VideoSettings
            {
                MaxSize = MaxSizeBox.Text.Trim(),
                BitRate = BitRateBox.Text.Trim(),
                Codec   = (CodecBox.SelectedItem is ComboBoxItem cbi
                            ? (string)cbi.Content
                            : "h264"),
            },
            Audio = new AudioSettings { Enabled = AudioEnabledBox.IsChecked == true },
            Recording = new RecordingSettings { OutputFolder = OutputFolderBox.Text.Trim() },
            Mirroring = new MirroringSettings
            {
                ClipboardSync = ClipboardSyncBox.IsChecked == true,
                StayAwake     = StayAwakeBox.IsChecked     == true,
                TurnScreenOff = TurnScreenOffBox.IsChecked == true,
            },
            Ui                 = existing.Ui,
            FirstRunCompleted  = existing.FirstRunCompleted,
            DeviceAliases      = existing.DeviceAliases,
            DeviceOverrides    = existing.DeviceOverrides,
            // Presets were missing here, so every settings save wiped every
            // saved workspace preset.
            Presets            = existing.Presets,
        };
    }

    private void OnBrowseOutput(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "Choose recording output folder",
            InitialDirectory = string.IsNullOrWhiteSpace(OutputFolderBox.Text)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
                : OutputFolderBox.Text,
        };
        if (dlg.ShowDialog() == true) OutputFolderBox.Text = dlg.FolderName;
    }

    private void OnReset(object sender, RoutedEventArgs e) => Load(new MirrorHubSettings());

    /// <summary>
    /// True when the user asked for running mirrors to pick up the new
    /// settings. Read by MainWindow after the dialog closes, because
    /// restarting mirrors is its job, not this dialog's.
    /// </summary>
    public bool RestartMirrorsRequested { get; private set; }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        try
        {
            var before = Snapshot(App.MainVm.Settings);

            var settings = Collect();
            // Ui is carried over by reference, so the previewed scale is
            // written onto the object that is about to be persisted.
            settings.Ui.TextScale = SelectedTextScale();
            settings.Ui.Theme = SelectedTheme();

            // Worked out before saving, because saving replaces the object
            // this is being compared against.
            var changes = SettingsImpact.Between(before, settings);
            var mirrors = App.MainVm.MirroringSerials.Count;

            App.MainVm.SaveSettings(settings);

            // The bridge. Max size, bit rate, codec, audio and clipboard sync
            // are baked into the scrcpy command line at start, so changing one
            // while devices are mirroring used to do nothing visible at all -
            // the dialog closed, the value was saved, and every mirror carried
            // on with the old one. The obvious reading is that the setting is
            // broken.
            if (mirrors > 0 && SettingsImpact.NeedsMirrorRestart(changes))
            {
                var answer = MessageBox.Show(
                    this,
                    SettingsImpact.RestartPrompt(changes, mirrors) +
                    "\n\nRestart them now? Each will drop its video for a moment.",
                    "MirrorHub",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question,
                    MessageBoxResult.No);

                RestartMirrorsRequested = answer == MessageBoxResult.Yes;
            }

            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Failed to save settings:\n\n" + ex.Message,
                "MirrorHub", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// A copy of the fields <see cref="SettingsImpact"/> compares.
    ///
    /// SaveSettings replaces the live settings object, so holding a reference
    /// to it and comparing afterwards would compare a thing with itself and
    /// always report no change.
    /// </summary>
    private static MirrorHubSettings Snapshot(MirrorHubSettings s) => new()
    {
        Video = new VideoSettings
        {
            MaxSize = s.Video.MaxSize,
            BitRate = s.Video.BitRate,
            Codec = s.Video.Codec,
        },
        Audio = new AudioSettings { Enabled = s.Audio.Enabled },
        Mirroring = new MirroringSettings { ClipboardSync = s.Mirroring.ClipboardSync },
        Recording = new RecordingSettings { OutputFolder = s.Recording.OutputFolder },
        Ui = new UiSettings { Theme = s.Ui.Theme, TextScale = s.Ui.TextScale },
    };

    /// <summary>
    /// Scrolls to a section rather than swapping pages.
    ///
    /// Deliberately not a tab control: the settings stay one continuous
    /// document, so a user who does not know which section a thing is in can
    /// still find it by scrolling, and Ctrl+F in a screen reader still crosses
    /// the whole page. The nav is a shortcut, not a wall.
    /// </summary>
    private void OnSectionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SectionNav.SelectedItem is not ListBoxItem item) return;

        var target = (item.Content as string) switch
        {
            "Video" => (FrameworkElement)SecVideo,
            "Audio" => SecAudio,
            "Mirroring" => SecMirroring,
            "Recording" => SecRecording,
            "Interface" => SecInterface,
            "Help" => SecHelp,
            "Keyboard shortcuts" => SecShortcuts,
            _ => null,
        };

        target?.BringIntoView();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    /// <summary>
    /// Undoes the live text-size preview unless the settings were saved. Also
    /// covers the title-bar close button, which never reaches OnCancel.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        if (DialogResult != true)
        {
            App.ApplyTextScale(_originalTextScale);
            App.ApplyTheme(_originalTheme);
        }
        base.OnClosed(e);
    }
}