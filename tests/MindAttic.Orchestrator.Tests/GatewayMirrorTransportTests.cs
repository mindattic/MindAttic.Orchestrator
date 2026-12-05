using System.IO.Pipes;
using System.Text;
using MindAttic.Orchestrator.Mesh;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary><see cref="GatewayMirrorTransport"/> (M.ORCH-T3104): its viewers speak the TermHost frames over a stream, here a pipe to a
/// fake host that echoes each viewer's keys to every viewer, keeps them for the next attach's Replay, and names the typist's machine
/// in a Typing frame to the others.</summary>
public sealed class GatewayMirrorTransportTests
{
    private const string Session = "probe1";

    [Test]
    public async Task A_mirror_check_over_a_host_that_mirrors_passes_every_step()
    {
        await using var host = new FakeHost();
        var ended = new List<string>();
        var transport = new GatewayMirrorTransport(_ => Task.FromResult(Session), host.ConnectAsync,
            (id, _) => { ended.Add(id); return Task.CompletedTask; });

        var result = await MirrorCheck.RunAsync(transport, TimeSpan.FromSeconds(10), 10_000);

        Assert.That(MirrorCheck.Failure(result), Is.Null);
        Assert.That(result.Steps.Select(s => s.Name), Is.EqualTo(MirrorCheck.StepNames));
        Assert.That(ended, Is.EqualTo(new[] { Session }));
        Assert.That(result.Steps.Single(s => s.Name == MirrorCheck.TypingStep).Detail, Does.Contain(Environment.MachineName));
    }

    [Test]
    public async Task The_hello_is_interactive_and_names_this_machine_and_the_keys_go_as_one_input_frame()
    {
        await using var host = new FakeHost();
        var transport = new GatewayMirrorTransport(_ => Task.FromResult(Session), host.ConnectAsync, (_, _) => Task.CompletedTask);

        await using var viewer = await transport.AttachAsync(Session, "A", CancellationToken.None);
        await viewer.TypeAsync("hi\r", CancellationToken.None);
        var seen = await viewer.WaitForOutputAsync("hi", TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.That(seen, Is.Not.Null);
        Assert.That(viewer.Machine, Is.EqualTo(Environment.MachineName));
        var hello = host.Hellos.Single();
        Assert.That(hello.Interactive, Is.True);
        Assert.That(hello.ViewerId, Does.StartWith(Environment.MachineName + "/mirror-A-"));
        Assert.That(host.Inputs, Is.EqualTo(new[] { "hi\r" }));
    }

    [Test]
    public async Task The_replay_is_kept_and_not_counted_as_live_output()
    {
        await using var host = new FakeHost { Ring = "old-text" };
        var transport = new GatewayMirrorTransport(_ => Task.FromResult(Session), host.ConnectAsync, (_, _) => Task.CompletedTask);

        await using var viewer = await transport.AttachAsync(Session, "A", CancellationToken.None);

        Assert.That(viewer.Replay, Is.EqualTo("old-text"));
        Assert.That(await viewer.WaitForOutputAsync("old-text", TimeSpan.FromMilliseconds(300), CancellationToken.None), Is.Null);
    }

    [Test]
    public async Task A_session_that_already_exited_fails_the_attach()
    {
        await using var host = new FakeHost { Exited = true };
        var transport = new GatewayMirrorTransport(_ => Task.FromResult(Session), host.ConnectAsync, (_, _) => Task.CompletedTask);

        Assert.That(async () => await transport.AttachAsync(Session, "A", CancellationToken.None),
            Throws.InstanceOf<IOException>().With.Message.Contains("exited"));
    }

    [Test]
    public async Task A_start_that_fails_is_named_in_the_start_step()
    {
        await using var host = new FakeHost();
        var transport = new GatewayMirrorTransport(_ => throw new InvalidOperationException("it answered 403"), host.ConnectAsync,
            (_, _) => Task.CompletedTask);

        var result = await MirrorCheck.RunAsync(transport, TimeSpan.FromSeconds(5), 1000);

        Assert.That(MirrorCheck.Failure(result), Is.EqualTo("start probe: it answered 403"));
    }

    /// <summary>A host on named pipes, one per attach.</summary>
    private sealed class FakeHost : IAsyncDisposable
    {
        private readonly object gate = new();
        private readonly List<(NamedPipeServerStream Pipe, string Machine)> viewers = [];
        private readonly List<Task> serving = [];

        public string Ring { get; set; } = "";
        public bool Exited { get; init; }
        public List<TermHello> Hellos { get; } = [];
        public List<string> Inputs { get; } = [];

        public async Task<Stream> ConnectAsync(string session, CancellationToken ct)
        {
            Assert.That(session, Is.EqualTo(Session));
            var name = "mindattic-test-mirror-" + Guid.NewGuid().ToString("N");
            var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            var accept = server.WaitForConnectionAsync(ct);
            var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            await client.ConnectAsync(ct);
            await accept;
            lock (gate) serving.Add(Task.Run(() => ServeAsync(server)));
            return client;
        }

        private async Task ServeAsync(NamedPipeServerStream pipe)
        {
            try
            {
                var (_, payload) = await TermProtocol.ReadFrameAsync(pipe);
                var hello = TermProtocol.ReadViewerHello(payload)!;
                string ring;
                lock (gate) { Hellos.Add(hello); ring = Ring; }
                await pipe.WriteAsync(TermProtocol.Frame(TermFrameKind.Hello, TermProtocol.Hello(TermProtocol.Version, 120, 30)));
                await pipe.WriteAsync(TermProtocol.Frame(TermFrameKind.Replay, TermProtocol.Replay(120, 30, TermModes.None, Encoding.UTF8.GetBytes(ring), [])));
                if (Exited)
                {
                    await pipe.WriteAsync(TermProtocol.Frame(TermFrameKind.Exit, TermProtocol.Exit(1)));
                    return;
                }
                await pipe.WriteAsync(TermProtocol.Frame(TermFrameKind.Live, []));
                var machine = TermProtocol.MachineOf(hello.ViewerId, "host");
                lock (gate) viewers.Add((pipe, machine));
                while (true)
                {
                    var (kind, keys) = await TermProtocol.ReadFrameAsync(pipe);
                    if (kind != TermFrameKind.Input) continue;
                    var text = Encoding.UTF8.GetString(keys);
                    List<(NamedPipeServerStream Pipe, string Machine)> all;
                    lock (gate) { Inputs.Add(text); Ring += text; all = [.. viewers]; }
                    foreach (var (other, _) in all)
                    {
                        if (other != pipe) await other.WriteAsync(TermProtocol.Frame(TermFrameKind.Typing, TermProtocol.Holder(false, machine)));
                        await other.WriteAsync(TermProtocol.Frame(TermFrameKind.Output, keys));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or ObjectDisposedException or OperationCanceledException) { }
            finally
            {
                lock (gate) viewers.RemoveAll(v => v.Pipe == pipe);
                await pipe.DisposeAsync();
            }
        }

        public async ValueTask DisposeAsync()
        {
            Task[] all;
            lock (gate) { all = [.. serving]; foreach (var (pipe, _) in viewers) pipe.Dispose(); }
            await Task.WhenAny(Task.WhenAll(all), Task.Delay(2000));
        }
    }
}
