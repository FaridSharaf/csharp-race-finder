namespace RaceFinder;

/// <summary>
/// Assertions for test programs. A failed check is reported as FAIL_EXCEPTION.
/// </summary>
public static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition)
        {
            throw new CheckFailedException(message);
        }
    }
}

public sealed class CheckFailedException(string message) : Exception(message);
