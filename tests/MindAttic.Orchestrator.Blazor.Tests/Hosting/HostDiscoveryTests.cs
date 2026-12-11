using System.Text.Json;
using MindAttic.Orchestrator.Client.Hosting;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Blazor.Tests.Hosting;

/// <summary>Reading UiHost's discovery and token files and finding its exe (M.ORCH-T4287).</summary>
[TestFixture]
public class HostDiscoveryTests
{
    private const string Token = "a-test-token";
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("maui-discovery-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    private void Write(object? file, string? token = Token)
    {
        if (file is not null) File.WriteAllText(Path.Combine(_folder, BackendOptions.DiscoveryFileName), file as string ?? JsonSerializer.Serialize(file));
        if (token is not null) File.WriteAllText(Path.Combine(_folder, BackendOptions.TokenFileName), token);
    }

    private static Dictionary<string, object?> Discovery(Action<Dictionary<string, object?>>? change = null)
    {
        var file = new Dictionary<string, object?>
        {
            ["protocolVersion"] = 1,
            ["minProtocolVersion"] = 1,
            ["pid"] = 4242,
            ["port"] = 51234,
            ["host"] = "UiHost",
            ["hostVersion"] = "v7",
            ["epoch"] = "e1",
            ["tokenHash"] = HostDiscovery.TokenHash(Token),
        };
        change?.Invoke(file);
        return file;
    }

    [Test]
    public void TokenHash_is_sha256_of_the_utf8_bytes_in_lower_case_hex()
    {
        Assert.That(HostDiscovery.TokenHash("abc"),
            Is.EqualTo("sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"));
    }

    [Test]
    public void HashesEqual_compares_the_whole_text()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HostDiscovery.HashesEqual("sha256:aa", "sha256:aa"), Is.True);
            Assert.That(HostDiscovery.HashesEqual("sha256:aa", "sha256:ab"), Is.False);
            Assert.That(HostDiscovery.HashesEqual("sha256:aa", "sha256:a"), Is.False);
        });
    }

    [Test]
    public void Read_gives_the_endpoint_and_token_of_a_live_host()
    {
        Write(Discovery(file => file["path"] = "/ui"));

        var result = HostDiscovery.Read(_folder, pid => pid == 4242);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.Token, Is.EqualTo(Token));
            Assert.That(result.Reason, Is.Null);
            Assert.That(result.Endpoint, Is.EqualTo(new HostEndpoint("UiHost", "v7", 4242, 51234, "/ui", "e1", HostDiscovery.TokenHash(Token))));
            Assert.That(result.Endpoint!.SocketUri, Is.EqualTo(new Uri("ws://127.0.0.1:51234/ui")));
        });
    }

    [Test]
    public void Read_uses_the_default_socket_path_when_the_file_names_none()
    {
        Write(Discovery());

        Assert.That(HostDiscovery.Read(_folder, _ => true).Endpoint!.Path, Is.EqualTo(BackendOptions.DefaultSocketPath));
    }

    [Test]
    public void Read_is_stale_without_a_discovery_file()
    {
        Write(null);

        var result = HostDiscovery.Read(_folder, _ => true);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Does.Contain(BackendOptions.DiscoveryFileName));
        });
    }

    [TestCase("not json")]
    [TestCase("[]")]
    [TestCase("{\"port\":51234}")]
    public void Read_is_stale_when_the_discovery_file_is_malformed(string text)
    {
        Write(text);

        Assert.That(HostDiscovery.Read(_folder, _ => true).Ok, Is.False);
    }

    [Test]
    public void Read_is_stale_for_a_port_out_of_range_or_a_path_without_a_slash()
    {
        Write(Discovery(file => file["port"] = 70_000));
        var port = HostDiscovery.Read(_folder, _ => true);
        Write(Discovery(file => file["path"] = "ui"));
        var path = HostDiscovery.Read(_folder, _ => true);

        Assert.Multiple(() =>
        {
            Assert.That(port.Ok, Is.False);
            Assert.That(path.Ok, Is.False);
        });
    }

    [Test]
    public void Read_is_stale_when_the_host_does_not_speak_this_protocol()
    {
        Write(Discovery(file =>
        {
            file["minProtocolVersion"] = BackendOptions.ProtocolVersion + 1;
            file["protocolVersion"] = BackendOptions.ProtocolVersion + 2;
        }));

        var result = HostDiscovery.Read(_folder, _ => true);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Does.Contain("protocol"));
        });
    }

    [Test]
    public void Read_is_stale_when_the_host_process_is_gone()
    {
        Write(Discovery());

        var result = HostDiscovery.Read(_folder, _ => false);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reason, Does.Contain("4242"));
        });
    }

    [Test]
    public void Read_is_stale_without_a_token_file()
    {
        Write(Discovery(), token: null);

        Assert.That(HostDiscovery.Read(_folder, _ => true).Reason, Does.Contain(BackendOptions.TokenFileName));
    }

    [Test]
    public void Read_is_stale_when_the_token_does_not_hash_to_the_file_and_the_reason_holds_no_token()
    {
        Write(Discovery(), token: "another-token");

        var result = HostDiscovery.Read(_folder, _ => true);

        Assert.Multiple(() =>
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Token, Is.Null);
            Assert.That(result.Reason, Does.Not.Contain("another-token"));
        });
    }

    [Test]
    public void IsProcessAlive_knows_this_process_and_no_process_zero()
    {
        Assert.Multiple(() =>
        {
            Assert.That(HostDiscovery.IsProcessAlive(Environment.ProcessId), Is.True);
            Assert.That(HostDiscovery.IsProcessAlive(0), Is.False);
        });
    }

    [Test]
    public void ExeCandidates_is_the_environment_path_alone_when_set()
    {
        var app = Path.Combine(_folder, "app");

        Assert.That(HostDiscovery.ExeCandidates(app, Path.Combine("..", "elsewhere", "host.exe"), debugFirst: true),
            Is.EqualTo(new[] { Path.Combine(_folder, "elsewhere", "host.exe") }));
    }

    [Test]
    public void ExeCandidates_is_beside_the_app_then_the_install_folder_then_the_dev_builds()
    {
        var app = Path.Combine(_folder, "src", "MindAttic.Orchestrator.Maui", "bin", "Debug", "win");
        var bin = Path.Combine(_folder, "src", BackendOptions.DevProject, "bin");
        string Dev(string configuration) => Path.Combine(bin, configuration, "build", BackendOptions.ExeName);
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(Path.GetDirectoryName(Dev("Debug"))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Dev("Release"))!);

        var debugFirst = HostDiscovery.ExeCandidates(app, null, debugFirst: true);
        var releaseFirst = HostDiscovery.ExeCandidates(app, " ", debugFirst: false);

        Assert.Multiple(() =>
        {
            Assert.That(debugFirst, Is.EqualTo(new[]
            {
                Path.Combine(app, BackendOptions.ExeName),
                Path.Combine(_folder, "src", "MindAttic.Orchestrator.Maui", "bin", "Debug", BackendOptions.InstallFolder, BackendOptions.ExeName),
                Dev("Debug"),
                Dev("Release"),
            }));
            Assert.That(releaseFirst.Skip(2), Is.EqualTo(new[] { Dev("Release"), Dev("Debug") }));
        });
    }

    [Test]
    public void LocateExe_is_the_first_candidate_that_exists()
    {
        var missing = Path.Combine(_folder, "missing.exe");
        var first = Path.Combine(_folder, "first.exe");
        var second = Path.Combine(_folder, "second.exe");
        File.WriteAllText(first, "");
        File.WriteAllText(second, "");

        Assert.That(HostDiscovery.LocateExe([missing, first, second]), Is.EqualTo(first));
    }

    [Test]
    public void LocateExe_names_every_path_searched_when_none_exists()
    {
        var a = Path.Combine(_folder, "a.exe");
        var b = Path.Combine(_folder, "b.exe");

        var error = Assert.Throws<FileNotFoundException>(() => HostDiscovery.LocateExe([a, b]));

        Assert.That(error!.Message, Does.Contain(a).And.Contain(b));
    }
}