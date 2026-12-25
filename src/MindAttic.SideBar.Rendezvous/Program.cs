using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using MindAttic.SideBar.Mesh.Transport;
using MindAttic.SideBar.Platform.Secrets;
using MindAttic.SideBar.Rendezvous;
using MindAttic.SideBar.Rendezvous.Relay;

// The mesh rendezvous (M.ORCH-T3697): see RendezvousOptions.Usage, docs/electron/mesh-transport.md section 6 and
// docs/electron/rendezvous-runbook.md.
if (args is ["keygen", .. var keygenArgs])
{
    var keygen = RendezvousOptions.ParseKeygen(keygenArgs, out var keygenError);
    if (keygen is null)
    {
        if (keygenError.Length > 0) Console.Error.WriteLine(keygenError);
        Console.Error.WriteLine(RendezvousOptions.Usage);
        return keygenError.Length > 0 ? 2 : 0;
    }
    if (File.Exists(keygen.Key)) { Console.Error.WriteLine($"{keygen.Key} already exists; it is left as it is."); return 1; }
    using var made = NodeKeys.Create();
    RendezvousKeyFile.Save(made, keygen.Key!, keygen.KeyScope);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(keygen.Csr!))!);
    File.WriteAllText(keygen.Csr!, PemEncoding.WriteString("CERTIFICATE REQUEST", Enrolment.CreateRequest(made, Environment.MachineName)));
    var kept = RendezvousKeyFile.UsesPem(keygen.Key!, OperatingSystem.IsWindows())
        ? "written as PEM (owner only)" : $"sealed ({(keygen.KeyScope == SecretScope.Machine ? "machine" : "user")} scope)";
    Console.WriteLine($"Key {NodeKeys.NodeId(made)[..8]} {kept} in {keygen.Key}; "
        + $"its certificate request is {keygen.Csr}. On an issuer: orchestrator mesh rendezvous issue <csr> --name <host> --out <cer>.");
    return 0;
}

var options = RendezvousOptions.Parse(args, out var error);
if (options is null)
{
    if (error.Length > 0) Console.Error.WriteLine(error);
    Console.Error.WriteLine(RendezvousOptions.Usage);
    return error.Length > 0 ? 2 : 0;
}

var roots = options.Roots.Select(X509CertificateLoader.LoadCertificateFromFile).ToList();
var rosters = new RendezvousRosters(options.Rosters ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.Key!))!, "rosters"), roots);
var gate = new RendezvousGate(roots, rosters.Refuses);
using var key = RendezvousKeyFile.Load(options.Key!, options.KeyScope)
    ?? throw new InvalidOperationException($"no key in {options.Key}");
// The certificate file is the DER certificate alone, or PEM with its issuer's after it (as orchestrator mesh rendezvous issue
// writes it), which is sent with it so nodes can chain it to the root.
var certs = new X509Certificate2Collection();
if (File.ReadAllText(options.Cert!).Contains("-----BEGIN CERTIFICATE-----", StringComparison.Ordinal)) certs.ImportFromPemFile(options.Cert!);
else certs.Add(X509CertificateLoader.LoadCertificateFromFile(options.Cert!));
// SChannel won't serve an ephemeral key; NodeCertificate.ForTls gives it one it can (M.ORCH-T4832).
var serverCert = NodeCertificate.ForTls(certs[0], key);
using var echoKey = serverCert.GetECDsaPrivateKey() ?? throw new InvalidOperationException("the rendezvous certificate has no ECDSA key");

var registry = new RendezvousRegistry(TimeSpan.FromSeconds(options.PresenceSeconds));
if (options.Snapshot is not null) registry.Load(options.Snapshot);
var relay = new RelayHub(new RelayLimits(options.RelayMbps, options.RelayGbPerDay, options.RelaySessions, TimeSpan.FromSeconds(options.RelayPairSeconds)));

var limits = new RendezvousLimits(options);

var builder = WebApplication.CreateBuilder();
// The audit line is the one line a request gets (M.ORCH-T5193); ASP.NET's own would add its whole path and query.
builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddRequestTimeouts(timeouts => timeouts.DefaultPolicy = new RequestTimeoutPolicy { Timeout = limits.Request });
// Each does nothing outside its own service manager. Under systemd (M.ORCH-T5180) it says when it is ready (Type=notify), stops
// on SIGTERM and logs in the journal's format.
builder.Host.UseWindowsService(s => s.ServiceName = "MindAttic.Orchestrator.Rendezvous");
builder.Host.UseSystemd();
builder.Services.AddSingleton(registry);
builder.Services.AddHostedService(sp => new ReflexiveEchoService(options.Bind, options.EchoPort, echoKey,
    new SourceRate(options.EchoPerMinute, TimeSpan.FromMinutes(1), options.TrackedSources), sp.GetRequiredService<ILogger<ReflexiveEchoService>>()));
if (options.Snapshot is not null) builder.Services.AddHostedService(_ => new RendezvousSnapshotService(registry, options.Snapshot));
builder.Services.AddHostedService(sp => new RelayMetricsService(relay, TimeSpan.FromSeconds(options.RelayMetricsSeconds), sp.GetRequiredService<ILogger<RelayMetricsService>>()));
builder.WebHost.ConfigureKestrel(kestrel =>
{
    limits.Apply(kestrel.Limits);
    kestrel.Listen(IPAddress.Parse(options.Bind), options.Port, listen =>
    {
        listen.Use(limits.BeforeTls);
        listen.UseHttps(Tls);
        listen.Use(limits.AfterTls);
    });
});

