using System.Text.Json;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh.Transport;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>M.ORCH-T3703: files and builds over in-memory WebSocket-carrier links: a chunked transfer arrives whole, a transfer cut
/// off resumes from its last verified chunk, a chunk or a whole file that fails its SHA-256 is rejected, a path out of the
/// receiver's folder is refused, a deploy from a node the roster doesn't name as an issuer is refused (and falls back to today's
/// path), an issuer's build is staged, checked and handed to the update path, and no link means today's path.</summary>
public sealed class MeshFileTransferTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);
    private static readonly FileTransferOptions Files = new(16 * 1024, 1L << 30, Wait);
    private static readonly DeployOptions Deploy = new(1L << 30, Wait, Files);
    private string dir = "";

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(dir = Path.Combine(Path.GetTempPath(), "mesh-files-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException) { }
    }

    private string Source(string name, int size)
    {
        var bytes = new byte[size];
        Random.Shared.NextBytes(bytes);
        var path = Path.Combine(dir, "source", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>A registry on <paramref name="accepted"/> that receives every file-transfer channel under <paramref name="root"/>;
    /// the first one's result completes the returned task.</summary>
    private static TaskCompletionSource<FileTransferResult> Receiver(IPeerLink accepted, string root)
    {
        var done = new TaskCompletionSource<FileTransferResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new ChannelRegistry(ChannelOptions.Default);
        server.Register(ChannelKinds.FileTransfer, async (channel, cancel) =>
        {
            try { done.TrySetResult(await FileTransfer.ReceiveAsync(channel, root, Files, null, cancel)); }
            catch (Exception e) { done.TrySetResult(new FileTransferResult(false, e.Message, -1)); }
        });
        _ = server.ServeAsync(accepted);
        return done;
    }

    [Test]
    public async Task Transfer_ArrivesWholeInChunks()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var root = Path.Combine(dir, "inbox");
        var received = Receiver(accepted, root);
        var file = Source("big.bin", 300 * 1024 + 7);

        var sent = await FileTransfer.SendAsync(new ChannelRegistry(ChannelOptions.Default), dialled, file, "sub/big.bin", Files).WaitAsync(Wait);

        Assert.That(sent.Ok, Is.True, sent.Reason);
        var got = await received.Task.WaitAsync(Wait);
        Assert.That(got.SavedAs, Is.EqualTo(Path.Combine(root, "sub", "big.bin")));
        Assert.That(File.ReadAllBytes(got.SavedAs!), Is.EqualTo(File.ReadAllBytes(file)));
        Assert.That(File.Exists(FileTransfer.PartialPath(root, FileTransfer.Hash(file))), Is.False, "the partial is renamed into place");
    }

    [Test]
    public async Task Transfer_CutOff_ResumesFromItsLastVerifiedChunk()
    {
        var root = Path.Combine(dir, "inbox");
        var file = Source("resume.bin", 64 * Files.ChunkBytes);
        var partial = FileTransfer.PartialPath(root, FileTransfer.Hash(file));

        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        var firstReceived = Receiver(accepted, root);
        var fourSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cutOff = new ManualResetEventSlim();
        var sending = FileTransfer.SendAsync(new ChannelRegistry(ChannelOptions.Default), dialled, file, "resume.bin", Files, i =>
        {
            if (i != 3) return;
            fourSent.TrySetResult();
            cutOff.Wait(Wait); // no chunk past the fourth goes until the link is cut, however slowly the test runs
        });
        await fourSent.Task.WaitAsync(Wait);
        var until = DateTime.UtcNow + Wait;
        while ((File.Exists(partial) ? new FileInfo(partial).Length : 0) < 4L * Files.ChunkBytes && DateTime.UtcNow < until) await Task.Delay(10);
        await dialled.DisposeAsync();
        await accepted.DisposeAsync();
        cutOff.Set();
        try
        {
            var cut = await sending.WaitAsync(Wait);
            Assert.That(cut.Ok, Is.False, "a cut transfer doesn't finish");
        }
        catch (Exception e) when (e is not AssertionException) { }
        var first = await firstReceived.Task.WaitAsync(Wait);
        Assert.That(first.Ok, Is.False);
        Assert.That(new FileInfo(partial).Length, Is.GreaterThanOrEqualTo(4L * Files.ChunkBytes), "the verified chunks are kept");

        var (again, againAccepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var c = again;
        await using var d = againAccepted;
        var secondReceived = Receiver(againAccepted, root);
        var resumed = await FileTransfer.SendAsync(new ChannelRegistry(ChannelOptions.Default), again, file, "resume.bin", Files).WaitAsync(Wait);

        Assert.That(resumed.Ok, Is.True, resumed.Reason);
        Assert.That(resumed.ResumedFrom, Is.GreaterThanOrEqualTo(4), "only the chunks it lacked were sent again");
        var second = await secondReceived.Task.WaitAsync(Wait);
        Assert.That(File.ReadAllBytes(second.SavedAs!), Is.EqualTo(File.ReadAllBytes(file)));
    }

    [Test]
    public async Task Transfer_AChunkFailingItsHash_IsRejected()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var root = Path.Combine(dir, "inbox");
        var received = Receiver(accepted, root);
        var file = Source("bad-chunk.bin", 3 * Files.ChunkBytes);
        var bytes = File.ReadAllBytes(file);

        await using var channel = await new ChannelRegistry(ChannelOptions.Default).OpenAsync(dialled, ChannelKinds.FileTransfer).WaitAsync(Wait);
        await FileTransfer.WriteAsync(channel, new FileTransferMessage("offer", "bad-chunk.bin", bytes.Length, FileTransfer.Hash(file), Files.ChunkBytes));
        Assert.That((await FileTransfer.ReadAsync(channel, Files))!.Type, Is.EqualTo("resume"));
        var buffer = new byte[FileTransfer.ChunkHeader + Files.ChunkBytes];
        bytes.AsSpan(0, Files.ChunkBytes).CopyTo(buffer.AsSpan(FileTransfer.ChunkHeader));
        var chunk = FileTransfer.Chunk(buffer, 0, Files.ChunkBytes);
        buffer[FileTransfer.ChunkHeader + 5] ^= 0xFF;
        await channel.SendAsync(chunk);
        var done = await FileTransfer.ReadAsync(channel, Files);

        Assert.That(done!.Ok, Is.False);
        Assert.That(done.Reason, Does.Contain("SHA-256"));
        var got = await received.Task.WaitAsync(Wait);
        Assert.That(got.Ok, Is.False);
        Assert.That(File.Exists(Path.Combine(root, "bad-chunk.bin")), Is.False, "nothing lands in place");
    }

    [Test]
    public async Task Transfer_AWholeFileFailingItsHash_IsRejectedAndDeleted()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var root = Path.Combine(dir, "inbox");
        var received = Receiver(accepted, root);
        var file = Source("lie.bin", 2 * Files.ChunkBytes + 11);
        var wrong = new string('a', 64);

        await using var channel = await new ChannelRegistry(ChannelOptions.Default).OpenAsync(dialled, ChannelKinds.FileTransfer).WaitAsync(Wait);
        var sent = await FileTransfer.SendAsync(channel, file, "lie.bin", wrong, Files).WaitAsync(Wait);

        Assert.That(sent.Ok, Is.False);
        Assert.That(sent.Reason, Does.Contain("SHA-256"));
        await received.Task.WaitAsync(Wait);
        Assert.That(File.Exists(Path.Combine(root, "lie.bin")), Is.False);
        Assert.That(File.Exists(FileTransfer.PartialPath(root, wrong)), Is.False, "a file that fails its hash isn't kept to resume");
    }

    [Test]
    public async Task Transfer_APathOutOfTheReceiversFolder_IsRefused()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var root = Path.Combine(dir, "inbox");
        Receiver(accepted, root);
        var file = Source("escape.bin", 100);

        var sent = await FileTransfer.SendAsync(new ChannelRegistry(ChannelOptions.Default), dialled, file, "../escape.bin", Files).WaitAsync(Wait);

        Assert.That(sent.Ok, Is.False);
        Assert.That(File.Exists(Path.Combine(dir, "escape.bin")), Is.False);
        Assert.That(FileTransfer.Inside(root, "C:/Windows/x"), Is.Null);
        Assert.That(FileTransfer.Inside(root, ".partial/x"), Is.Null);
        Assert.That(FileTransfer.Inside(root, "a/b.txt"), Is.EqualTo(Path.Combine(Path.GetFullPath(root), "a", "b.txt")));
    }

    private static RosterBody Roster(string nodeId, params string[] roles) =>
        RosterBody.First("mesh", [new RosterMember(nodeId, "NODE", roles, "", DateTimeOffset.UtcNow, "test")]);

    private (string Folder, DeployManifest Manifest) Build()
    {
        var folder = Path.Combine(dir, "source", "build");
        Directory.CreateDirectory(Path.Combine(folder, "runtimes"));
        File.WriteAllBytes(Path.Combine(folder, "app.dll"), Enumerable.Range(0, 40_000).Select(i => (byte)i).ToArray());
        File.WriteAllText(Path.Combine(folder, "runtimes", "native.txt"), "native");
        return (folder, DeployChannel.Manifest(folder, "MindAttic.Tickets", "1a2b3c4d", 42));
    }

    [Test]
    public async Task Deploy_FromANodeNotAnIssuer_IsRefusedAndFallsBack()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var applied = false;
        var server = new ChannelRegistry(ChannelOptions.Default);
        var roster = Roster(accepted.PeerNodeId, RosterMember.Node);
        DeployChannel.Register(server, DeployChannel.FromIssuers(() => roster), Path.Combine(dir, "staging"), Deploy, (_, _, _) =>
        {
            applied = true;
            return Task.FromResult(0);
        });
        _ = server.ServeAsync(accepted);
        var client = new ChannelRegistry(ChannelOptions.Default);
        var (folder, manifest) = Build();

        Assert.ThrowsAsync<ChannelRefusedException>(async () => await client.OpenAsync(dialled, ChannelKinds.Deploy));
        var result = await DeployChannel.ShipOrFallbackAsync(client, dialled, folder, manifest, Deploy,
            _ => Task.FromResult(new DeployResult(true, 0, null, OverLink: false))).WaitAsync(Wait);

        Assert.That(result.OverLink, Is.False, "a refused deploy channel falls back to today's path");
        Assert.That(applied, Is.False);
        Assert.That(Directory.Exists(Path.Combine(dir, "staging")), Is.False, "nothing was staged");
    }

    [Test]
    public async Task AKeptNode_RefusesAnIssuersBuildAndAMembersFile()
    {
        foreach (var here in new NodeOwnership[] { new(true, "erin@example.com"), new(false, null) })
        {
            var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
            await using var a = dialled;
            await using var b = accepted;
            string staging = Path.Combine(dir, "staging"), inbox = Path.Combine(dir, "inbox");
            var applied = false;
            var server = new ChannelRegistry(ChannelOptions.Default);
            var roster = Roster(accepted.PeerNodeId, RosterMember.Node, RosterMember.Issuer);
            DeployChannel.Register(server, DeployChannel.FromIssuers(() => roster), staging, Deploy, (_, _, _) => { applied = true; return Task.FromResult(0); }, here: () => here);
            FileTransfer.Register(server, inbox, Files, here: () => here);
            _ = server.ServeAsync(accepted);
            var client = new ChannelRegistry(ChannelOptions.Default);
            var (source, manifest) = Build();

            var shipped = await DeployChannel.ShipOrFallbackAsync(client, dialled, source, manifest, Deploy,
                _ => throw new AssertionException("a kept node's refusal isn't tried again over SSH")).WaitAsync(Wait);
            Assert.That(shipped.Ok, Is.False);
            Assert.That(shipped.Reason, Does.Contain("takes no deploys"));
            var sent = await FileTransfer.SendAsync(client, dialled, Source("notes.txt", 100), "notes.txt", Files).WaitAsync(Wait);
            Assert.That(sent.Ok, Is.False);
            Assert.That(sent.Reason, Does.Contain("takes no files"));

            Assert.That(applied, Is.False);
            Assert.That(Directory.Exists(staging) || Directory.Exists(inbox), Is.False, "nothing was written");
        }
    }

    [Test]
    public async Task Deploy_ANodeThatBecameKeptWhileTheBuildArrived_DoesntApplyIt()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var asked = 0;
        var applied = false;
        var server = new ChannelRegistry(ChannelOptions.Default);
        var roster = Roster(accepted.PeerNodeId, RosterMember.Node, RosterMember.Issuer);
        DeployChannel.Register(server, DeployChannel.FromIssuers(() => roster), Path.Combine(dir, "staging"), Deploy, (_, _, _) => { applied = true; return Task.FromResult(0); },
            here: () => new(true, asked++ == 0 ? null : "erin@example.com"));
        _ = server.ServeAsync(accepted);
        var (source, manifest) = Build();

        var result = await DeployChannel.ShipOrFallbackAsync(new ChannelRegistry(ChannelOptions.Default), dialled, source, manifest, Deploy,
            _ => throw new AssertionException("not tried again")).WaitAsync(Wait);

        Assert.That(result.Ok, Is.False);
        Assert.That(applied, Is.False);
    }

    [Test]
    public async Task Deploy_FromAnIssuer_StagesTheVerifiedBuildAndHandsItToTheUpdatePath()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var staging = Path.Combine(dir, "staging");
        var handed = new TaskCompletionSource<(DeployManifest, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new ChannelRegistry(ChannelOptions.Default);
        var roster = Roster(accepted.PeerNodeId, RosterMember.Node, RosterMember.Issuer);
        DeployChannel.Register(server, DeployChannel.FromIssuers(() => roster), staging, Deploy, (m, folder, _) =>
        {
            handed.TrySetResult((m, folder));
            return Task.FromResult(0);
        });
        _ = server.ServeAsync(accepted);
        var (source, manifest) = Build();

        var result = await DeployChannel.ShipOrFallbackAsync(new ChannelRegistry(ChannelOptions.Default), dialled, source, manifest, Deploy,
            _ => throw new AssertionException("a served deploy channel doesn't fall back")).WaitAsync(Wait);

        Assert.That(result.Ok, Is.True, result.Reason);
        Assert.That(result.OverLink, Is.True);
        var (got, stagedIn) = await handed.Task.WaitAsync(Wait);
        Assert.That(got.App, Is.EqualTo("MindAttic.Tickets"));
        Assert.That(got.Version, Is.EqualTo(42));
        foreach (var file in manifest.Files)
            Assert.That(FileTransfer.Hash(Path.Combine(stagedIn, file.Path)), Is.EqualTo(file.Sha256), file.Path);
    }

    [Test]
    public async Task Deploy_TheGatewaysApply_InstallsTheStagedBuildWithoutRebuilding()
    {
        var (dialled, accepted) = await MeshChannelTests.WssPair(PeerLinkOptions.Default);
        await using var a = dialled;
        await using var b = accepted;
        var staging = Path.Combine(dir, "staging");
        var ran = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new ChannelRegistry(ChannelOptions.Default);
        var roster = Roster(accepted.PeerNodeId, RosterMember.Node, RosterMember.Issuer);
        DeployChannel.Register(server, DeployChannel.FromIssuers(() => roster), staging, Deploy, (m, folder, cancel) =>
            GatewayDeployChannel.InstallStagedAsync(m, folder, (args, _) =>
            {
                ran.TrySetResult(args);
                return Task.FromResult(0);
            }, _ => { }, cancel));
        _ = server.ServeAsync(accepted);
        var (source, manifest) = Build();

        var result = await DeployChannel.ShipOrFallbackAsync(new ChannelRegistry(ChannelOptions.Default), dialled, source, manifest, Deploy,
            _ => throw new AssertionException("a served deploy channel doesn't fall back")).WaitAsync(Wait);

        Assert.That(result.Ok, Is.True, result.Reason);
        var folder = Path.GetFullPath(Path.Combine(staging, $"{manifest.App}-{manifest.Commit}"));
        Assert.That(await ran.Task.WaitAsync(Wait),
            Is.EqualTo(new[] { "node", "update", "--app", manifest.App, "--commit", manifest.Commit, "--staged", folder }));
        var written = JsonSerializer.Deserialize<DeployManifest>(File.ReadAllBytes(folder + ".manifest.json"), ChannelFraming.Json)!;
        Assert.That(written.Commit, Is.EqualTo(manifest.Commit));
        Assert.That(written.Files.Select(f => (f.Path, f.Sha256)), Is.EqualTo(manifest.Files.Select(f => (f.Path, f.Sha256))));
        Assert.That(Directory.Exists(Path.Combine(folder, FileTransfer.PartialFolder)), Is.False, "run.ps1 -Staged refuses anything the manifest doesn't name");
    }

    [Test]
    public async Task Deploy_WithNoLink_TakesTodaysPath()
    {
        var (folder, manifest) = Build();
        var result = await DeployChannel.ShipOrFallbackAsync(new ChannelRegistry(ChannelOptions.Default), null, folder, manifest, Deploy,
            _ => Task.FromResult(new DeployResult(true, 0, null, OverLink: false)));
        Assert.That(result.OverLink, Is.False);
        Assert.That(DeployChannel.Refusal(manifest with { App = "Elsewhere" }, folder, Deploy), Does.Contain("core app"));
        Assert.That(DeployChannel.Refusal(manifest with { Files = [new DeployFile("../x", 1, new string('a', 64))] }, folder, Deploy), Does.Contain("staging"));
    }
}
