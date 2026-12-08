using System.Text.Json;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.Blazor.Host;
using MindAttic.Orchestrator.Ui.Contract;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Blazor.Tests.Host;

/// <summary>The generated contract types read and write the protocol's JSON in the Blazor library (M.ORCH-T4185).</summary>
[TestFixture]
public class ContractJsonTests
{
    private const string TabsFixture = """
        {
          "logins": [
            {
              "login": "one@example.test",
              "tabs": [
                { "id": "t1", "kind": "terminal", "title": "Orchestrator", "status": "busy", "color": "#3366cc", "order": "a0", "node": null, "provider": "claude", "repo": "MindAttic.Orchestrator" },
                { "id": "t2", "kind": "chat", "title": "Chat", "status": "asking", "color": null, "order": "a1", "node": "peer", "provider": null, "repo": null }
              ]
            },
            { "login": "two@example.test", "tabs": [] }
          ],
          "pendingMoves": [
            { "sessionId": "s1", "fromLogin": "one@example.test", "toLogin": null, "toName": "Two", "repo": "MindAttic.Orchestrator", "startedUtc": "2026-12-08T12:00:00Z", "tickets": ["M.ORCH-T4185"] }
          ]
        }
        """;

    [Test]
    public void A_tabs_slice_reads_into_the_contract_records()
    {
        var slice = JsonSerializer.Deserialize<TabsSlice>(TabsFixture, ContractJson.Options)!;

        Assert.That(slice.Logins, Has.Count.EqualTo(2));
        Assert.That(slice.Logins[0].Login, Is.EqualTo("one@example.test"));
        Assert.That(slice.Logins[1].Tabs, Is.Empty);

        var terminal = slice.Logins[0].Tabs[0];
        Assert.That(terminal.Id, Is.EqualTo("t1"));
        Assert.That(terminal.Kind, Is.EqualTo(TabKind.Terminal));
        Assert.That(terminal.Status, Is.EqualTo(TabState.Busy));
        Assert.That(terminal.Color, Is.EqualTo("#3366cc"));
        Assert.That(terminal.Node, Is.Null);

        var chat = slice.Logins[0].Tabs[1];
        Assert.That(chat.Kind, Is.EqualTo(TabKind.Chat));
        Assert.That(chat.Status, Is.EqualTo(TabState.Asking));
        Assert.That(chat.Provider, Is.Null);

        var move = slice.PendingMoves.Single();
        Assert.That(move.SessionId, Is.EqualTo("s1"));
        Assert.That(move.ToLogin, Is.Null);
        Assert.That(move.Tickets, Is.EqualTo(new[] { "M.ORCH-T4185" }));
    }

    [Test]
    public void A_tabs_slice_round_trips_to_the_same_json()
    {
        var slice = JsonSerializer.Deserialize<TabsSlice>(TabsFixture, ContractJson.Options)!;

        var written = JsonSerializer.SerializeToNode(slice, ContractJson.Options);

        Assert.That(JsonNode.DeepEquals(written, JsonNode.Parse(TabsFixture)), Is.True, written!.ToJsonString());
    }

    [Test]
    public void An_enum_is_written_as_the_contracts_string()
    {
        Assert.That(JsonSerializer.Serialize(TabState.Asking, ContractJson.Options), Is.EqualTo("\"asking\""));
        Assert.That(JsonSerializer.Deserialize<TabKind>("\"chat\"", ContractJson.Options), Is.EqualTo(TabKind.Chat));
    }

    [Test]
    public void The_client_uses_the_same_options()
    {
        Assert.That(OrchestratorClient.Json, Is.SameAs(ContractJson.Options));
    }

    [Test]
    public void The_tabs_path_and_a_command_name_come_from_the_contract()
    {
        Assert.That(OrchestratorStatePaths.Tabs, Is.EqualTo("tabs"));
        Assert.That(JsonSerializer.SerializeToNode(new CmdTabCloseParams("t1"), ContractJson.Options)!.AsObject(), Has.Count.EqualTo(1));
    }
}
