using RaceFinder.Log;

namespace RaceFinder.Tests.Log;

public class RunLogTests
{
    private const string Type = "RaceFinder.Programs.Buggy.LostUpdate";

    // The example from PLAN.md, section 5, with full type names and real tabs.
    private const string LostUpdateText =
        "race-finder-log 3\n" +
        "program\tRaceFinder.Programs.Buggy.LostUpdate\n" +
        "seed\t42\n" +
        "run\t3\n" +
        "run-seed\t1559595546\n" +
        "search\trandom\n" +
        "outcome\tFAIL_EXCEPTION T0 RaceFinder.CheckFailedException at RaceFinder.Programs.Buggy.LostUpdate.Run:29\n" +
        "message\tcount is 1, expected 2\n" +
        "\n" +
        "#\tthread\tevent\ttarget\tsite\tchoice\n" +
        "1\tT0\tSTART\tT1\tRaceFinder.Programs.Buggy.LostUpdate.Run:24\tof 1\n" +
        "2\tT0\tSTART\tT2\tRaceFinder.Programs.Buggy.LostUpdate.Run:25\tof 2\n" +
        "3\tT1\tBEGIN\t\t\tof 2\n" +
        "4\tT2\tBEGIN\t\t\tof 2\n" +
        "5\tT1\tVREAD\tRaceFinder.Programs.Buggy.LostUpdate._count @0\tRaceFinder.Programs.Buggy.LostUpdate.Increment:17\tof 2\n" +
        "6\tT2\tVREAD\tRaceFinder.Programs.Buggy.LostUpdate._count @0\tRaceFinder.Programs.Buggy.LostUpdate.Increment:17\tof 2\n" +
        "7\tT2\tVWRITE\tRaceFinder.Programs.Buggy.LostUpdate._count @0\tRaceFinder.Programs.Buggy.LostUpdate.Increment:17\tof 2\n" +
        "8\tT2\tEND\n" +
        "9\tT1\tVWRITE\tRaceFinder.Programs.Buggy.LostUpdate._count @0\tRaceFinder.Programs.Buggy.LostUpdate.Increment:17\tof 1\n" +
        "10\tT1\tEND\n" +
        "11\tT0\tJOIN\tT1\tRaceFinder.Programs.Buggy.LostUpdate.Run:26\tof 1\n" +
        "12\tT0\tJOIN\tT2\tRaceFinder.Programs.Buggy.LostUpdate.Run:27\tof 1\n";

    private static RunLog LostUpdateLog()
    {
        const string count = Type + "._count @0";
        const string increment = Type + ".Increment:17";
        return new RunLog
        {
            Program = Type,
            Seed = 42,
            Run = 3,
            RunSeed = 1559595546,
            Outcome = new Outcome(OutcomeKind.FailException, 0, "RaceFinder.CheckFailedException", Type + ".Run:29", "count is 1, expected 2"),
            Events =
            [
                new(0, EventKind.Start, "T1", Type + ".Run:24", Choice.Picked(1)),
                new(0, EventKind.Start, "T2", Type + ".Run:25", Choice.Picked(2)),
                new(1, EventKind.Begin, "", "", Choice.Picked(2)),
                new(2, EventKind.Begin, "", "", Choice.Picked(2)),
                new(1, EventKind.VRead, count, increment, Choice.Picked(2)),
                new(2, EventKind.VRead, count, increment, Choice.Picked(2)),
                new(2, EventKind.VWrite, count, increment, Choice.Picked(2)),
                new(2, EventKind.End, "", "", new Choice()),
                new(1, EventKind.VWrite, count, increment, Choice.Picked(1)),
                new(1, EventKind.End, "", "", new Choice()),
                new(0, EventKind.Join, "T1", Type + ".Run:26", Choice.Picked(1)),
                new(0, EventKind.Join, "T2", Type + ".Run:27", Choice.Picked(1)),
            ],
        };
    }

    private static RunLog WithOutcome(Outcome outcome, params LogEvent[] events) => new()
    {
        Program = "P",
        Seed = 1,
        Run = 0,
        RunSeed = -7,
        Outcome = outcome,
        Events = events,
    };

    private static void AssertSame(RunLog expected, RunLog actual)
    {
        Assert.Equal(expected.Program, actual.Program);
        Assert.Equal(expected.Seed, actual.Seed);
        Assert.Equal(expected.Run, actual.Run);
        Assert.Equal(expected.RunSeed, actual.RunSeed);
        Assert.Equal(expected.Search, actual.Search);
        Assert.Equal(expected.Outcome, actual.Outcome);
        Assert.Equal(expected.Events, actual.Events);
    }

    private static LogFormatException Rejects(string text) => Assert.Throws<LogFormatException>(() => LogReader.Parse(text));

