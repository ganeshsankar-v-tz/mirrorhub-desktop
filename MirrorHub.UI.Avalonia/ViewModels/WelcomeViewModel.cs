using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MirrorHub.Core.Models;
using MirrorHub.Core.Settings;

namespace MirrorHub.UI.Avalonia.ViewModels;

/// <summary>
/// One line of the setup check, ready to display.
/// </summary>
/// <remarks>
/// The glyph and colour live here rather than in a converter because they are
/// decided by the same rule that decides the wording, and splitting the two
/// across a converter is how a check ends up green with a remedy under it.
/// </remarks>
public sealed class SetupCheckViewModel
{
    public SetupCheckViewModel(SetupCheck check)
    {
        Check = check;

        (Glyph, Colour) = check.Status switch
        {
            SetupStatus.Ok      => ("✓", "StatusSuccessIndicator"),
            SetupStatus.Warning => ("!", "StatusWarningIndicator"),
            _                   => ("✕", "StatusDangerIndicator"),
        };
    }

    public SetupCheck Check { get; }

    public string Title => Check.Title;
    public string Detail => Check.Detail;
    public string? Remedy => Check.Remedy;
    public bool HasRemedy => !string.IsNullOrWhiteSpace(Check.Remedy);

    public string Glyph { get; }

    /// <summary>
    /// The design token naming this status's colour, not the colour itself.
    /// </summary>
    /// <remarks>
    /// A hex literal here would be a fifth palette that no theme switch
    /// reaches, and the shell has four.
    /// </remarks>
    public string Colour { get; }

    /// <summary>
    /// What a screen reader hears, since the glyph and the colour both say
    /// nothing to one.
    /// </summary>
    public string AccessibleName => Check.Status switch
    {
        SetupStatus.Ok      => $"{Title}: ready. {Detail}",
        SetupStatus.Warning => $"{Title}: needs attention. {Detail}",
        _                   => $"{Title}: not working. {Detail}",
    };
}

/// <summary>
/// The first run: what MirrorHub is, what the phone needs, and whether this
/// machine can actually do it.
/// </summary>
/// <remarks>
/// <para>
/// The last page is the point. Missing udev rules on Linux are the most common
/// way a first run fails, and the failure is silent — the device is listed and
/// simply refuses to work. Discovering that on first launch, with the command
/// to fix it on screen, is a different afternoon from discovering it after
/// clicking Mirror on six phones in turn.
/// </para>
/// <para>
/// Everything the checks need is supplied by <paramref name="probe"/> rather
/// than read from <c>App</c>, so the wizard can be driven through every state
/// in a test — including states that need hardware this machine does not have.
/// </para>
/// </remarks>
public sealed partial class WelcomeViewModel : ObservableObject
{
    private readonly SettingsStore _store;
    private readonly Func<CancellationToken, Task<SetupFacts>> _probe;

    public const int PageCount = 3;

    public ObservableCollection<SetupCheckViewModel> Checks { get; } = new();

    [ObservableProperty] private int _pageIndex;

    /// <summary>Unticking this brings the wizard back on the next launch.</summary>
    [ObservableProperty] private bool _dontShowAgain = true;

    [ObservableProperty] private bool _isChecking;

    /// <summary>Null until the checks have run at least once.</summary>
    [ObservableProperty] private string? _checkStatus;

    /// <summary>Raised when the user is done, so the window can close.</summary>
    public event Action? Finished;

    public WelcomeViewModel(SettingsStore store, Func<CancellationToken, Task<SetupFacts>> probe)
    {
        _store = store;
        _probe = probe;
    }

    public string StepText => $"Step {PageIndex + 1} of {PageCount}";

    public bool IsWelcomePage => PageIndex == 0;
    public bool IsDebuggingPage => PageIndex == 1;
    public bool IsCheckPage => PageIndex == PageCount - 1;

    public bool CanGoBack => PageIndex > 0;
    public string NextLabel => IsCheckPage ? "Finish" : "Next";

    /// <summary>
    /// Whether anything at all can be mirrored, once the checks have run.
    /// </summary>
    public bool? IsReady { get; private set; }

    partial void OnPageIndexChanged(int value)
    {
        OnPropertyChanged(nameof(StepText));
        OnPropertyChanged(nameof(IsWelcomePage));
        OnPropertyChanged(nameof(IsDebuggingPage));
        OnPropertyChanged(nameof(IsCheckPage));
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(NextLabel));
        BackCommand.NotifyCanExecuteChanged();

        // Reaching the last page runs the checks, rather than waiting for a
        // button. The user came here to find out, and an empty panel with a
        // "Check" button beside it is a page they can leave without checking.
        if (IsCheckPage && Checks.Count == 0) _ = CheckAsync();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back() => PageIndex = Math.Max(0, PageIndex - 1);

    [RelayCommand]
    private void Next()
    {
        if (!IsCheckPage) { PageIndex++; return; }

        Finish();
    }

    /// <summary>
    /// Records the choice and closes. Saved through a fresh load so a settings
    /// change made elsewhere while the wizard was open is not rolled back.
    /// </summary>
    private void Finish()
    {
        var settings = _store.Load();
        settings.FirstRunCompleted = DontShowAgain;
        _store.Save(settings);

        Finished?.Invoke();
    }

    [RelayCommand]
    public async Task CheckAsync(CancellationToken token = default)
    {
        if (IsChecking) return;

        IsChecking = true;
        CheckStatus = "Checking…";

        try
        {
            var facts = await _probe(token);
            var checks = SetupReport.Build(facts);

            Checks.Clear();
            foreach (var check in checks) Checks.Add(new SetupCheckViewModel(check));

            IsReady = SetupReport.IsReady(checks);
            OnPropertyChanged(nameof(IsReady));

            CheckStatus = IsReady == true
                ? "Everything MirrorHub needs is in place."
                : "Something needs fixing before mirroring will work.";
        }
        catch (Exception ex)
        {
            // A probe that throws is itself a finding, and a blank page here
            // would read as "nothing wrong".
            Checks.Clear();
            IsReady = false;
            OnPropertyChanged(nameof(IsReady));
            CheckStatus = "The check could not be completed: " + ex.Message;
        }
        finally
        {
            IsChecking = false;
        }
    }
}
