using System.Text;

namespace RaceFinder.Log;

/// <summary>
/// Writes a <see cref="RunLog"/> as UTF-8 text: a header, a blank line, then one tab-separated
/// line per event. Lines always end in <c>\n</c>, so the same run gives the same bytes on every OS.
/// </summary>
public static class LogWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string ToText(RunLog log)
    {
        var sb = new StringBuilder();
        Append(sb, log);
        return sb.ToString();
    }

    public static void Write(RunLog log, TextWriter writer) => writer.Write(ToText(log));

    public static void WriteFile(RunLog log, string path)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir)
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(path, ToText(log), Utf8NoBom);
    }

    private static void Append(StringBuilder sb, RunLog log)
    {
        Line(sb, $"{LogText.Magic} {LogText.Int(RunLog.FormatVersion)}");
        Line(sb, "program\t" + LogText.Word(log.Program, "program"));
        Line(sb, "seed\t" + LogText.Int(log.Seed));
        Line(sb, "run\t" + LogText.Int(log.Run));
        Line(sb, "run-seed\t" + LogText.Int(log.RunSeed));
        Line(sb, "search\t" + LogText.FormatSearch(log.Search));
        Line(sb, "outcome\t" + LogText.FormatOutcome(log.Outcome));
        if (log.Outcome.Message is { } message)
        {
            Line(sb, "message\t" + LogText.Escape(message));
        }

        Line(sb, "");
        Line(sb, LogText.ColumnHeader);

        for (var i = 0; i < log.Events.Count; i++)
        {
            Line(sb, FormatEvent(i + 1, log.Events[i]));
        }
    }

    /// <summary>One event line, without the line ending. <paramref name="number"/> counts from 1.</summary>
    public static string FormatEvent(int number, LogEvent e)
    {
        var columns = new[]
        {
            LogText.Int(number),
            LogText.ThreadName(e.Thread),
            LogText.EventName(e.Kind),
            LogText.Field(e.Target, "target"),
            LogText.Field(e.Site, "site"),
            LogText.FormatChoice(e.Choice),
        };

        // Trailing empty columns are left off, so an END line is just "8\tT2\tEND".
        var count = columns.Length;
        while (count > 3 && columns[count - 1].Length == 0)
        {
            count--;
        }

        return string.Join('\t', columns, 0, count);
    }

    private static void Line(StringBuilder sb, string text) => sb.Append(text).Append('\n');
}
