namespace RaceFinder.Programs.Buggy;

/// <summary>
/// A transfer that takes two <see cref="Lock"/>s in the order of its arguments. Two transfers in
/// opposite directions can each take their first lock and wait forever for the other's.
/// </summary>
public sealed class LockScopeDeadlock : IConcurrentProgram
{
    private readonly Account _checking = new(100);
    private readonly Account _savings = new(100);

    public void Run()
    {
        var a = new Thread(() => Transfer(_checking, _savings, 10));
        var b = new Thread(() => Transfer(_savings, _checking, 20));
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_checking.Balance + _savings.Balance == 200, "money was lost");
    }

    private static void Transfer(Account from, Account to, int amount)
    {
        lock (from.Gate)
        {
            lock (to.Gate)
            {
                from.Balance -= amount;
                to.Balance += amount;
            }
        }
    }

    private sealed class Account(int balance)
    {
        public Lock Gate { get; } = new();

        public int Balance { get; set; } = balance;
    }
}
