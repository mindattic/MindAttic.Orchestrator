using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Mesh;

/// <summary>Mail between machines on the seam (M.ORCH-T5711, docs/contracts/HUB_STORE.md): callers reach it through
/// <see cref="MeshMail"/>, which on a spoke asks the hub. The sender and the recipient whose mail it is are always the caller, never
/// anything the params say. A store that doesn't serve it throws, so a fake names only what it answers.</summary>
public partial interface IMeshStore
{
    /// <summary><c>store.mail.send</c>: stores <paramref name="mail"/> from the caller as message <paramref name="requestId"/>, once
    /// however often it is sent. The same id with other content, or another sender's, is <see cref="MeshStoreException.Conflict"/>.</summary>
    Task MailSendAsync(string requestId, MeshMail.Draft mail, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.mail.undelivered</c>: up to <paramref name="max"/> of the caller's undelivered messages, oldest first, those after
    /// <paramref name="after"/> when given; fewer, with <see cref="MeshMail.Page.More"/>, when one answer can't hold them.</summary>
    Task<MeshMail.Page> MailUndeliveredAsync(int max, MeshMail.After? after = null, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.mail.find</c>: message <paramref name="id"/>, null when there is none or, from the hub, when the caller neither
    /// sent it nor is sent it.</summary>
    Task<MeshMail.Message?> MailFindAsync(Guid id, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.mail.delivered</c>: <see cref="MeshMail.MarkDelivered"/>.</summary>
    Task<bool> MailDeliveredAsync(string requestId, Guid id, string deliveredTo, CancellationToken cancel = default) => throw new NotSupportedException();

    /// <summary><c>store.mail.read</c>: <see cref="MeshMail.MarkRead"/>.</summary>
    Task<bool> MailReadAsync(string requestId, Guid id, CancellationToken cancel = default) => throw new NotSupportedException();
}

public sealed partial class SqlMeshStore
{
    private MeshMail Mail => new(config, connectTimeoutSeconds);

    public Task MailSendAsync(string requestId, MeshMail.Draft mail, CancellationToken cancel = default)
    {
        Mail.Insert(Guid.Parse(requestId), mail);
        return Task.CompletedTask;
    }

    public Task<MeshMail.Page> MailUndeliveredAsync(int max, MeshMail.After? after = null, CancellationToken cancel = default)
    {
        var messages = Mail.Undelivered(max, after);
        return Task.FromResult(new MeshMail.Page(messages, messages.Count >= max));
    }

    public Task<MeshMail.Message?> MailFindAsync(Guid id, CancellationToken cancel = default) => Task.FromResult(Mail.Find(id));

    public Task<bool> MailDeliveredAsync(string requestId, Guid id, string deliveredTo, CancellationToken cancel = default) =>
        Task.FromResult(Mail.MarkDelivered(id, deliveredTo));

    public Task<bool> MailReadAsync(string requestId, Guid id, CancellationToken cancel = default) => Task.FromResult(Mail.MarkRead(id));
}

public sealed partial class HubMeshStore
{
    public const string MailSend = "store.mail.send", MailUndelivered = "store.mail.undelivered", MailFind = "store.mail.find",
        MailDelivered = "store.mail.delivered", MailRead = "store.mail.read";

    /// <summary>Sent again under its one id, <see cref="ClaimRetries"/> times at most, while its answer is lost. It returns only once the
    /// hub has said the message is stored under that id.</summary>
    public async Task MailSendAsync(string requestId, MeshMail.Draft mail, CancellationToken cancel = default)
    {
        for (var attempt = 0; ; attempt++)
        {
            var args = new JsonObject
            {
                ["requestId"] = requestId, ["to"] = mail.ToMachine, ["toAgent"] = mail.ToAgent, ["toSession"] = mail.ToSession, ["toFolder"] = mail.ToFolder,
                ["fromAgent"] = mail.FromAgent, ["fromSession"] = mail.FromSession, ["unit"] = mail.Unit, ["body"] = mail.Body,
            };
            try
            {
                var stored = Read<Guid>(MailSend, await CallAsync(MailSend, args, cancel).ConfigureAwait(false), "id", inside: true);
                if (stored != Guid.Parse(requestId)) throw new MeshStoreException(MeshStoreException.Unavailable, $"the hub's answer to {MailSend} names another message");
                return;
            }
            catch (MeshStoreException e) when (e.Reason == MeshStoreException.Unavailable && call is not null && attempt < ClaimRetries) { }
        }
    }

    public async Task<MeshMail.Page> MailUndeliveredAsync(int max, MeshMail.After? after = null, CancellationToken cancel = default)
    {
        var args = new JsonObject { ["max"] = max };
        if (after is not null) args["after"] = JsonSerializer.SerializeToNode(after, Json);
        return Read<MeshMail.Page>(MailUndelivered, await CallAsync(MailUndelivered, args, cancel).ConfigureAwait(false), "messages") is { Messages: not null } page
            ? page : throw NoAnswer(MailUndelivered);
    }

    public async Task<MeshMail.Message?> MailFindAsync(Guid id, CancellationToken cancel = default)
    {
        var answer = await CallAsync(MailFind, new JsonObject { ["id"] = id.ToString() }, cancel).ConfigureAwait(false);
        return answer is JsonObject o && o.ContainsKey("message") && o["message"] is null ? null : Read<MeshMail.Message>(MailFind, answer, "message", inside: true);
    }

    public Task<bool> MailDeliveredAsync(string requestId, Guid id, string deliveredTo, CancellationToken cancel = default) =>
        OkAsync(MailDelivered, new JsonObject { ["requestId"] = requestId, ["id"] = id.ToString(), ["to"] = deliveredTo }, cancel);

    public Task<bool> MailReadAsync(string requestId, Guid id, CancellationToken cancel = default) =>
        OkAsync(MailRead, new JsonObject { ["requestId"] = requestId, ["id"] = id.ToString() }, cancel);
}
