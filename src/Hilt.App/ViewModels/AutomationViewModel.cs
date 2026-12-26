using Hilt.Core.Control;
using Hilt.Core.Firmware;
using Hilt.Core.Host;

namespace Hilt.App.ViewModels;

public sealed record Option<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

public sealed class AutomationViewModel : Observable
{
    private readonly LaptopController _laptop;
    private readonly Func<Func<Task>, Task> _run;
    private bool _enabled;

    public AutomationViewModel(LaptopController laptop, Func<Func<Task>, Task> run)
    {
        _laptop = laptop;
        _run = run;
        _enabled = laptop.Settings.Automation;
        PluggedIn = new RuleViewModel(laptop.Settings.PluggedIn, Apply);
        OnBattery = new RuleViewModel(laptop.Settings.OnBattery, Apply);
    }

    public RuleViewModel PluggedIn { get; }
    public RuleViewModel OnBattery { get; }

    public bool Enabled
    {
        get => _enabled;
        set { if (Set(ref _enabled, value)) Apply(); }
    }

    public void ShowDisplay(DisplayState? display)
    {
        PluggedIn.ShowRates(display);
        OnBattery.ShowRates(display);
    }

    private void Apply() => _ = _run(() => _laptop.SetAutomationAsync(_enabled, PluggedIn.Rule, OnBattery.Rule));
}

public sealed class RuleViewModel(PowerRule rule, Action changed) : Observable
{
    private static readonly Option<PowerMode?> KeepMode = new(null, "Leave as it is");
    private static readonly Option<int?> KeepRate = new(null, "Leave as it is");

    public PowerRule Rule { get; private set; } = rule;

    public IReadOnlyList<Option<PowerMode?>> Modes { get; } =
        [KeepMode, .. ModeText.All.Select(m => new Option<PowerMode?>(m, ModeText.Name(m)))];

    public IReadOnlyList<Option<int?>> Rates { get; private set; } =
        rule.RefreshRate is { } r ? [KeepRate, new(r, $"{r} Hz")] : [KeepRate];

    public Option<PowerMode?>? Mode
    {
        get => Modes.First(m => m.Value == Rule.Mode);
        set { if (value is not null) Update(Rule with { Mode = value.Value }); }
    }

    public Option<int?>? Rate
    {
        get => Rates.First(m => m.Value == Rule.RefreshRate);
        set { if (value is not null) Update(Rule with { RefreshRate = value.Value }); }
    }

    public bool LightsOff
    {
        get => Rule.LightsOff;
        set => Update(Rule with { LightsOff = value });
    }

    public void ShowRates(DisplayState? display)
    {
        if (display is null) return;
        // A saved rate stays listed even if the screen does not offer it right now.
        var rates = display.Available.Concat(Rule.RefreshRate is { } saved ? [saved] : []).Distinct().Order();
        Option<int?>[] next = [KeepRate, .. rates.Select(r => new Option<int?>(r, $"{r} Hz"))];
        if (next.SequenceEqual(Rates)) return;
        Rates = next;
        Raise(nameof(Rates));
        Raise(nameof(Rate));
    }

    private void Update(PowerRule next)
    {
        if (next == Rule) return;
        Rule = next;
        RaiseAll();
        changed();
    }
}
