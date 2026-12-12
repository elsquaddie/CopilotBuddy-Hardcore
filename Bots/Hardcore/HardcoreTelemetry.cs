using System.Diagnostics;
using System.Numerics;
using Styx;
using Styx.Helpers;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

namespace Bots.Hardcore;

internal sealed class HardcoreTelemetry
{
    private record Recent(WoWPoint Point, double Distance, double When, bool Standing, bool InSight, double PlayerSpeed,
        double? AggroRange, double RangeExpires);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Dictionary<ulong, Recent> _recent = [];
    private Dictionary<ulong, Recent> _beforeAggro = [];
    private readonly Dictionary<ulong, bool> _preCombatHostility = new();
    private bool _inCombat;
    private double? _contactAt;
    private uint _map;
    private ulong _player;
    public double Now => _clock.Elapsed.TotalSeconds;
    public LocalPlayer Me { get; private set; } = null!;
    public IReadOnlyList<WoWUnit> ScannedUnits { get; private set; } = [];
    public WoWUnit[] Nearby { get; private set; } = [];
    public WoWUnit[] PotentialAssistants { get; private set; } = [];
    public SocialMob[] SocialMobs { get; private set; } = [];
    public WoWUnit[] Engaged { get; private set; } = [];
    public ThreatTrack[] Tracks { get; private set; } = [];
    public bool ChangedMap { get; private set; }
    public bool Busy => Engaged.Length > 0 || Me.IsActuallyInCombat || Me.Combat;

    public bool Read()
    {
        if (!StyxWoW.IsInWorld || StyxWoW.Me is not { IsValid: true } me || !Valid(me.Location)) return false;
        Me = me;
        ChangedMap = _player != me.Guid || _map != me.MapId;
        if (ChangedMap)
        {
            _recent.Clear(); _beforeAggro.Clear(); _preCombatHostility.Clear(); _inCombat = false; _contactAt = null;
            (_map, _player) = (me.MapId, me.Guid);
        }
        double now = Now;
        var units = ObjectManager.GetObjectsOfType<WoWUnit>(true, false)
            .Where(u => u.IsValid && u.Guid != me.Guid && !u.Dead && Valid(u.Location)).ToArray();
        ScannedUnits = units;
        Engaged = units.Where(u => !u.IsFriendly && u.Combat && (u.CurrentTargetGuid == me.Guid || (me.Combat && u.Aggro))).ToArray();
        PotentialAssistants = units.Where(u => u is not WoWPlayer && u.Attackable && !u.IsFriendly &&
            u.Distance2DSqr <= 190 * 190).ToArray();
        SocialMobs = PotentialAssistants.Select(ReadSocialMob).ToArray();
        var next = new Dictionary<ulong, Recent>();
        var nearby = new List<WoWUnit>();
        var tracks = new List<ThreatTrack>();
        var position = me.Location;
        int playerLevel = me.Level;
        bool stealthed = me.IsStealthed;
        for (int i = 0; i < PotentialAssistants.Length; i++)
        {
            var mob = SocialMobs[i];
            if (!mob.Hostile) continue;
            var u = PotentialAssistants[i];
            nearby.Add(u);
            var p = u.Location;
            Vector2? speed = null;
            if (_recent.TryGetValue(u.Guid, out var old) && now - old.When is >= .04 and <= .75)
            {
                var candidate = (mob.Position - XY(old.Point)) / (float)(now - old.When);
                if (candidate.LengthSquared() <= 20 * 20) speed = candidate;
            }
            if (!speed.HasValue && !u.IsMoving) speed = Vector2.Zero;
            bool seen = Math.Abs(position.Z - p.Z) <= 2.5f && position.Distance2D(p) <= 70 && u.InLineOfSpellSight;
            var distance = position.Distance2D(p);
            double? range = null;
            double expires = 0;
            int level = u.Level;
            if (RadiusBook.CanEstimate(distance, playerLevel, level, u.Elite, stealthed))
            {
                if (old != null && now < old.RangeExpires)
                {
                    range = old.AggroRange;
                    expires = old.RangeExpires;
                }
                else
                {
                    if (u.GetCachedInfo(out var info) && info.Rank == (int)WoWUnitClassificationType.Normal)
                        range = u.MyAggroRange;
                    expires = now + 2;
                }
            }
            next[u.Guid] = new(p, distance, now, !u.IsMoving, seen, me.MovementInfo.CurrentSpeed, range, expires);
            tracks.Add(new(mob.Guid, mob.Entry, level, mob.Position, speed, range));
        }
        if (!_inCombat && Busy)
        {
            _beforeAggro = _recent;
            _contactAt = now;
        }
        if (!Busy)
        {
            _beforeAggro = [];
            _contactAt = null;
            _preCombatHostility.Clear();
            foreach (var mob in SocialMobs) _preCombatHostility[mob.Guid] = mob.Hostile;
        }
        _inCombat = Busy;
        _recent = next;
        Nearby = nearby.ToArray();
        Tracks = tracks.ToArray();
        return true;
    }

    // Operator walks up to a stationary isolated mob without attacking. Do not learn from routine combat.
    public RadiusSample? TryObserve()
    {
        if (_contactAt is not { } at || Now - at > .6 || Engaged.Length != 1 || Me.IsCasting ||
            Me.IsAutoAttacking || !Me.IsMoving || Me.Mounted || Me.IsSwimming || Me.IsFalling)
            return null;
        var mob = Engaged[0];
        if (mob.Elite || mob.Level <= 0 || !_beforeAggro.TryGetValue(mob.Guid, out var previous) ||
            !_recent.TryGetValue(mob.Guid, out var current) || PotentialAssistants.Any(u => u.Guid != mob.Guid && u.Distance2D < 50))
            return null;
        double gap = current.When - previous.When;
        if (!previous.Standing || !previous.InSight || !current.InSight || previous.Distance - current.Distance < .05 ||
            previous.PlayerSpeed < 1 || gap is <= 0 or > .8 || previous.Point.Distance2D(current.Point) > 3)
            return null;
        _contactAt = null;
        return new(Me.MapId, mob.Entry, mob.Level - Me.Level, previous.Distance, current.Distance,
            Math.Clamp(previous.PlayerSpeed + Math.Max(3, mob.MovementInfo.RunSpeed), 4, 22),
            Math.Clamp(gap + StyxWoW.WoWClient.Latency * .002 + .1, .15, 1.5));
    }

    public static Vector2 XY(WoWPoint p) => new(p.X, p.Y);
    public bool? ScannerSees(WoWUnit unit) => _recent.TryGetValue(unit.Guid, out var sample) ? sample.InSight : null;
    public bool WasHostile(WoWUnit unit) => _preCombatHostility.TryGetValue(unit.Guid, out bool hostile) ? hostile : unit.IsHostile;
    public static SocialMob ReadSocialMob(WoWUnit u) => new(u.Guid, u.Entry, u.FactionId, XY(u.Location), u.IsHostile);
    public static bool Valid(WoWPoint p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z) && p != WoWPoint.Zero;
}
