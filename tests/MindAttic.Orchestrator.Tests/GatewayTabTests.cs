using System.Net;
using MindAttic.Orchestrator.Gateway;
using MindAttic.Orchestrator.Term;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>A hosted session's tab name and colour kept on its host (M.ORCH-T2795): served on <c>GET /sessions</c>, set by
/// <c>PUT /sessions/{id}/tab</c> for an interact token, refused for a watcher.</summary>
public sealed partial class GatewayTests
{
    private static string TabFolder(string paneJson)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gateway-tab-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "s1.pane"), paneJson);
        return dir;
    }

    [Test]
    public async Task A_tab_put_with_an_interact_token_is_kept_and_listed_and_pokes_sessions()
    {
        var dir = TabFolder("{\"Title\":\"RD: Repo\",\"Cwd\":\"C:\\\\x\",\"CustomName\":\"auto\",\"AutoNamed\":true,\"Order\":5}");
        var pokes = new List<MeshPokeEvent>();
        try
        {
            await using var gateway = await TestGateway.StartAsync(tabDirectory: dir, meshPoked: pokes.Add);
            using var http = gateway.Server.CreateClient();
            http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Interact));
            var put = await http.PutAsync("/sessions/s1/tab",
                Json("{\"name\":\"Release work\",\"color\":\"#12ab34\"}"));
            Assert.That(put.StatusCode, Is.EqualTo(HttpStatusCode.OK));

            var listed = Listed(await http.GetStringAsync("/sessions"), "s1");
            Assert.That(listed.GetProperty("tabName").GetString(), Is.EqualTo("Release work"));
            Assert.That(listed.GetProperty("tabColor").GetString(), Is.EqualTo("#12AB34"));
            Assert.That(pokes.Select(p => p.What), Is.EqualTo(new[] { MeshPokeBus.Sessions }));

            var file = File.ReadAllText(Path.Combine(dir, "s1.pane"));
            Assert.That(file, Does.Contain("\"Order\":5").And.Contain("RD: Repo"), "the rest of the tab file is kept");
            Assert.That(file, Does.Not.Contain("AutoNamed"), "a name set here is a hand name");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public async Task A_tab_put_with_a_watch_token_is_refused_and_changes_nothing()
    {
        var dir = TabFolder("{\"Title\":\"RD: Repo\",\"CustomName\":\"Mine\"}");
        try
        {
            await using var gateway = await TestGateway.StartAsync(tabDirectory: dir);
            using var http = gateway.Server.CreateClient();
            http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Watch));
            var put = await http.PutAsync("/sessions/s1/tab", Json("{\"name\":\"Theirs\"}"));
            Assert.That(put.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(Listed(await http.GetStringAsync("/sessions"), "s1").GetProperty("tabName").GetString(), Is.EqualTo("Mine"));

            http.DefaultRequestHeaders.Authorization = new("Bearer", gateway.Token(GatewayScopes.Interact));
            var unknown = await http.PutAsync("/sessions/nope/tab", Json("{\"name\":\"x\"}"));
            Assert.That(unknown.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            var bad = await http.PutAsync("/sessions/s1/tab", Json("{\"color\":\"red\"}"));
            Assert.That(bad.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void A_tab_name_and_colour_clear_with_an_empty_string_and_need_a_tab_file()
    {
        var dir = TabFolder("{\"customName\":\"Old\",\"CustomColor\":\"#000000\"}");
        try
        {
            Assert.That(TermTab.Write("s1", "", null, dir), Is.EqualTo(TermTabResult.Saved));
            Assert.That(TermTab.Read("s1", dir), Is.EqualTo(((string?)null, (string?)"#000000")));
            Assert.That(TermTab.Write("s1", null, "", dir), Is.EqualTo(TermTabResult.Saved));
            Assert.That(TermTab.Read("s1", dir), Is.EqualTo(((string?)null, (string?)null)));
            Assert.That(TermTab.Write("s1", "bad\nname", null, dir), Is.EqualTo(TermTabResult.Invalid));
            Assert.That(TermTab.Write("none", "x", null, dir), Is.EqualTo(TermTabResult.NoTab));
        }
        finally { Directory.Delete(dir, true); }
    }
}
