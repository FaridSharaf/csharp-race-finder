using RaceFinder.Programs.Smoke;
using RaceFinder.Rewriter;

namespace RaceFinder.Tests;

public class SmokeTests
{
    [Fact]
    public void Smoke_program_runs_without_the_scheduler()
    {
        new TwoThreadsJoin().Run();
    }

    [Fact]
    public void Programs_assembly_and_its_pdb_are_copied_to_the_test_output()
    {
        var dll = typeof(TwoThreadsJoin).Assembly.Location;

        Assert.Equal(AppContext.BaseDirectory, Path.GetDirectoryName(dll) + Path.DirectorySeparatorChar);
        Assert.True(File.Exists(Path.ChangeExtension(dll, ".pdb")), "RaceFinder.Programs.pdb is missing");
    }

    [Fact]
    public void Rewriter_reads_the_programs_assembly()
    {
        var result = AssemblyRewriter.Rewrite(typeof(TwoThreadsJoin).Assembly.Location);

        Assert.EndsWith("no changes", result);
    }
}
