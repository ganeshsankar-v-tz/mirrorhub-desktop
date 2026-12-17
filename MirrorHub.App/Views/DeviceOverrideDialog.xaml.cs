using System.Windows;
using System.Windows.Controls;
using MirrorHub.Core.Settings;

namespace MirrorHub.App.Views;

public partial class DeviceOverrideDialog : Window
{
    public string Serial { get; }

    public DeviceOverrideDialog(string serial, string displayName)
    {
        InitializeComponent();
        Serial = serial;
        ContextText.Text = $"Device: {displayName}   ({serial})";

        var global = App.MainVm.Settings.Video;
        MaxSizeGlobal.Text = $"Global: {Nz(global.MaxSize, "(device native)")}";
        BitRateGlobal.Text = $"Global: {Nz(global.BitRate, "(scrcpy default)")}";
        CodecGlobal.Text   = $"Global: {Nz(global.Codec,   "h264")}";

        var ov = App.MainVm.GetOverride(serial);
        MaxSizeBox.Text = ov?.MaxSize ?? "";
        BitRateBox.Text = ov?.BitRate ?? "";
        SelectCodec(ov?.Codec ?? "");

        InheritsHint.Text = ov is null
            ? "No override set. This device currently uses the global settings."
            : "This device has an override. New mirror sessions will use it.";
    }

    private static string Nz(string? v, string fallback)
        => string.IsNullOrWhiteSpace(v) ? fallback : v!;

    private void SelectCodec(string codec)
    {
        for (var i = 0; i < CodecBox.Items.Count; i++)
        {
            if (CodecBox.Items[i] is ComboBoxItem cbi
                && string.Equals(cbi.Tag?.ToString() ?? "", codec, StringComparison.OrdinalIgnoreCase))
            {
                CodecBox.SelectedIndex = i;
                return;
            }
        }
        CodecBox.SelectedIndex = 0;
    }

    private DeviceOverride Collect()
    {
        var codec = CodecBox.SelectedItem is ComboBoxItem cbi
            ? (cbi.Tag?.ToString() ?? "")
            : "";
        return new DeviceOverride
        {
            MaxSize = MaxSizeBox.Text.Trim(),
            BitRate = BitRateBox.Text.Trim(),
            Codec   = codec,
        };
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        App.MainVm.SetOverride(Serial, Collect());
        DialogResult = true;
    }

    private void OnClear(object sender, RoutedEventArgs e)
    {
        App.MainVm.SetOverride(Serial, null);
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}