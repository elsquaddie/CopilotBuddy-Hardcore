using TreeSharp;

namespace Bots.Hardcore;

/// <summary>Rechecks the guard even while a quest coroutine is still Running.</summary>
internal sealed class PreemptiveRoot(Func<RunStatus> guard, Composite quest) : Composite
{
    private bool _questRunning;

    protected override IEnumerable<RunStatus> Execute(object context)
    {
        while (true)
        {
            if (guard() == RunStatus.Failure)
            {
                if (!_questRunning) quest.Start(context);
                _questRunning = quest.Tick(context) == RunStatus.Running;
            }
            else AbortQuest(context);
            yield return RunStatus.Running;
        }
    }

    private void AbortQuest(object context)
    {
        if (!_questRunning) return;
        try { quest.Stop(context); }
        finally { _questRunning = false; }
    }

    public override void Stop(object context)
    {
        try { AbortQuest(context); }
        finally { base.Stop(context); }
    }
}
