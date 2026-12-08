using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using MindAttic.Orchestrator.Mesh.Transport;
using MindAttic.Orchestrator.Rendezvous;
using MindAttic.Orchestrator.Rendezvous.Relay;

// The mesh rendezvous (M.ORCH-T3697): see RendezvousOptions.Usage, docs/electron/mesh-transport.md section 6 and
// docs/electron/rendezvous-runbook.md.
var options = RendezvousOptions.Parse(args, out var error);
if (options is null)
{
    if (error.Length > 0) Console.Error.WriteLine(error);
    Console.Error.WriteLine(RendezvousOptions.Usage);
    return error.Length > 0 ? 2 : 0;
}

var roots = options.Roots.Select(X509CertificateLoader.LoadCertificateFromFile).ToList();
var gate = new RendezvousGate(roots);
using var key = NodeKeys.Load(options.Key!, options.KeyScope)
    ?? throw new InvalidOperationException($"no key in {options.Key}");
// SChannel won't serve an ephemeral key, so the certificate and key go through PKCS#12 in memory (never to disk).
using var withKey = NodeCertificate.WithKey(X509CertificateLoader.LoadCertificateFromFile(options.Cert!), key);
var serverCert = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.EphemeralKeySet);
using var echoKey = serverCert.GetECDsaPrivateKey() ?? throw new InvalidOperationException("the rendezvous certificate has no ECDSA key");

var registry = new RendezvousRegistry(TimeSpan.FromSeconds(options.PresenceSeconds));
if (options.Snapshot is not null) registry.Load(options.Snapshot);
var relay = new RelayHub(new RelayLimits(options.RelayMbps, options.RelayGbPerDay, options.RelaySessions, TimeSpan.FromSeconds(options.RelayPairSeconds)));

var builder = WebApplication.CreateBuilder();
builder.Host.UseWindowsService(s => s.ServiceName = "MindAttic.Orchestrator.Rendezvous");
builder.Services.AddSingleton(registry);
builder.Services.AddHostedService(sp => new ReflexiveEchoService(options.Bind, options.EchoPort, echoKey, sp.GetRequiredService<ILogger<ReflexiveEchoService>>()));
if (options.Snapshot is not null) builder.Services.AddHostedService(_ => new RendezvousSnapshotService(registry, options.Snapshot));
builder.Services.AddHostedService(sp => new RelayMetricsService(relay, TimeSpan.FromSeconds(options.RelayMetricsSeconds), sp.GetRequiredService<ILogger<RelayMetricsService>>()));
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Parse(options.Bind), options.Port, listen => listen.UseHttps(https =>
{
    https.ServerCertificate = serverCert;
    https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
    https.SslProtocols = System.Security.Authentication.SslProtocols.Tls13;
    https.ClientCertificateValidation = (cert, chain, errors) =>
        gate.Check(cert, chain is null ? null : chain.ChainPolicy.ExtraStore.Concat(chain.ChainElements.Select(e => e.Certificate)), out _).Ok;
})));

var app = builder.Build();
app.UseWebSockets();
var log = app.Logger;
var punchLead = TimeSpan.FromMilliseconds(options.PunchLeadMs);

// Every request is from a node that passed the handshake's check; this re-reads who it is and which mesh it belongs to.
(string MeshId, string NodeId)? Caller(HttpContext http) =>
    http.Connection.ClientCertificate is { } cert && NodeCertificate.ReadSan(cert) is { } san ? (san.MeshId, NodeKeys.NodeId(cert)) : null;

app.MapPost("/presence", (HttpContext http, PresenceRequest body) =>
{
    if (Caller(http) is not { } caller) return Results.Unauthorized();
    if (body.NodeId is not null && body.NodeId != caller.NodeId) return Results.Problem("nodeId isn't the certificate's NodeId", statusCode: 403);
    var presence = registry.Register(caller.MeshId, caller.NodeId, body.Candidates, body.NatHint);
    log.LogInformation("presence {NodeId}: {Count} candidates", caller.NodeId, presence.Candidates.Count);
    var observed = http.Connection.RemoteIpAddress is { } ip ? new IPEndPoint(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip, http.Connection.RemotePort).ToString() : null;
    return Results.Ok(new { presence.NodeId, presence.Candidates, presence.NatHint, observed, expiresInSeconds = options.PresenceSeconds });
});

app.MapGet("/peers", (HttpContext http) =>
    Caller(http) is { } caller ? Results.Ok(registry.Peers(caller.MeshId, caller.NodeId)) : Results.Unauthorized());

app.MapPost("/punch", (HttpContext http, PunchRequest body) =>
{
    if (Caller(http) is not { } caller) return Results.Unauthorized();
    if (string.IsNullOrEmpty(body.PeerNodeId)) return Results.BadRequest();
    if (registry.Punch(caller.MeshId, caller.NodeId, body.PeerNodeId, punchLead) is not { } signal) return Results.NotFound();
    log.LogInformation("punch {From} -> {Peer} session {Session}", caller.NodeId, body.PeerNodeId, signal.SessionId);
    return Results.Ok(signal);
});

app.MapGet("/signals", async (HttpContext http, int? waitSeconds) =>
{
    if (Caller(http) is not { } caller) return Results.Unauthorized();
    var wait = TimeSpan.FromSeconds(Math.Clamp(waitSeconds ?? options.SignalWaitSeconds, 0, options.SignalWaitSeconds));
    return Results.Ok(await registry.TakeSignals(caller.MeshId, caller.NodeId, wait, http.RequestAborted));
});

app.MapRelay(relay, Caller);

log.LogInformation("rendezvous serving {Meshes} mesh(es) on {Bind}:{Port}, echo on UDP {EchoPort}", gate.MeshIds.Count, options.Bind, options.Port, options.EchoPort);
await app.RunAsync();
return 0;

internal sealed record PresenceRequest(string? NodeId, List<RendezvousCandidate>? Candidates, string? NatHint);

internal sealed record PunchRequest(string? PeerNodeId);
