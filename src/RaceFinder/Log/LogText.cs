using System.Globalization;
using System.Text;

namespace RaceFinder.Log;

/// <summary>
/// How single values are spelled in the log file. Shared by <see cref="LogWriter"/> and <see cref="LogReader"/>.
/// </summary>
internal static class LogText
{
    public const string Magic = "race-finder-log";
    public const string ColumnHeader = "#\tthread\tevent\ttarget\tsite\tchoice";

    private static readonly Dictionary<string, EventKind> EventsByName =
        Enum.GetValues<EventKind>().ToDictionary(EventName, StringComparer.Ordinal);

    private static readonly Dictionary<string, OutcomeKind> OutcomesByName =
        Enum.GetValues<OutcomeKind>().ToDictionary(OutcomeName, StringComparer.Ordinal);

    public static string EventName(EventKind kind) => kind.ToString().ToUpperInvariant();

    public static bool TryParseEvent(string text, out EventKind kind) => EventsByName.TryGetValue(text, out kind);

    /// <summary>The event kinds a log of the given version may contain.</summary>
    public static bool InVersion(EventKind kind, int version) => version switch
    {
        >= 3 => true,
        2 => kind <= EventKind.TStop,
        _ => kind <= EventKind.Atomic,
    };

    public static string FormatSearch(RunSearch search) => search.Kind switch
    {
        SearchKind.Random => "random",
        SearchKind.Pct => $"pct depth {Int(search.Depth)} k {Int(search.K)}",
        _ => throw new ArgumentOutOfRangeException(nameof(search), search.Kind, null),
    };

    public static string Long(long value) => value.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseLong(string text, out long value) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    public static string OutcomeName(OutcomeKind kind) => kind switch
    {
        OutcomeKind.Pass => "PASS",
        OutcomeKind.FailException => "FAIL_EXCEPTION",
        OutcomeKind.FailDeadlock => "FAIL_DEADLOCK",
        OutcomeKind.FailStepLimit => "FAIL_STEP_LIMIT",
        OutcomeKind.ToolError => "TOOL_ERROR",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static bool TryParseOutcome(string text, out OutcomeKind kind) => OutcomesByName.TryGetValue(text, out kind);

    public static string ThreadName(int thread) => "T" + thread.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseThread(string text, out int thread)
    {
        thread = 0;
        return text.Length > 1
            && text[0] == 'T'
            && char.IsAsciiDigit(text[1])
            && int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out thread);
    }

    public static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseInt(string text, out int value) =>
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// <c>FAIL_EXCEPTION T0 RaceFinder.CheckFailedException at LostUpdate.Run:29</c>, or just the kind
    /// when there is nothing else to say. The message goes on its own line.
    /// </summary>
    public static string FormatOutcome(Outcome outcome)
    {
        var parts = new List<string> { OutcomeName(outcome.Kind) };
        if (outcome.Thread is int thread)
        {
            parts.Add(ThreadName(thread));
        }

        if (outcome.ExceptionType is { } type)
        {
            parts.Add(Word(type, "exception type"));
        }

        if (outcome.Site is { } site)
        {
            parts.Add("at");
            parts.Add(Word(site, "outcome site"));
        }

        return string.Join(' ', parts);
    }

    /// <summary>
    /// <c>of 2</c>, <c>of 2 busy</c>, <c>of 1 timeout clock 150</c>, <c>of 2 index 1</c>, <c>inline</c>,
    /// <c>queue</c>, <c>wakes T3</c>, or empty.
    /// </summary>
    public static string FormatChoice(Choice choice)
    {
        var parts = new List<string>();
        if (choice.Of is int of)
        {
            parts.Add("of " + Int(of));
        }

        if (choice.Busy)
        {
            parts.Add("busy");
        }

        if (choice.Timeout)
        {
            parts.Add("timeout");
        }

        if (choice.Clock is long clock)
        {
            parts.Add("clock " + Long(clock));
        }

        if (choice.Index is int index)
        {
            parts.Add("index " + Int(index));
        }

        if (choice.Inline is bool inline)
        {
            parts.Add(inline ? "inline" : "queue");
        }

        if (choice.Wakes is int wakes)
        {
            parts.Add("wakes " + ThreadName(wakes));
        }

        return string.Join(' ', parts);
    }

    /// <summary>Escapes backslash, tab, CR and LF so a message stays on one line.</summary>
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            sb.Append(c switch
            {
                '\\' => @"\\",
                '\t' => @"\t",
                '\n' => @"\n",
                '\r' => @"\r",
                _ => c.ToString(),
            });
        }

        return sb.ToString();
    }

    /// <summary>A value that has to stay a single column: no tabs or line breaks.</summary>
    public static string Field(string text, string what)
    {
        if (text.AsSpan().IndexOfAny('\t', '\n', '\r') >= 0)
        {
            throw new ArgumentException($"{what} must not contain tabs or line breaks: '{Escape(text)}'");
        }

        return text;
    }

    /// <summary>A value that has to stay a single word: no whitespace at all.</summary>
    public static string Word(string text, string what)
    {
        if (text.Length == 0 || text.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException($"{what} must be one word with no spaces: '{Escape(text)}'");
        }

        return text;
    }
}
