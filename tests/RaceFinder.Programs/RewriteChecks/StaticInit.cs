namespace RaceFinder.Programs.RewriteChecks;

/// <summary>
/// A static constructor that takes a lock and touches a volatile field. Nothing inside it may be
/// scheduled: type initialization holds a runtime lock another thread could block on for real.
/// </summary>
public sealed class StaticInit : IConcurrentProgram
{
    public void Run()
    {
        var a = Threads.Start(() => Check.That(Table.Size == 4, "table size"));
        var b = Threads.Start(() => Check.That(Table.Size == 4, "table size"));
        Threads.Join(a, b);
    }

    private static class Table
    {
        private static readonly object Lock = new();
        private static volatile int s_size;

        static Table()
        {
            lock (Lock)
            {
                s_size = 4;
            }
        }

        public static int Size => s_size;
    }
}