void Tls(HttpsConnectionAdapterOptions https)
{
    https.HandshakeTimeout = limits.Headers;
    https.ServerCertificate = serverCert;
    https.ServerCertificateChain = [.. certs.Skip(1)];
    // Allowed, not required, so a joiner with no certificate yet can reach the join mailbox (M.ORCH-T4493); a certificate that
    // is presented must still pass the gate, and every other route answers 401 without one.
    https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
    https.SslProtocols = System.Security.Authentication.SslProtocols.Tls13;
    https.ClientCertificateValidation = (cert, chain, errors) =>
        gate.Check(cert, chain is null ? null : chain.ChainPolicy.ExtraStore.Concat(chain.ChainElements.Select(e => e.Certificate)), out _).Ok;
}

var app = builder.Build();
var log = app.Logger;
limits.Log = log;
var punchLead = TimeSpan.FromMilliseconds(options.PunchLeadMs);

// Every request is from a node that passed the handshake's check; this re-reads who it is and which mesh it belongs to, and
// refuses a node revoked since its connection opened.
(string MeshId, string NodeId)? Caller(HttpContext http) =>
    http.Connection.ClientCertificate is { } cert && NodeCertificate.ReadSan(cert) is { } san && NodeKeys.NodeId(cert) is var nodeId
        && !rosters.Refuses(san.MeshId, nodeId) ? (san.MeshId, nodeId) : null;

app.UseRequestAudit(Caller);
app.UseWebSockets();

// The joiner's two mailbox routes are the only ones a caller without a mesh certificate reaches; the rest stop here with 401
// before any body is read.
app.Use(async (http, next) =>
{
    // Exactly /join/{handle} and /join/{handle}/collect (M.ORCH-T4552); the issuer's /answer and anything else need a certificate.
    var joiner = HttpMethods.IsPost(http.Request.Method) && http.Request.Path.StartsWithSegments("/join", StringComparison.OrdinalIgnoreCase, out var rest)
        && rest.Value?.Split('/') is { } parts && parts[0].Length == 0
        && (parts.Length == 2 && parts[1].Length > 0
            || parts.Length == 3 && parts[1].Length > 0 && parts[2].Equals("collect", StringComparison.OrdinalIgnoreCase));
    // The db tunnel's link (M.ORCH-T4647) proves the member inside the WebSocket, as a Gateway's /mesh/link does.
    var link = options.DbTunnelTarget > 0 && HttpMethods.IsGet(http.Request.Method)
        && http.Request.Path.Equals(DbTunnelEndpoint.Route, StringComparison.OrdinalIgnoreCase);
    var admitted = Caller(http) is not null;
    if (admitted) limits.Admitted(http);
    else if (!joiner && !link)
    {
        limits.Refused(http);
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next(http);
});
app.UseRequestTimeouts();

app.MapPost("/presence", (HttpContext http, PresenceRequest body) =>
{
    if (Caller(http) is not { } caller) return Results.Unauthorized();
    if (body.NodeId is not null && body.NodeId != caller.NodeId) return Results.Problem("nodeId isn't the certificate's NodeId", statusCode: 403);
    var presence = registry.Register(caller.MeshId, caller.NodeId, body.Candidates, body.NatHint);
    log.LogInformation("presence {NodeId}: {Count} candidates", caller.NodeId, presence.Candidates.Count);
    var observed = http.Connection.RemoteIpAddress is { } ip ? new IPEndPoint(ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip, http.Connection.RemotePort).ToString() : null;
    return Results.Ok(new { presence.NodeId, presence.Candidates, presence.NatHint, observed, expiresInSeconds = options.PresenceSeconds,
        roster = rosters.Signed(caller.MeshId) });
});

app.MapGet("/roster", (HttpContext http) =>
    Caller(http) is { } caller ? Results.Ok(rosters.Signed(caller.MeshId)) : Results.Unauthorized());

app.MapPost("/roster", (HttpContext http, RevocationList body) =>
{
    if (Caller(http) is not { } caller) return Results.Unauthorized();
    var (problem, refused) = rosters.Offer(caller.MeshId, body, DateTimeOffset.UtcNow);
    if (problem is not null) return Results.Problem(problem, statusCode: 409);
    foreach (var nodeId in refused)
    {
        registry.Drop(caller.MeshId, nodeId);
        relay.Drop(caller.MeshId, nodeId);
    }
    log.LogInformation("roster version {Version} kept from {NodeId}; {Refused} node(s) refused", body.Read()?.Version, caller.NodeId, refused.Count);
    return Results.Ok(new { version = body.Read()?.Version });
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
app.MapJoinMailbox(new JoinMailbox(TimeSpan.FromMinutes(options.JoinMinutes), options.JoinAttempts), TimeSpan.FromSeconds(options.SignalWaitSeconds), Caller);
await using var dbTunnel = options.DbTunnelTarget > 0 ? app.MapDbTunnel(serverCert, certs, roots, rosters, options.DbTunnelTarget, limits) : null;

log.LogInformation("rendezvous serving {Meshes} mesh(es) on {Bind}:{Port}, echo on UDP {EchoPort}", gate.MeshIds.Count, options.Bind, options.Port, options.EchoPort);
await app.RunAsync();
return 0;

internal sealed record PresenceRequest(string? NodeId, List<RendezvousCandidate>? Candidates, string? NatHint);

internal sealed record PunchRequest(string? PeerNodeId);
