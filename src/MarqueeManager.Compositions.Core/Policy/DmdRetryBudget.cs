namespace MarqueeManager.Compositions.Core.Policy;

/// <summary>Bound repeated reopen cycles even if Open succeeds but the first frame fails.</summary>
public sealed class DmdRetryBudget
{
    private readonly Queue<long> _attempts = new();

    // Called under the DMD render lock with a monotonic millisecond clock.
    public bool TryStart(long now)
    {
        while (_attempts.Count > 0 && now - _attempts.Peek() >= 60000) _attempts.Dequeue();
        if (_attempts.Count >= 3) return false;
        _attempts.Enqueue(now);
        return true;
    }
}
