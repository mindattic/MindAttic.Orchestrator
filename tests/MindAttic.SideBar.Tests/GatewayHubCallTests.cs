using System.Text;
using MindAttic.SideBar.Gateway;
using MindAttic.SideBar.Mesh;
using NUnit.Framework;

namespace MindAttic.SideBar.Tests;

/// <summary>POST /mesh/hub-call's body and answers (M.ORCH-T5603).</summary>
[TestFixture]
public class GatewayHubCallTests
{
    [TestCase("""{"method":"store.members.read","params":{"machine":"omni"}}""", true)]
    [TestCase("""{"method":"store.schema"}""", true)]
    [TestCase("""{"method":"mesh.join","params":{}}""", false)]
    [TestCase("""{"method":"store.schema","params":[1]}""", false)]
    [TestCase("""{"params":{}}""", false)]
    [TestCase("not json", false)]
    public void OnlyAStoreMethodWithObjectParamsIsACall(string body, bool taken) =>
        Assert.That(GatewayHubCall.Parse(Encoding.UTF8.GetBytes(body)) is not null, Is.EqualTo(taken));

    [Test]
    public void TheHubsErrorIsThrownAsItSentIt()
    {
        var e = Assert.Throws<MeshStoreException>(() => HubGatewayCall.Answer("store.now", 429, """{"code":"busy","error":"slow down","retryAfterMs":250}"""))!;
        Assert.That((e.Reason, e.Message, e.RetryAfterMs), Is.EqualTo((MeshStoreException.Busy, "slow down", (int?)250)));
    }

    [TestCase(-1, "it isn't running")]
    [TestCase(404, "")]
    [TestCase(401, "")]
    [TestCase(500, "")]
    [TestCase(200, "not json")]
    public void AGatewayThatCantAnswerIsUnavailable(int status, string body) =>
        Assert.That(Assert.Throws<MeshStoreException>(() => HubGatewayCall.Answer("store.now", status, body))!.Reason, Is.EqualTo(MeshStoreException.Unavailable));

    [Test]
    public void AResultComesBack() =>
        Assert.That(HubGatewayCall.Answer("store.now", 200, """{"dbNow":"x"}""")!["dbNow"]!.GetValue<string>(), Is.EqualTo("x"));
}
