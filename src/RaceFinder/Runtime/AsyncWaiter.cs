namespace RaceFinder.Runtime;

/// <summary>
/// A <c>SemaphoreSlim.WaitAsync</c> that found no free permit. Its task stays pending until a release
/// gives it a permit, or its timeout takes it off the queue.
/// </summary>
/// <param name="Token">What the runtime completes when the waiter gets its permit, such as its <c>TaskCompletionSource</c>.</param>
/// <param name="Thread">The thread that called <c>WaitAsync</c>; it is named as the permit's holder.</param>
/// <param name="Site">Where <c>WaitAsync</c> was called.</param>
public sealed record AsyncWaiter(object Token, ManagedThread Thread, string Site);
