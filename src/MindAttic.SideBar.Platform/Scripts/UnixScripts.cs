using System.Text.Json;

namespace MindAttic.SideBar.Platform.Scripts;

/// <summary>macOS' and Linux's generated scripts (M.ORCH-T4260): <c>sh</c> scripts, 0755, and symbolic links. The statusline's
/// JSON work runs in <c>python3</c>, which the agent gate's hooks already need.</summary>
public sealed class UnixScripts : IGeneratedScripts
{
    public string LoginOpenerName => "open-login.sh";

    public string LoginOpener(string email, string browserExe, string profileDirectory) =>
        "#!/bin/sh\n" +
        $"# Written by MindAttic.Orchestrator for {OneLine(email)}'s own sign-in (M.ORCH-T610); edits are overwritten.\n" +
        $"{Sh(browserExe)} {Sh("--user-data-dir=" + profileDirectory)} --no-first-run --no-default-browser-check --new-window \"$1\" >/dev/null 2>&1 &\n";

    public string StatuslineName => "statusline.sh";

    public string StatuslineCommand(string scriptPath) => $"/bin/sh {Sh(scriptPath)}";

    public string Statusline(StatuslineInputs s) => $$"""
        #!/bin/sh
        # Written by MindAttic.Orchestrator for {{OneLine(s.Email)}}'s own Claude login (M.ORCH-T559); edits are overwritten.
        MINDATTIC_STATUSLINE=$(cat <<'PY'
        import json, os, socket, subprocess, sys, time
        from datetime import datetime, timezone
        EMAIL = {{Py(s.Email)}}
        USAGE = {{Py(s.UsagePath)}}
        KIND = {{Py(s.InboxKind)}}
        PIPE = {{Py(s.InboxPipe)}}
        SHARED = {{Py(s.SharedCommand ?? "")}}
        NAME = {{Py(s.Name)}}
        LOOK = {{Py(s.LookPath)}}
        def now(): return datetime.now(timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')
        def compact(o): return json.dumps(o, separators=(',', ':'))
        raw = sys.stdin.read()
        try: j = json.loads(raw)
        except Exception: j = None
        if isinstance(j, dict) and j.get('rate_limits'):
            try:
                new = j['rate_limits'].get('five_hour')
                stale = bool(new) and new.get('resets_at') is not None and float(new['resets_at']) <= time.time()
                if not stale and new and new.get('used_percentage') is not None and os.path.exists(USAGE):
                    try:
                        with open(USAGE) as f: old = json.load(f)['rate_limits']['five_hour']
                        stale = bool(old) and str(old.get('resets_at')) == str(new.get('resets_at')) and float(new['used_percentage']) <= float(old['used_percentage'])
                    except Exception: pass
                at = now()
                # A reply naming no 5-hour window doesn't end the one the file holds (M.ORCH-T5575): until it resets, in the same week
                # (so the same account), it is kept with its own time; only a higher week is taken in.
                if not new and os.path.exists(USAGE):
                    text = ''
                    try:
                        with open(USAGE) as f: text = f.read()
                    except Exception: stale = True
                    try:
                        kept = json.loads(text)
                        old, was, week = kept['rate_limits'].get('five_hour'), kept['rate_limits'].get('seven_day'), j['rate_limits'].get('seven_day')
                        if old and float(old['resets_at']) > time.time() and (not week or (was and str(was.get('resets_at')) == str(week.get('resets_at')))):
                            if week and float(week['used_percentage']) > float(was['used_percentage']):
                                at, j['rate_limits']['five_hour'] = kept['at'], old
                            else: stale = True
                    except Exception: pass
                if not stale:
                    tmp = '%s.%d.tmp' % (USAGE, os.getpid())
                    with open(tmp, 'w') as f: f.write(compact({'rate_limits': j['rate_limits'], 'at': at}))
                    os.replace(tmp, USAGE)
                    # Said on the daemon's status inbox at once (M.ORCH-T892). Best effort: anything that fails is skipped within ~50ms.
                    try:
                        line = compact({'kind': KIND, 'v': 1, 'at': now(), 'pid': os.getpid(), 'payload': {'path': USAGE, 'email': EMAIL} })
                        sock = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
                        sock.settimeout(0.05)
                        try:
                            sock.connect(PIPE)
                            sock.sendall((line + '\n').encode('utf-8'))
                        finally: sock.close()
                    except Exception: pass
            except Exception: pass
            try:
                del j['rate_limits']
                raw = compact(j)
            except Exception: pass
        out = ''
        if SHARED:
            try: out = subprocess.run(['/bin/sh', '-c', SHARED], input=raw, capture_output=True, text=True, timeout=10).stdout.rstrip()
            except Exception: pass
        # The login's name (M.ORCH-T614): its look file's alias while that's for this email, else the default.
        name = NAME
        try:
            with open(LOOK) as f: look = json.load(f)
            who = str(look.get('email') or '').strip()
            alias = str(look.get('alias') or '').strip()
            if (not who or who.lower() == EMAIL.lower()) and alias: name = alias
        except Exception: pass
        tag = '\x1b[2m[%s]\x1b[0m' % name
        if out:
            lines = out.splitlines()
            lines[0] = lines[0] + '  ' + tag
            print('\n'.join(lines))
        else: print(tag)
        PY
        )
        exec python3 -c "$MINDATTIC_STATUSLINE"
        """.Replace("\r\n", "\n") + "\n";

    public string? LinkFolder(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
    }

    public void MakeRunnable(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public string UnsetEnv(IReadOnlyCollection<string> names) => $"unset {string.Join(' ', names)}; ";

    /// <summary>None: <c>sh</c> can't reach the Keychain's or Secret Service's seal, so the caller unseals it in .NET and puts it
    /// on the pane's process environment.</summary>
    public string? UnsealEnv(string variable, string sealedBase64, string entropy, string onFailure) => null;

    /// <summary>A <c>sh</c> single-quoted string of <paramref name="text"/>.</summary>
    public static string Sh(string text) => "'" + text.Replace("'", "'\\''") + "'";

    /// <summary>A Python string literal of <paramref name="text"/> (a JSON string is one; non-ASCII is escaped).</summary>
    private static string Py(string text) => JsonSerializer.Serialize(text);

    private static string OneLine(string text) => text.Replace("\r", "").Replace("\n", "");
}
