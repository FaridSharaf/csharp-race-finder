using System.Runtime.CompilerServices;
using RaceFinder.Log;
using RaceFinder.Programs.Buggy;
using RaceFinder.Programs.Correct;

namespace RaceFinder.Tests.Programs;

/// <summary>A buggy program, what it should end as, and whether only PCT is expected to find it.</summary>
internal sealed record BuggyProgram(Func<IConcurrentProgram> Factory, OutcomeKind Expected, bool PctOnly = false)
{
    /// <summary>The search its golden log and replay tests use.</summary>
    public SearchKind Search => PctOnly ? SearchKind.Pct : SearchKind.Random;
}

/// <summary>The programs of Milestones 1 and 2, by name, so test cases read well in the output.</summary>
internal static class Catalog
{
    public const int Seed = 42;
    public const int MaxRuns = 10_000;

    /// <summary>A correct program has to pass this many runs under each search; PCT runs are fewer, to keep the suite quick.</summary>
    public static int CorrectRuns(SearchKind search) => search == SearchKind.Pct ? 2_000 : MaxRuns;

    public static readonly IReadOnlyDictionary<string, BuggyProgram> Buggy =
        new Dictionary<string, BuggyProgram>
        {
            [nameof(LostUpdate)] = new(() => new LostUpdate(), OutcomeKind.FailException),
            [nameof(CheckThenAct)] = new(() => new CheckThenAct(), OutcomeKind.FailException),
            [nameof(LockOrderDeadlock)] = new(() => new LockOrderDeadlock(), OutcomeKind.FailDeadlock),
            [nameof(PulseWrongThread)] = new(() => new PulseWrongThread(), OutcomeKind.FailDeadlock),
            [nameof(PublishBeforeInit)] = new(() => new PublishBeforeInit(), OutcomeKind.FailException),
            [nameof(LockScopeDeadlock)] = new(() => new LockScopeDeadlock(), OutcomeKind.FailDeadlock),
            [nameof(MixedDeadlock)] = new(() => new MixedDeadlock(), OutcomeKind.FailDeadlock),
            [nameof(SemaphoreLeak)] = new(() => new SemaphoreLeak(), OutcomeKind.FailDeadlock),
            [nameof(ReadThenWrite)] = new(() => new ReadThenWrite(), OutcomeKind.FailException),
            [nameof(LostSignal)] = new(() => new LostSignal(), OutcomeKind.FailDeadlock),
            [nameof(SleepToStart)] = new(() => new SleepToStart(), OutcomeKind.FailException),
            [nameof(TimerRace)] = new(() => new TimerRace(), OutcomeKind.FailException),
            [nameof(DeepOrder)] = new(() => new DeepOrder(), OutcomeKind.FailException, PctOnly: true),
        };

    public static readonly IReadOnlyDictionary<string, Func<IConcurrentProgram>> Correct =
        new Dictionary<string, Func<IConcurrentProgram>>
        {
            [nameof(InterlockedCounter)] = () => new InterlockedCounter(),
            [nameof(AtomicBooking)] = () => new AtomicBooking(),
            [nameof(OrderedLocks)] = () => new OrderedLocks(),
            [nameof(BoundedBuffer)] = () => new BoundedBuffer(),
            [nameof(SafePublication)] = () => new SafePublication(),
            [nameof(LockScopeOrdered)] = () => new LockScopeOrdered(),
            [nameof(MixedOrdered)] = () => new MixedOrdered(),
            [nameof(SemaphoreFinally)] = () => new SemaphoreFinally(),
            [nameof(UpgradeableCache)] = () => new UpgradeableCache(),
            [nameof(CountedSignal)] = () => new CountedSignal(),
            [nameof(JoinToStart)] = () => new JoinToStart(),
            [nameof(TimerLocked)] = () => new TimerLocked(),
            [nameof(DeepOrderLocked)] = () => new DeepOrderLocked(),
        };

    public static TheoryData<string> BuggyNames => new(Buggy.Keys);

    public static TheoryData<string> CorrectNames => new(Correct.Keys);

    /// <summary>Every buggy program under each search that should find it.</summary>
    public static TheoryData<string, SearchKind> BuggyCases
    {
        get
        {
            var data = new TheoryData<string, SearchKind>();
            foreach (var (name, program) in Buggy)
            {
                if (!program.PctOnly)
                {
                    data.Add(name, SearchKind.Random);
                }

                data.Add(name, SearchKind.Pct);
            }

            return data;
        }
    }

    /// <summary>Every correct program under both searches.</summary>
    public static TheoryData<string, SearchKind> CorrectCases
    {
        get
        {
            var data = new TheoryData<string, SearchKind>();
            foreach (var name in Correct.Keys)
            {
                data.Add(name, SearchKind.Random);
                data.Add(name, SearchKind.Pct);
            }

            return data;
        }
    }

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

    protected ExploreOptions OptionsFor(SearchKind search) => Options with { Search = search };

    public void Dispose()
    {
        if (KeepUnder is null && Directory.Exists(Logs))
        {
            Directory.Delete(Logs, recursive: true);
        }

        GC.SuppressFinalize(this);
    }
}
