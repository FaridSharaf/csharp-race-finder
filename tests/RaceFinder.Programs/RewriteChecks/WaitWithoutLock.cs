namespace RaceFinder.Programs.RewriteChecks;

/// <summary>Calls Monitor.Wait without holding the lock: fails with SynchronizationLockException.</summary>
public sealed class WaitWithoutLock : IConcurrentProgram
{
    public void Run() => Monitor.Wait(new object());
}
