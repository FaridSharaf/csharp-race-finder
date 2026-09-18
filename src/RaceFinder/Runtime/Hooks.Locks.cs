using System.Runtime.CompilerServices;

// The model keys every object as object. Passing a Lock that way is fine here: it's only an identity,
// never used with the lock statement.
#pragma warning disable CS9216

namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>Replaces <c>Lock.Enter()</c>. A scheduling point, enabled when the model says the lock is free.</summary>
    public static void LockEnter(Lock lockObject, string site)
    {
        ArgumentNullException.ThrowIfNull(lockObject);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            lockObject.Enter();
            return;
        }

        var step = run.Schedule(me, m => Operation.LockEnter(m.LockOf(lockObject), site));
        lockObject.Enter();
        run.Completed(me, step);
    }

    /// <summary>Replaces <c>Lock.EnterScope()</c>, which is what <c>lock</c> on a <c>Lock</c> compiles to.</summary>
    public static Lock.Scope LockEnterScope(Lock lockObject, string site)
    {
        ArgumentNullException.ThrowIfNull(lockObject);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return lockObject.EnterScope();
        }

        var step = run.Schedule(me, m => Operation.LockEnter(m.LockOf(lockObject), site));
        var scope = lockObject.EnterScope();
        run.Completed(me, step);
        return scope;
    }

    /// <summary>
    /// Replaces <c>Lock.TryEnter()</c>: always enabled, false if another thread owns the lock. The timed
    /// overloads wait on the virtual clock, like <c>Monitor.TryEnter</c>.
    /// </summary>
    public static bool LockTryEnter(Lock lockObject, string site) => TryEnterLock(lockObject, 0, site);

    public static bool LockTryEnter(Lock lockObject, int millisecondsTimeout, string site)
    {
        CheckTimeout(millisecondsTimeout, nameof(millisecondsTimeout));
        return TryEnterLock(lockObject, millisecondsTimeout, site);
    }

    public static bool LockTryEnter(Lock lockObject, TimeSpan timeout, string site) =>
        TryEnterLock(lockObject, Milliseconds(timeout, nameof(timeout)), site);

    /// <summary>Replaces <c>Lock.Exit()</c>. Not a scheduling point.</summary>
    public static void LockExit(Lock lockObject, string site)
    {
        ArgumentNullException.ThrowIfNull(lockObject);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            lockObject.Exit();
            return;
        }

        if (run.IsAborting && !lockObject.IsHeldByCurrentThread)
        {
            return;
        }

        lockObject.Exit();
        run.Note(me, m => m.LockExit(me, lockObject, site));
    }

    /// <summary>
    /// Replaces <c>Lock.Scope.Dispose()</c>, the exit at the end of a <c>lock</c> block. The scope
    /// doesn't say which lock it holds, so its private field is read with an unsafe accessor.
    /// </summary>
    public static void LockScopeDispose(ref Lock.Scope scope, string site)
    {
        if (Scheduler.Current is not { Run: { } run } me)
        {
            scope.Dispose();
            return;
        }

        Lock? lockObject;
        try
        {
            lockObject = ScopeLock(ref scope);
        }
        catch (MissingFieldException)
        {
            scope.Dispose();
            run.ToolFailure($"Lock.Scope has no _lockObj field in this version of .NET, so the lock exited at {site} can't be followed");
            throw new RunAbortedException();
        }

        scope.Dispose();
        if (lockObject is not null)
        {
            run.Note(me, m => m.LockExit(me, lockObject, site));
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lockObj")]
    private static extern ref Lock? ScopeLock(ref Lock.Scope scope);

    private static bool TryEnterLock(Lock lockObject, int millisecondsTimeout, string site)
    {
        ArgumentNullException.ThrowIfNull(lockObject);
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return lockObject.TryEnter(millisecondsTimeout);
        }

        var step = run.Schedule(me, m => Operation.LockTry(m.LockOf(lockObject), site, millisecondsTimeout));
        if (!step.Result)
        {
            return false;
        }

        Expect(run, lockObject.TryEnter(), $"the Lock entered at {site} was held although the model said it was free");
        run.Completed(me, step);
        return true;
    }

    /// <summary>
    /// After the model said an operation can go ahead, its real call must not have to wait. If it would,
    /// something outside rewritten code changed the object, and the run can't be trusted any more.
    /// </summary>
    private static void Expect(Scheduler run, bool wentAhead, string problem)
    {
        if (!wentAhead)
        {
            run.ToolFailure(problem + ", so something outside rewritten code must have used it");
            throw new RunAbortedException();
        }
    }
}
