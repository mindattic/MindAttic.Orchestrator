using System.Diagnostics;
using System.Globalization;
using System.Text;
using MindAttic.Orchestrator.FrontendStress.Verbs;

namespace MindAttic.Orchestrator.FrontendStress.Load;

/// <summary>The harness exe as a fake CLI (M.ORCH-T4264): a terminal program that spends no Claude usage. It prints coloured
/// lines at bytesPerSecondPerCli, each with a sequence number and the time it was written, redraws a status line at the top
/// by cursor moves, and echoes each input line at once with its own marker, so echo latency can be read from the typing end
/// (the marker coming back) or from this end (the time in it). The input line <c>exit</c> ends it.</summary>
public sealed class FakeCli : IVerb
{
    public const string VerbName = "fake-cli";
    public const string OutputMarker = "stress-out", EchoMarker = "stress-echo";

    const string Escape = "\u001b";

    public string Name => VerbName;
    public string Summary => "be one fake CLI: print at the set rate, echo input";

    public int Run(StressOptions options, TextWriter output)
    {
        var inv = CultureInfo.InvariantCulture;
        var name = options.Arguments.Count > 0 ? options.Arguments[0] : CliLoad.TabPrefix + Environment.ProcessId.ToString(inv);
        using var terminal = Console.OpenStandardOutput();
        var gate = new object();
        var ended = new ManualResetEventSlim();

        void Write(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            lock (gate)
            {
                terminal.Write(bytes);
                terminal.Flush();
            }
        }

        new Thread(() =>
        {
            while (Console.In.ReadLine() is { } line)
            {
                Write(string.Create(inv, $"{Escape}[1;35m{EchoMarker} t={Now()} {line}{Escape}[0m\r\n"));
                if (line.Trim() == "exit") { ended.Set(); return; }
            }
        }) { IsBackground = true, Name = "input" }.Start();

        Write(string.Create(inv, $"{Escape}[1m{name}{Escape}[0m {options.BytesPerSecondPerCli} bytes a second\r\n"));
        var rate = options.BytesPerSecondPerCli;
        var pause = TimeSpan.FromSeconds(1 / options.FakeCliWritesPerSecond);
        var clock = Stopwatch.StartNew();
        long written = 0, sequence = 0;
        var burst = new StringBuilder();
        while (!ended.Wait(pause))
        {
            // What is owed is counted from the start, so a late write is made up and the rate holds over time.
            var owed = (long)(clock.Elapsed.TotalSeconds * rate) - written;
            if (owed < options.FakeCliLineBytes) continue;

            burst.Clear();
            burst.Append(inv, $"{Escape}7{Escape}[1;1H{Escape}[7m {name} seq={sequence} t={Now()} {Escape}[0m{Escape}[K{Escape}8");
            while (owed - burst.Length >= options.FakeCliLineBytes)
            {
                var line = string.Create(inv, $"{Escape}[3{1 + sequence % 6}m{OutputMarker} seq={sequence} t={Now()} ");
                burst.Append(line).Append('.', Math.Max(0, options.FakeCliLineBytes - line.Length - 6)).Append(Escape).Append("[0m\r\n");
                sequence++;
            }
            Write(burst.ToString());
            written += burst.Length;
        }
        return 0;
    }

    static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
