using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Settings;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// Per-device video overrides and the friendly name.
/// </summary>
/// <remarks>
/// Every field is optional and an unset one inherits the global setting. The
/// list says "Use global" explicitly rather than leaving a blank, because a
/// blank in a resolution picker reads as "device native" — a different thing,
/// and one the per-device path cannot express at all (see
/// <see cref="Resolutions"/>).
/// </remarks>
public sealed partial class DeviceOverrideViewModel : ObservableObject
{
    private const string Inherit = "Use global";

    private readonly SettingsStore _store;
    private readonly MirrorHubSettings _settings;
    private readonly string _serial;

    public string Serial => _serial;
    public string DeviceModel { get; }

    /// <summary>
    /// Note the absence of a "device native" entry, which the global settings
    /// dialog does offer.
    /// </summary>
    /// <remarks>
    /// <see cref="ScrcpyOptions.FromSettings"/> resolves an override with
    /// <c>string.IsNullOrWhiteSpace(overrideValue) ? globalValue : overrideValue</c>,
    /// so an empty per-device value falls back to the global one — it cannot
    /// mean "native" here the way it does globally. Offering it would be a
    /// control that silently does nothing, so the list leaves it out.
    /// </remarks>
    public ObservableCollection<string> Resolutions { get; } = new()
    {
        Inherit, "480", "720", "1024", "1280", "1600", "1920", "2560",
    };

    public ObservableCollection<string> BitRates { get; } = new()
    {
        Inherit, "2M", "4M", "8M", "12M", "16M", "24M",
    };

    public ObservableCollection<string> Codecs { get; } = new() { Inherit, "h264", "h265", "av1" };

    [ObservableProperty] private string _alias = string.Empty;
    [ObservableProperty] private string _maxSize = Inherit;
    [ObservableProperty] private string _bitRate = Inherit;
    [ObservableProperty] private string _codec = Inherit;
    [ObservableProperty] private bool _saved;

    public DeviceOverrideViewModel(SettingsStore store, string serial, string deviceModel)
    {
        _store = store;
        _serial = serial;
        DeviceModel = deviceModel;
        _settings = store.Load();

        if (_settings.DeviceAliases.TryGetValue(serial, out var alias))
            _alias = alias;

        if (_settings.DeviceOverrides.TryGetValue(serial, out var existing))
        {
            _maxSize = existing.MaxSize ?? Inherit;
            _bitRate = existing.BitRate ?? Inherit;
            _codec = existing.Codec ?? Inherit;
        }
    }

    [RelayCommand]
    private void Save()
    {
        var alias = Alias?.Trim() ?? string.Empty;
        if (alias.Length == 0) _settings.DeviceAliases.Remove(_serial);
        else _settings.DeviceAliases[_serial] = alias;

        var overrides = new DeviceOverride
        {
            MaxSize = Normalise(MaxSize),
            BitRate = Normalise(BitRate),
            Codec = Normalise(Codec),
        };

        // An override with nothing set is removed rather than stored, so the
        // settings file does not accumulate an entry per device ever opened.
        if (overrides.IsEmpty) _settings.DeviceOverrides.Remove(_serial);
        else _settings.DeviceOverrides[_serial] = overrides;

        _store.Save(_settings);
        Saved = true;
    }

    [RelayCommand]
    private void Reset()
    {
        MaxSize = Inherit;
        BitRate = Inherit;
        Codec = Inherit;
        Saved = false;
    }

    /// <summary>
    /// Turns the picker's value into what <see cref="DeviceOverride"/> means:
    /// null to inherit.
    /// </summary>
    private static string? Normalise(string? value)
        => value == Inherit || string.IsNullOrWhiteSpace(value) ? null : value;
}
