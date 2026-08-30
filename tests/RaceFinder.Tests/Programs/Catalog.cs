using System.Runtime.CompilerServices;
using RaceFinder.Programs.Buggy;
using RaceFinder.Programs.Correct;

namespace RaceFinder.Tests.Programs;

/// <summary>The 10 Milestone 1 programs, by name, so test cases read well in the output.</summary>
internal static class Catalog
{
    public const int Seed = 42;
    public const int MaxRuns = 10_000;

    public static readonly IReadOnlyDictionary<string, (Func<IConcurrentProgram> Factory, OutcomeKind Expected)> Buggy =
        new Dictionary<string, (Func<IConcurrentProgram>, OutcomeKind)>
        {
            [nameof(LostUpdate)] = (() => new LostUpdate(), OutcomeKind.FailException),
            [nameof(CheckThenAct)] = (() => new CheckThenAct(), OutcomeKind.FailException),
            [nameof(LockOrderDeadlock)] = (() => new LockOrderDeadlock(), OutcomeKind.FailDeadlock),
            [nameof(PulseWrongThread)] = (() => new PulseWrongThread(), OutcomeKind.FailDeadlock),
            [nameof(PublishBeforeInit)] = (() => new PublishBeforeInit(), OutcomeKind.FailException),
        };

    public static readonly IReadOnlyDictionary<string, Func<IConcurrentProgram>> Correct =
        new Dictionary<string, Func<IConcurrentProgram>>
        {
            [nameof(InterlockedCounter)] = () => new InterlockedCounter(),
            [nameof(AtomicBooking)] = () => new AtomicBooking(),
            [nameof(OrderedLocks)] = () => new OrderedLocks(),
            [nameof(BoundedBuffer)] = () => new BoundedBuffer(),
            [nameof(SafePublication)] = () => new SafePublication(),
        };

    public static TheoryData<string> BuggyNames => new(Buggy.Keys);

    public static TheoryData<string> CorrectNames => new(Correct.Keys);

    /// <summary>The Golden folder in the source tree, not the copy in the build output, so it can be updated.</summary>
    public static string GoldenDirectory => Path.Combine(SourceDirectory(), "..", "Golden");

    private static string SourceDirectory([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}

/// <summary>
/// Each test gets its own log folder. It is deleted afterwards, unless <c>RACEFINDER_LOG_DIR</c> is
/// set: then the folders are made under it and kept, so CI can upload the logs of a failed job.
/// </summary>
public abstract class ProgramTestBase : IDisposable
{
    private static readonly string? KeepUnder = Environment.GetEnvironmentVariable("RACEFINDER_LOG_DIR") is { Length: > 0 } dir ? dir : null;

    protected string Logs { get; } = Path.Combine(
        KeepUnder ?? Path.Combine(Path.GetTempPath(), "race-finder-tests"), Guid.NewGuid().ToString("N"));

    protected ExploreOptions Options => new() { Seed = Catalog.Seed, MaxRuns = Catalog.MaxRuns, LogDirectory = Logs };

    public void Dispose()
    {
        if (KeepUnder is null && Directory.Exists(Logs))
        {
            Directory.Delete(Logs, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}
