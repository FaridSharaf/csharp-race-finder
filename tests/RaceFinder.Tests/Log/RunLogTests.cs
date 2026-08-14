using RaceFinder.Log;

namespace RaceFinder.Tests.Log;

public class RunLogTests
{
    private const string Type = "RaceFinder.Programs.Buggy.LostUpdate";

    // The example from PLAN.md, section 5, with full type names and real tabs.
    private const string LostUpdateText =
        "race-finder-log 1\n" +
        "program\tRaceFinder.Programs.Buggy.LostUpdate\n" +
        "seed\t42\n" +
        "run\t3\n" +
        "run-seed\t1559595546\n" +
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
        var e = Rejects(Replace(LostUpdateText, "race-finder-log 1", "race-finder-log 2"));

        Assert.Equal(1, e.Line);
        Assert.Contains("unsupported log version '2'", e.Problem);
    }

    [Theory]
    [InlineData("program\t", "prog\t", 2)]
    [InlineData("seed\t42", "seed\tforty-two", 3)]
    [InlineData("run\t3\n", "", 4)]
    [InlineData("FAIL_EXCEPTION T0", "FAILED T0", 6)]
    [InlineData("LostUpdate.Run:29\n", "LostUpdate.Run:29 extra\n", 6)]
    [InlineData("\\n", "\\q", 7)]
    [InlineData("expected 2\n\n", "expected 2\n", 8)]
    [InlineData("#\tthread", "#\tthreads", 9)]
    [InlineData("3\tT1\tBEGIN", "4\tT1\tBEGIN", 12)]
    [InlineData("3\tT1\tBEGIN", "3\tX1\tBEGIN", 12)]
    [InlineData("3\tT1\tBEGIN", "3\tT1\tSTARTED", 12)]
    [InlineData("8\tT2\tEND\n", "8\tT2\n", 17)]
    [InlineData("10\tT1\tEND", "10\tT1\tEND\t\t\t\t", 19)]
    [InlineData("Run:27\tof 1", "Run:27\tof 0", 21)]
    [InlineData("Run:27\tof 1", "Run:27\tbusy of 1", 21)]
    [InlineData("Run:27\tof 1", "Run:27\twakes 3", 21)]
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
