using Styx;
using Styx.Helpers;
using Styx.Logic.BehaviorTree;
using TreeSharp;

namespace Bots.Hardcore;

public sealed class HardcoreObserver : BotBase
{
    private HardcoreTelemetry _telemetry = new();
    private HardcoreSettings _settings = null!;
    private RadiusBook _book = null!;
    private readonly Composite _root = new TreeSharp.Action(_ => RunStatus.Success);
    public override string Name => "Hardcore - Observe Aggro";
    public override Composite Root => _root;
    public override PulseFlags PulseFlags => PulseFlags.Objects;

    public override void Start()
    {
        if (Styx.Plugins.PluginManager.Plugins?.Any(p => p.Enabled) == true)
            throw new HonorbuddyUnableToStartException("Disable all plugins before taking passive measurements.");
        _settings = HardcoreSettings.Load();
        _book = _settings.LoadBook();
        _telemetry = new();
        Logging.Write("[Hardcore] Observer: walk towards a single stationary hostile without attacking; keep walking until it notices you.");
    }

    public override void Pulse()
    {
        if (!_telemetry.Read()) return;
        if (_telemetry.Me.Dead || _telemetry.Me.IsGhost) { TreeRoot.Stop("Hardcore observer: player died"); return; }
        if (_telemetry.TryObserve() is not { } sample || !_book.Add(sample)) return;
        _settings.Save(_book);
        string radius = _book.Radius(sample.Map, sample.Entry, sample.LevelDelta)?.ToString("0.0") ?? "more samples needed";
        Logging.Write("[Hardcore] sample NPC {0}, level delta {1}: {2:0.0} -> {3:0.0} yd; planning radius: {4}",
            sample.Entry, sample.LevelDelta, sample.Clear, sample.Alert, radius);
    }
}
