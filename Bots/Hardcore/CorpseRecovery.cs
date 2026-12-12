namespace Bots.Hardcore;

internal enum CorpseRecoveryAction { Wait, Release, Approach, Retrieve, Expired }

internal sealed class CorpseRecovery(double startedAt)
{
    private double _nextRelease, _nextMoveOrRetrieve;

    public CorpseRecoveryAction Choose(double now, bool ghost, bool corpseKnown, bool inRange, bool readyToRetrieve)
    {
        if (now - startedAt >= 600) return CorpseRecoveryAction.Expired;
        if (!ghost)
        {
            if (now < _nextRelease) return CorpseRecoveryAction.Wait;
            _nextRelease = now + 8;
            return CorpseRecoveryAction.Release;
        }

        if (!corpseKnown || now < _nextMoveOrRetrieve) return CorpseRecoveryAction.Wait;
        if (!inRange)
        {
            _nextMoveOrRetrieve = now + 1;
            return CorpseRecoveryAction.Approach;
        }
        if (!readyToRetrieve) return CorpseRecoveryAction.Wait;
        _nextMoveOrRetrieve = now + 3;
        return CorpseRecoveryAction.Retrieve;
    }
}
