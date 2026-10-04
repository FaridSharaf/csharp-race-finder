using System.Text;

namespace RaceFinder.Log;

/// <summary>
/// Reads the text that <see cref="LogWriter"/> writes. The reader is strict: anything it does not
/// recognize is a <see cref="LogFormatException"/> naming the line, because replaying a log that was
/// read wrongly would quietly replay a different run. Both <c>\n</c> and <c>\r\n</c> line endings are accepted.
/// </summary>
public static class LogReader
{
    public static RunLog Parse(string text) => new Parser(text).Parse();

    public static RunLog Read(TextReader reader) => Parse(reader.ReadToEnd());

    public static RunLog ReadFile(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    private sealed class Parser
    {
        private readonly string[] _lines;
        private int _index;

        // The line of the header value being parsed, so errors in it point at that line.
        private int _valueLine;

        private int _version;

        public Parser(string text)
        {
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
            while (lines.Count > 0 && lines[^1].Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }

            _lines = [.. lines];
        }

        private int LineNumber => _index + 1;

        public RunLog Parse()
        {
            ReadMagic();
            var program = Header("program");
            LogText.Word(program, "program");
            var seed = IntHeader("seed");
            var run = IntHeader("run");
            var runSeed = IntHeader("run-seed");
            var search = _version >= 2 ? ParseSearch(Header("search")) : RunSearch.Random;
            var outcome = ParseOutcome(Header("outcome"));
            if (Peek()?.StartsWith("message\t", StringComparison.Ordinal) == true)
            {
                outcome = outcome with { Message = Unescape(Header("message")) };
            }

            Expect("", "a blank line after the header");
            Expect(LogText.ColumnHeader, "the column header line");

            var events = new List<LogEvent>();
            while (_index < _lines.Length)
            {
                events.Add(ParseEvent(_lines[_index], events.Count + 1));
                _index++;
            }

            return new RunLog
            {
                Program = program,
                Seed = seed,
                Run = run,
                RunSeed = runSeed,
                Search = search,
                Outcome = outcome,
                Events = events,
            };
        }

        private void ReadMagic()
        {
            var line = Next("the log header");
            var parts = line.Split(' ');
            if (parts.Length != 2 || parts[0] != LogText.Magic)
            {
                throw Error($"not a race finder log: expected '{LogText.Magic} {RunLog.FormatVersion}'");
            }

            if (!LogText.TryParseInt(parts[1], out _version) || _version < RunLog.OldestVersion || _version > RunLog.FormatVersion)
            {
                throw Error($"unsupported log version '{parts[1]}', this reader supports versions {RunLog.OldestVersion} to {RunLog.FormatVersion}");
            }

            _index++;
        }

        private string Header(string key)
        {
            var line = Next($"the '{key}' header");
            var prefix = key + "\t";
            if (!line.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw Error($"expected the '{key}' header");
            }

            _valueLine = LineNumber;
            _index++;
            return line[prefix.Length..];
        }

        private int IntHeader(string key)
        {
            var value = Header(key);
            if (!LogText.TryParseInt(value, out var number))
            {
                throw ValueError($"'{key}' must be an integer, got '{value}'");
            }

            return number;
        }

        private void Expect(string expected, string what)
        {
            if (Next(what) != expected)
            {
                throw Error($"expected {what}");
            }

            _index++;
        }

        private string? Peek() => _index < _lines.Length ? _lines[_index] : null;

        private string Next(string what) => Peek() ?? throw Error($"the log ends before {what}");

        private RunSearch ParseSearch(string text)
        {
            if (text == "random")
            {
                return RunSearch.Random;
            }

            var words = text.Split(' ');
            if (words is ["pct", "depth", var d, "k", var k]
                && LogText.TryParseInt(d, out var depth) && depth > 0
                && LogText.TryParseInt(k, out var steps) && steps > 0)
            {
                return RunSearch.Pct(depth, steps);
            }

            throw ValueError($"unknown search '{text}', expected 'random' or 'pct depth <d> k <k>'");
        }

        private Outcome ParseOutcome(string text)
        {
            var words = text.Split(' ');
            var pos = 0;
            if (!LogText.TryParseOutcome(words[pos++], out var kind))
            {
                throw ValueError($"unknown outcome '{words[0]}'");
            }

            int? thread = null;
            if (pos < words.Length && LogText.TryParseThread(words[pos], out var t))
            {
                thread = t;
                pos++;
            }

            string? type = null;
            if (pos < words.Length && words[pos] != "at")
            {
                type = words[pos++];
            }

            string? site = null;
            if (pos < words.Length && words[pos] == "at")
            {
                if (pos + 1 >= words.Length)
                {
                    throw ValueError("'at' in the outcome must be followed by a site");
                }

                site = words[pos + 1];
                pos += 2;
            }

            if (pos != words.Length || words.Any(w => w.Length == 0))
            {
                throw ValueError($"cannot read the outcome '{text}'");
            }

            return new Outcome(kind, thread, type, site);
        }

        private LogEvent ParseEvent(string line, int expectedNumber)
        {
            var columns = line.Split('\t');
            if (columns.Length is < 3 or > 6)
            {
                throw Error($"an event line has 3 to 6 tab-separated columns, this one has {columns.Length}");
            }

            if (!LogText.TryParseInt(columns[0], out var number) || number != expectedNumber)
            {
                throw Error($"expected event number {expectedNumber}, got '{columns[0]}'");
            }

            if (!LogText.TryParseThread(columns[1], out var thread))
            {
                throw Error($"'{columns[1]}' is not a thread id like T0");
            }

            if (!LogText.TryParseEvent(columns[2], out var kind) || !LogText.InVersion(kind, _version))
            {
                throw Error($"unknown event '{columns[2]}' in a version {_version} log");
            }

            var target = columns.Length > 3 ? columns[3] : "";
            var site = columns.Length > 4 ? columns[4] : "";
            var choice = columns.Length > 5 ? ParseChoice(columns[5]) : new Choice();
            return new LogEvent(thread, kind, target, site, choice);
        }

        private Choice ParseChoice(string text)
        {
            if (text.Length == 0)
            {
                return new Choice();
            }

            // The parts must come in the order the writer uses: of N, busy, timeout, clock T, index I,
            // inline or queue, wakes Tn.
            var words = text.Split(' ');
            var pos = 0;
            int? of = null;
            if (pos < words.Length && words[pos] == "of")
            {
                if (pos + 1 >= words.Length || !LogText.TryParseInt(words[pos + 1], out var n) || n < 1)
                {
                    throw Error($"'of' must be followed by a positive count in '{text}'");
                }

                of = n;
                pos += 2;
            }

            var busy = pos < words.Length && words[pos] == "busy";
            if (busy)
            {
                pos++;
            }

            var timeout = pos < words.Length && words[pos] == "timeout";
            if (timeout)
            {
                pos++;
            }

            long? clock = null;
            if (_version >= 2 && pos < words.Length && words[pos] == "clock")
            {
                if (pos + 1 >= words.Length || !LogText.TryParseLong(words[pos + 1], out var t))
                {
                    throw Error($"'clock' must be followed by milliseconds in '{text}'");
                }

                clock = t;
                pos += 2;
            }

            int? index = null;
            if (_version >= 3 && pos < words.Length && words[pos] == "index")
            {
                if (pos + 1 >= words.Length || !LogText.TryParseInt(words[pos + 1], out var i) || i < 0)
                {
                    throw Error($"'index' must be followed by a task's place in the list in '{text}'");
                }

                index = i;
                pos += 2;
            }

            bool? inline = null;
            if (_version >= 3 && pos < words.Length && words[pos] is "inline" or "queue")
            {
                inline = words[pos] == "inline";
                pos++;
            }

            int? wakes = null;
            if (pos < words.Length && words[pos] == "wakes")
            {
                if (pos + 1 >= words.Length || !LogText.TryParseThread(words[pos + 1], out var w))
                {
                    throw Error($"'wakes' must be followed by a thread id in '{text}'");
                }

                wakes = w;
                pos += 2;
            }

            if (pos != words.Length)
            {
                throw Error($"cannot read the choice '{text}'");
            }

            return new Choice(of, busy, timeout, wakes, clock, index, inline);
        }

        private string Unescape(string text)
        {
            var sb = new StringBuilder(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] != '\\')
                {
                    sb.Append(text[i]);
                    continue;
                }

                if (i + 1 >= text.Length)
                {
                    throw ValueError("the message ends with a lone backslash");
                }

                sb.Append(text[++i] switch
                {
                    '\\' => '\\',
                    't' => '\t',
                    'n' => '\n',
                    'r' => '\r',
                    var c => throw ValueError($"unknown escape '\\{c}' in the message"),
                });
            }

            return sb.ToString();
        }

        private LogFormatException Error(string problem) => new(LineNumber, problem);

        private LogFormatException ValueError(string problem) => new(_valueLine, problem);
    }
}