    private static string Replace(string text, string from, string to)
    {
        Assert.Contains(from, text);
        return text.Replace(from, to);
    }

    [Fact]
    public void Writes_the_format_described_in_the_plan()
    {
        Assert.Equal(LostUpdateText, LogWriter.ToText(LostUpdateLog()));
    }

    [Fact]
    public void Reading_what_was_written_gives_the_same_log()
    {
        var log = LostUpdateLog();

        var read = LogReader.Parse(LogWriter.ToText(log));

        AssertSame(log, read);
        Assert.Equal(LogWriter.ToText(log), LogWriter.ToText(read));
    }

    [Fact]
    public void Windows_line_endings_are_accepted()
    {
        var read = LogReader.Parse(LostUpdateText.Replace("\n", "\r\n"));

        AssertSame(LostUpdateLog(), read);
    }

    [Fact]
    public void Blank_lines_at_the_end_are_ignored()
    {
        AssertSame(LostUpdateLog(), LogReader.Parse(LostUpdateText + "\n\n"));
    }

    [Fact]
    public void A_log_with_no_events_round_trips()
    {
        var log = WithOutcome(Outcome.Pass);

        AssertSame(log, LogReader.Parse(LogWriter.ToText(log)));
    }

    public static TheoryData<Outcome> Outcomes() =>
    [
        Outcome.Pass,
        new Outcome(OutcomeKind.FailException, 3, "System.InvalidOperationException", "A.B:7", "boom"),
        new Outcome(OutcomeKind.FailException, 0, "System.Exception"),
        new Outcome(OutcomeKind.FailDeadlock, Message: "T1 waits for @0 owned by T2"),
        new Outcome(OutcomeKind.FailStepLimit, Message: "more than 100000 events"),
        new Outcome(OutcomeKind.ToolError, 2, Message: "watchdog: T2 did not pause within 10 s"),
        new Outcome(OutcomeKind.ToolError, Message: ""),
    ];

    [Theory]
    [MemberData(nameof(Outcomes))]
    public void Every_outcome_round_trips(Outcome outcome)
    {
        var read = LogReader.Parse(LogWriter.ToText(WithOutcome(outcome)));

        Assert.Equal(outcome, read.Outcome);
    }

    public static TheoryData<Choice> Choices() =>
    [
        new Choice(),
        Choice.Picked(1),
        Choice.Picked(12),
        new Choice(Of: 2, Busy: true),
        new Choice(Of: 3, Timeout: true),
        new Choice(Wakes: 3),
        new Choice(Of: 2, Busy: true, Timeout: true, Wakes: 4),
        new Choice(Of: 2, Index: 0),
        new Choice(Inline: true),
        new Choice(Inline: false),
    ];

    [Theory]
    [MemberData(nameof(Choices))]
    public void Every_choice_round_trips(Choice choice)
    {
        var e = new LogEvent(1, EventKind.Pulse, "@2", "A.B:3", choice);

        var read = LogReader.Parse(LogWriter.ToText(WithOutcome(Outcome.Pass, e)));

        Assert.Equal(e, Assert.Single(read.Events));
    }

    [Fact]
    public void Every_event_kind_round_trips()
    {
        var events = Enum.GetValues<EventKind>().Select(k => new LogEvent(0, k, "@0", "A.B:1", Choice.Picked(1))).ToArray();

        var read = LogReader.Parse(LogWriter.ToText(WithOutcome(Outcome.Pass, events)));

        Assert.Equal(events, read.Events);
    }

    [Fact]
    public void Messages_with_tabs_newlines_and_backslashes_stay_on_one_line()
    {
        var message = "a\tb\nc\\d\r\\n";
        var text = LogWriter.ToText(WithOutcome(new Outcome(OutcomeKind.ToolError, Message: message)));

        Assert.Contains("message\ta\\tb\\nc\\\\d\\r\\\\n\n", text);
        Assert.Equal(message, LogReader.Parse(text).Outcome.Message);
    }

