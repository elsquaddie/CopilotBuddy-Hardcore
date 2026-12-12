using Styx.Logic.Pathing;
using Styx.Logic.POI;
using Styx.WoWInternals;
using TreeSharp;

namespace Bots.Hardcore;

public partial class HardcoreQuestBot
{
    private const float CorpseRetrieveRange = 28;
    private CorpseRecovery? _corpseRecovery;
    private double _nextCorpseReposition;

    private RunStatus RecoverAtCorpse()
    {
        var me = _scene.Me;
        if (me.IsInInstance) return Halt("corpse recovery needs an outdoor route to the body");
        if (_corpseRecovery == null)
        {
            _corpseRecovery = new(_scene.Now);
            _nextCorpseReposition = 0;
            _pendingPull = _repositionTarget = _openerTarget = _prioritizedLoot = 0;
            _recentLoot.Clear();
            WoWMovement.MoveStop();
            BotPoi.Clear("Playerbots: corpse recovery");
            ResetTravel();
        }

        bool ghost = me.IsGhost;
        var corpse = ghost ? me.CorpsePoint : WoWPoint.Zero;
        bool corpseKnown = corpse != WoWPoint.Zero && HardcoreTelemetry.Valid(corpse);
        bool inRange = corpseKnown && me.Location.Distance(corpse) <= CorpseRetrieveRange;
        var here = HardcoreTelemetry.XY(me.Location);
        bool clear = inRange && Clear([new(here, 0), new(here, 2)], NoTarget);
        bool ready = clear && !me.IsMoving && !me.IsFalling &&
            Lua.GetReturnVal<bool>("return GetCorpseRecoveryDelay() == 0", 0);

        switch (_corpseRecovery.Choose(_scene.Now, ghost, corpseKnown, inRange, ready))
        {
            case CorpseRecoveryAction.Release:
                Status("releasing spirit for a return to the corpse");
                Lua.DoString("RepopMe()");
                break;
            case CorpseRecoveryAction.Approach:
                if (StepTo(corpse, _scene.Tracks.Select(track => track.Guid).ToHashSet(), allowJump: false))
                    Status("returning to the corpse");
                else Status("waiting for a verified ghost route to the corpse");
                break;
            case CorpseRecoveryAction.Retrieve:
                Status("requesting resurrection at the corpse");
                Lua.DoString("RetrieveCorpse()");
                break;
            case CorpseRecoveryAction.Expired:
                return Halt("corpse recovery timed out");
            default:
                if (inRange && !clear && _scene.Now >= _nextCorpseReposition)
                {
                    _nextCorpseReposition = _scene.Now + 2;
                    var blocker = Corridor.Blocker([new(here, 0), new(here, 2)], _scene.Tracks,
                        _book, me.MapId, me.Level, NoTarget, _options.UnknownRadius);
                    if (blocker.HasValue && GetUnit(blocker.Value) is { } threat &&
                        EscapePoint(NoTarget, threat) is { } safe && safe.Distance(corpse) <= CorpseRetrieveRange &&
                        MoveVerifiedStep(safe, allowJump: false)) break;
                }
                if (clear && me.IsMoving) WoWMovement.MoveStop();
                Status(inRange ? "waiting for a safe resurrection at the corpse" : "waiting for corpse recovery state");
                break;
        }
        return RunStatus.Success;
    }
}
