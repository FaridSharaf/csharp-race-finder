using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder;

/// <summary>
/// The entry points: explore many thread orders of a program, and replay a run from its log.
/// The program's assembly must have been rewritten, so its thread operations reach the scheduler.
/// </summary>
public static class Finder
{
    /// <summary>
    /// Runs the program under different thread orders until one fails, or <see cref="ExploreOptions.MaxRuns"/>
    /// runs have passed. The order of run <c>k</c> comes from the <c>k</c>-th number drawn from
    /// <c>new Random(seed)</c>, so the same seed always tries the same orders. The first run that doesn't
    /// pass, a tool error included, stops the exploration and is written to a log file. With a PCT search,
    /// run 0 is a random run, and run <c>k</c>'s step estimate is the most steps taken by runs 0 to <c>k - 1</c>;
    /// that depends only on the seed and the program, so the exploration is still the same every time.
    /// </summary>
    /// <param name="factory">Makes a fresh instance for each run. It is called on thread T0.</param>
    public static RunResult Explore(Func<IConcurrentProgram> factory, ExploreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        options ??= new ExploreOptions();
        options.Validate();

        var program = new ProgramName(factory);
        var master = new Random(options.Seed);
        var mostSteps = 0;
        for (var run = 0; run < options.MaxRuns; run++)
        {
            var runSeed = master.Next();
            var search = options.Search == SearchKind.Pct && run > 0 ? RunSearch.Pct(options.BugDepth, mostSteps) : RunSearch.Random;
            var report = Scheduler.Run(program.Factory, Strategy(search, runSeed), options.RunOptions);
            mostSteps = Math.Max(mostSteps, Math.Max(1, Steps(report.Events)));
            var log = new RunLog
            {
                Program = program.Name,
                Seed = options.Seed,
                Run = run,
                RunSeed = runSeed,
                Search = search,
                Outcome = report.Outcome,
                Events = report.Events,
            };

            var failed = report.Outcome.Kind != OutcomeKind.Pass;
            string? path = null;
            if (failed || options.WriteEveryRun)
            {
                path = Path.Combine(options.LogDirectory, FileName(log));
                LogWriter.WriteFile(log, path);
            }

            if (failed)
            {
                return new RunResult(program.Name, options.Seed, run + 1, log, path) { Deadlock = report.Deadlock };
            }
        }

        return new RunResult(program.Name, options.Seed, options.MaxRuns, null, null);
    }

    /// <summary>
    /// Runs the program once, making the same decisions as the logged run. Every event is checked
    /// against the log; the run is reproduced only if they all match and it ends the same way
    /// (kind, thread, exception type and site; the message may differ).
    /// </summary>
    public static ReplayResult Replay(Func<IConcurrentProgram> factory, RunLog log, RunOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(log);

        var program = new ProgramName(factory);
        var report = Scheduler.Run(program.Factory, new ReplayStrategy(log), options);

        if (program.Name != log.Program)
        {
            return new ReplayResult(ToolError($"the log is for {log.Program}, but the program is {program.Name}"), report.Events);
        }

        if (report.Outcome.Kind == OutcomeKind.ToolError || report.Outcome.SameAs(log.Outcome))
        {
            return new ReplayResult(report.Outcome, report.Events);
        }

        return new ReplayResult(
            ToolError($"replay ended as {LogText.FormatOutcome(report.Outcome)}, but the log ended as {LogText.FormatOutcome(log.Outcome)}"),
            report.Events);
    }

    /// <summary>
    /// The strategy a run was made with, from its <c>search</c> header and run seed. Running the program
    /// with it makes the run again; replaying the log is the surer way, since it also checks every event.
    /// </summary>
    public static IStrategy Strategy(RunSearch search, int runSeed)
    {
        ArgumentNullException.ThrowIfNull(search);
        return search.Kind switch
        {
            SearchKind.Random => new RandomStrategy(runSeed),
            SearchKind.Pct => new PctStrategy(runSeed, search.Depth, search.K),
            _ => throw new ArgumentOutOfRangeException(nameof(search), search, "unknown search"),
        };
    }

    /// <summary>The steps of a run, as PCT counts them: the scheduling decisions, one per pick of a thread.</summary>
    public static int Steps(IEnumerable<LogEvent> events) => events.Count(e => e.Choice?.Of is not null);

    /// <summary>Replays a log file written by <see cref="Explore"/>, here or on another machine.</summary>
    public static ReplayResult Replay(Func<IConcurrentProgram> factory, string logPath, RunOptions? options = null) =>
        Replay(factory, LogReader.ReadFile(logPath), options);

    /// <summary><c>&lt;Type&gt;-seed&lt;seed&gt;-run&lt;k&gt;.log</c>, with the type's name without its namespace.</summary>
    public static string FileName(RunLog log)
    {
        var name = log.Program[(log.Program.LastIndexOf('.') + 1)..].Replace('+', '.');
        return $"{name}-seed{LogText.Int(log.Seed)}-run{LogText.Int(log.Run)}.log";
    }

    private static Outcome ToolError(string message) => new(OutcomeKind.ToolError, Message: message);

    /// <summary>Wraps the factory to learn the program's type name from the instance it makes.</summary>
    private sealed class ProgramName(Func<IConcurrentProgram> factory)
    {
        // Stays "unknown" if the factory throws before making an instance.
        public string Name { get; private set; } = "unknown";

        public IConcurrentProgram Factory()
        {
            var program = factory() ?? throw new InvalidOperationException("the program factory returned null");
            Name = program.GetType().FullName ?? program.GetType().Name;
            return program;
        }
    }
}
