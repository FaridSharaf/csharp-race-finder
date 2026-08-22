namespace RaceFinder.Runtime;

public static partial class Hooks
{
    /// <summary>
    /// Called just before a read of a <c>volatile</c> field, or a <c>Volatile.Read</c>. A scheduling point.
    /// </summary>
    /// <param name="obj">The object that owns the field; null for a static field, a struct field, or an unknown owner.</param>
    /// <param name="field">The field's full name, for example <c>RaceFinder.Programs.Buggy.LostUpdate._count</c>.</param>
    public static void VolatileRead(object? obj, string field, string site) => Access(obj, field, write: false, site);

    /// <summary>Called just before a write of a <c>volatile</c> field, or a <c>Volatile.Write</c>. A scheduling point.</summary>
    public static void VolatileWrite(object? obj, string field, string site) => Access(obj, field, write: true, site);

    /// <summary>Called just before an <c>Interlocked</c> call. A scheduling point; the call itself stays.</summary>
    public static void Atomic(string field, string site)
    {
        if (Scheduler.Current is { Run: { } run } me)
        {
            run.Schedule(me, _ => Operation.Atomic(field, site));
        }
    }

    private static void Access(object? obj, string field, bool write, string site)
    {
        if (Scheduler.Current is not { Run: { } run } me)
        {
            return;
        }

        run.Schedule(me, m =>
        {
            int? id = obj is null ? null : m.ObjectId(obj);
            return write ? Operation.VolatileWrite(field, id, site) : Operation.VolatileRead(field, id, site);
        });
    }
}
