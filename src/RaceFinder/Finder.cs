using RaceFinder.Log;
using RaceFinder.Runtime;

namespace RaceFinder;

/// <summary>
/// The entry point: explore many thread orders of a program.
/// The program's assembly must have been rewritten, so its thread operations reach the scheduler.
/// </summary>
public static class Finder
{
    /// <summary>
    /// Runs the program under different thread orders until one fails, or <see cref="ExploreOptions.MaxRuns"/>
    /// runs have passed. The order of run <c>k</c> comes from the <c>k</c>-th number drawn from
    /// <c>new Random(seed)</c>, so the same seed always tries the same orders. The first run that doesn't
    /// pass, a tool error included, stops the exploration and is written to a log file.
    /// </summary>
    /// <param name="factory">Makes a fresh instance for each run. It is called on thread T0.</param>
    public static RunResult Explore(Func<IConcurrentProgram> factory, ExploreOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(factory);
        options ??= new ExploreOptions();
        options.Validate();

        var program = new ProgramName(factory);
        var master = new Random(options.Seed);
        for (var run = 0; run < options.MaxRuns; run++)
        {
            var runSeed = master.Next();
            var report = Scheduler.Run(program.Factory, new RandomStrategy(runSeed), options.RunOptions);
            var log = new RunLog
            {
                Program = program.Name,
                Seed = options.Seed,
                Run = run,
                RunSeed = runSeed,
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
                return new RunResult(program.Name, options.Seed, run + 1, log, path);
            }
        }

        return new RunResult(program.Name, options.Seed, options.MaxRuns, null, null);
    }

    /// <summary><c>&lt;Type&gt;-seed&lt;seed&gt;-run&lt;k&gt;.log</c>, with the type's name without its namespace.</summary>
    public static string FileName(RunLog log)
    {
        var name = log.Program[(log.Program.LastIndexOf('.') + 1)..].Replace('+', '.');
        return $"{name}-seed{LogText.Int(log.Seed)}-run{LogText.Int(log.Run)}.log";
    }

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