    [Fact]
    public void Files_are_utf8_without_a_byte_order_mark()
    {
        var path = Path.Combine(Path.GetTempPath(), "race-finder-tests", Guid.NewGuid() + ".log");
        try
        {
            var log = WithOutcome(new Outcome(OutcomeKind.ToolError, Message: "naïve café"));

            LogWriter.WriteFile(log, path);

            Assert.Equal((byte)'r', File.ReadAllBytes(path)[0]);
            AssertSame(log, LogReader.ReadFile(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Same_outcome_ignores_only_the_message()
    {
        var a = new Outcome(OutcomeKind.FailException, 0, "X", "A.B:1", "count is 1");

        Assert.True(a.SameAs(a with { Message = "count is 0" }));
        Assert.False(a.SameAs(a with { Site = "A.B:2" }));
        Assert.False(a.SameAs(a with { Thread = 1 }));
    }

    [Fact]
    public void Rejects_text_that_is_not_a_log()
    {
        var e = Rejects("hello\n");

        Assert.Equal(1, e.Line);
        Assert.Contains("not a race finder log", e.Problem);
    }

    [Fact]
    public void Rejects_an_empty_file()
    {
        Assert.Equal(1, Rejects("").Line);
    }

    [Fact]
    public void Rejects_another_version()
    {
        var e = Rejects(Replace(LostUpdateText, "race-finder-log 3", "race-finder-log 4"));

        Assert.Equal(1, e.Line);
        Assert.Contains("unsupported log version '4', this reader supports versions 1 to 3", e.Problem);
    }

    /// <summary>The same log as written by Milestone 1: version 1 has no search line.</summary>
    private static string Version1(string text) =>
        Replace(Replace(text, "race-finder-log 3\n", "race-finder-log 1\n"), "search\trandom\n", "");

    /// <summary>The same log as written by Milestone 2: only the version line differs.</summary>
    private static string Version2(string text) => Replace(text, "race-finder-log 3\n", "race-finder-log 2\n");

    [Fact]
    public void Reads_version_2_logs()
    {
        AssertSame(LostUpdateLog(), LogReader.Parse(Version2(LostUpdateText)));
    }

    [Theory]
    [InlineData("3\tT1\tBEGIN\t\t\tof 2", "3\tT1\tQUEUE\tT5 task @3\t\t", "unknown event 'QUEUE' in a version 2 log")]
    [InlineData("3\tT1\tBEGIN\t\t\tof 2", "3\tT1\tTWAIT\t@3\t\tof 2", "unknown event 'TWAIT' in a version 2 log")]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 index 0", "cannot read the choice 'of 1 index 0'")]
    [InlineData("Run:27\tof 1", "Run:27\tinline", "cannot read the choice 'inline'")]
    public void Version_2_logs_cannot_use_version_3_parts(string from, string to, string problem)
    {
        var e = Rejects(Replace(Version2(LostUpdateText), from, to));

        Assert.Contains(problem, e.Problem);
    }

    [Fact]
    public void Reads_version_1_logs_as_random_searches()
    {
        var read = LogReader.Parse(Version1(LostUpdateText));

        AssertSame(LostUpdateLog(), read);
        Assert.Equal(RunSearch.Random, read.Search);
        Assert.Equal(LostUpdateText, LogWriter.ToText(read));
    }

    [Theory]
    [InlineData("3\tT1\tBEGIN\t\t\tof 2", "3\tT1\tSLEEP\t0ms\t\tof 2", "unknown event 'SLEEP' in a version 1 log")]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 clock 5", "cannot read the choice 'of 1 clock 5'")]
    public void Version_1_logs_cannot_use_version_2_parts(string from, string to, string problem)
    {
        var e = Rejects(Replace(Version1(LostUpdateText), from, to));

        Assert.Contains(problem, e.Problem);
    }

    [Fact]
    public void Version_1_logs_cannot_have_a_search_line()
    {
        var e = Rejects(Replace(LostUpdateText, "race-finder-log 3", "race-finder-log 1"));

        Assert.Equal(6, e.Line);
        Assert.Contains("expected the 'outcome' header", e.Problem);
    }

    [Fact]
    public void Every_version_2_event_kind_and_the_clock_round_trip()
    {
        var events = Enum.GetValues<EventKind>()
            .Select((kind, i) => new LogEvent(i % 3, kind, kind == EventKind.Sleep ? "150ms" : "@" + i, "A.B:" + i, new Choice(Of: 2, Timeout: i % 2 == 0, Clock: i * 50L)))
            .Append(new LogEvent(1, EventKind.SRelease, "@2 +3", "A.B:9", new Choice()))
            .ToArray();
        var log = WithOutcome(Outcome.Pass, events);

        var text = LogWriter.ToText(log);
        var read = LogReader.Parse(text);

        AssertSame(log, read);
        Assert.Contains("\tSLEEP\t150ms\t", text);
        Assert.Contains("\tof 2 timeout clock 100\n", text);
        Assert.Contains("\tof 2 clock 0\n", LogWriter.ToText(WithOutcome(Outcome.Pass, new LogEvent(0, EventKind.Wake, "@0", "A.B:1", new Choice(Of: 2, Clock: 0)))));
    }

    [Fact]
    public void Every_version_3_event_kind_and_choice_round_trips()
    {
        var log = WithOutcome(
            Outcome.Pass,
            new LogEvent(0, EventKind.Queue, "T5 task @3", "A.Run:4", new Choice()),
            new LogEvent(1, EventKind.Cont, "task @3", "A.Load:9", new Choice(Inline: true)),
            new LogEvent(1, EventKind.Cont, "task @4", "A.Load:9", new Choice(Inline: false)),
            new LogEvent(0, EventKind.TWait, "@3", "A.Run:5", new Choice(Of: 2, Timeout: true, Clock: 100)),
            new LogEvent(0, EventKind.TWaitAll, "@3 @4", "A.Run:6", Choice.Picked(1)),
            new LogEvent(0, EventKind.TWaitAny, "@3 @4", "A.Run:7", new Choice(Of: 2, Index: 1)),
            new LogEvent(2, EventKind.SWaitAsync, "@5", "A.Take:3", new Choice()),
            new LogEvent(0, EventKind.Post, "T1", "A.Click:2", new Choice()),
            new LogEvent(1, EventKind.Loop, "", "", Choice.Picked(3)));

        var text = LogWriter.ToText(log);

        AssertSame(log, LogReader.Parse(text));
        Assert.Contains("\tCONT\ttask @3\tA.Load:9\tinline\n", text);
        Assert.Contains("\tCONT\ttask @4\tA.Load:9\tqueue\n", text);
        Assert.Contains("\tTWAITANY\t@3 @4\tA.Run:7\tof 2 index 1\n", text);
        Assert.Contains("\tof 2 timeout clock 100\n", text);
    }

    [Fact]
    public void A_pct_search_round_trips()
    {
        var log = new RunLog
        {
            Program = "P",
            Seed = 1,
            Run = 4,
            RunSeed = 9,
            Search = RunSearch.Pct(3, 57),
            Outcome = Outcome.Pass,
            Events = [],
        };

        var text = LogWriter.ToText(log);

        Assert.Contains("\nsearch\tpct depth 3 k 57\n", text);
        Assert.Equal(RunSearch.Pct(3, 57), LogReader.Parse(text).Search);
    }

    [Theory]
    [InlineData("program\t", "prog\t", 2)]
    [InlineData("seed\t42", "seed\tforty-two", 3)]
    [InlineData("run\t3\n", "", 4)]
    [InlineData("search\trandom", "search\tbreadth-first", 6)]
    [InlineData("search\trandom", "search\tpct depth 0 k 10", 6)]
    [InlineData("search\trandom\n", "", 6)]
    [InlineData("FAIL_EXCEPTION T0", "FAILED T0", 7)]
    [InlineData("LostUpdate.Run:29\n", "LostUpdate.Run:29 extra\n", 7)]
    [InlineData("\\n", "\\q", 8)]
    [InlineData("expected 2\n\n", "expected 2\n", 9)]
    [InlineData("#\tthread", "#\tthreads", 10)]
    [InlineData("3\tT1\tBEGIN", "4\tT1\tBEGIN", 13)]
    [InlineData("3\tT1\tBEGIN", "3\tX1\tBEGIN", 13)]
    [InlineData("3\tT1\tBEGIN", "3\tT1\tSTARTED", 13)]
    [InlineData("8\tT2\tEND\n", "8\tT2\n", 18)]
    [InlineData("10\tT1\tEND", "10\tT1\tEND\t\t\t\t", 20)]
    [InlineData("Run:27\tof 1", "Run:27\tof 0", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tbusy of 1", 22)]
    [InlineData("Run:27\tof 1", "Run:27\twakes 3", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 clock", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 clock -5", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tclock 5 timeout", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 index", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 index -1", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tinline of 1", 22)]
    [InlineData("Run:27\tof 1", "Run:27\tof 1 inline queue", 22)]
    public void Rejects_a_broken_line_and_names_it(string from, string to, int line)
    {
        var text = from == "\\n" ? Replace(LostUpdateText, "expected 2", "expected\\n 2") : LostUpdateText;

        var e = Rejects(Replace(text, from, to));

        Assert.Equal(line, e.Line);
    }

    [Fact]
    public void Writer_refuses_values_that_would_break_the_format()
    {
        Assert.Throws<ArgumentException>(() => LogWriter.ToText(WithOutcome(Outcome.Pass, new LogEvent(0, EventKind.VRead, "a\tb", "", new Choice()))));
        Assert.Throws<ArgumentException>(() => LogWriter.ToText(WithOutcome(Outcome.Pass, new LogEvent(0, EventKind.VRead, "", "A.B:1\n", new Choice()))));
        Assert.Throws<ArgumentException>(() => LogWriter.ToText(WithOutcome(new Outcome(OutcomeKind.FailException, 0, "Bad Type"))));
        Assert.Throws<ArgumentException>(() => LogWriter.ToText(new RunLog
        {
            Program = "Two words",
            Seed = 0,
            Run = 0,
            RunSeed = 0,
            Outcome = Outcome.Pass,
            Events = [],
        }));
    }
}
