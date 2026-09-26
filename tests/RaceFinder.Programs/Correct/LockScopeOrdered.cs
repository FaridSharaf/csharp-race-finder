namespace RaceFinder.Programs.Correct;

/// <summary>The fixed <c>LockScopeDeadlock</c>: every transfer takes the two <see cref="Lock"/>s in account order.</summary>
public sealed class LockScopeOrdered : IConcurrentProgram
{
    private readonly Account _checking = new(0, 100);
    private readonly Account _savings = new(1, 100);

    public void Run()
    {
        var a = new Thread(() => Transfer(_checking, _savings, 10));
        var b = new Thread(() => Transfer(_savings, _checking, 20));
        a.Start();
        b.Start();
        a.Join();
        b.Join();
        Check.That(_checking.Balance == 110 && _savings.Balance == 90, $"balances are {_checking.Balance} and {_savings.Balance}");
    }

    private static void Transfer(Account from, Account to, int amount)
    {
        var (first, second) = from.Number < to.Number ? (from, to) : (to, from);
        lock (first.Gate)
        {
            lock (second.Gate)
            {
                from.Balance -= amount;
                to.Balance += amount;
            }
        }
    }

    private sealed class Account(int number, int balance)
    {
        public int Number { get; } = number;

        public Lock Gate { get; } = new();

        public int Balance { get; set; } = balance;
    }
}
