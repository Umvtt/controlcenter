using Hilt.Core.Control;
using Hilt.Core.Machine;

namespace Hilt.App.ViewModels;

public sealed record CheckRow(string Title, string Detail, bool IsPass, bool IsWarning, bool IsFail, string Outcome);

public sealed class SystemCheckViewModel : Observable
{
    private readonly LaptopController _laptop;
    private readonly Func<Func<Task>, Task> _run;
    private bool _busy;
    private string _copyLabel = "Copy report";

    public SystemCheckViewModel(LaptopController laptop, Func<Func<Task>, Task> run)
    {
        _laptop = laptop;
        _run = run;
        RunAgain = new Command(() => _ = RunAgainAsync());
        Unlock = new Command(() => _laptop.Save(s => s with { Unlocked = true }));
        LockAgain = new Command(() => _laptop.Save(s => s with { Unlocked = false }));
    }

    public Command RunAgain { get; }
    public Command Unlock { get; }
    public Command LockAgain { get; }

    public IReadOnlyList<CheckRow> Checks => [.. _laptop.Support.Checks.Select(c => new CheckRow(c.Title, c.Detail,
        c.Outcome == CheckOutcome.Pass, c.Outcome == CheckOutcome.Warning, c.Outcome == CheckOutcome.Fail,
        c.Outcome switch { CheckOutcome.Pass => "Passed", CheckOutcome.Warning => "Needs attention", _ => "Failed" }))];

    public string Summary => _laptop.Support.Checks.Count == 0 ? "Checking your laptop…"
        : !_laptop.IsExcalibur ? "Hilt cannot control this computer, so it sends nothing to it."
        : !_laptop.Support.Monitoring ? "The laptop's firmware does not answer. Hilt keeps trying by itself."
        : _laptop.NeedsUnlock ? "Some controls are locked because this exact setup has not been confirmed."
        : !_laptop.CanSetPower ? "Lighting and sensors work here. Power modes stay off."
        : "Everything Hilt needs is working.";

    public bool NeedsUnlock => _laptop.NeedsUnlock;
    public bool CanLockAgain => _laptop.Settings.Unlocked;
    public bool IsIdle => !_busy;

    public string CopyLabel { get => _copyLabel; private set => Set(ref _copyLabel, value); }

    public string ReportText => Report.Create(_laptop);

    public async Task ShowCopiedAsync()
    {
        CopyLabel = "Copied";
        await Task.Delay(2000);
        CopyLabel = "Copy report";
    }

    public void ShowState() => RaiseAll();

    private async Task RunAgainAsync()
    {
        if (_busy) return;
        _busy = true;
        Raise(nameof(IsIdle));
        await _run(_laptop.CheckAgainAsync);
        _busy = false;
        RaiseAll();
    }
}
