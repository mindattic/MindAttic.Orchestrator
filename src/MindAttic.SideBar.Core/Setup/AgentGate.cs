using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindAttic.SideBar.Setup;

/// <summary>
/// The pace gate: a Claude Code PreToolUse hook in <c>~/.claude/settings.json</c> that holds each tool
/// call for the <c>pace_delay_seconds</c> the pacer writes into <c>rl-status.json</c>, so running agents
/// slow down while the burn won't last until the reset, instead of running into the wall. It re-reads the
/// file while it waits, so a hold lifted mid-wait ends at once, and ignores a file nobody refreshes.
/// </summary>
public static class AgentGate
{
    /// <summary>File name of the generated pace-gate hook script.</summary>
    public const string ScriptName = "pace-gate.py";

    /// <summary>The pace gate's body beside its hook script, which only imports it (M.ORCH-T2212): run as __main__, ~3,000
    /// lines were recompiled on every tool call; imported, Python keeps the compiled code in <c>__pycache__</c>.</summary>
    public const string ModuleName = "pace_gate_impl.py";

    /// <summary>The context gate's body beside its hook script; see <see cref="ModuleName"/>.</summary>
    public const string ContextModuleName = "context_gate_impl.py";

    /// <summary>A hook script that runs the gate body in <paramref name="module"/>, found beside it even when Python
    /// leaves the script's folder off <c>sys.path</c> (PYTHONSAFEPATH).</summary>
    internal static string Stub(string module) => $"""
        #!/usr/bin/env python3
        # MindAttic.Orchestrator's hook (written by the orchestrator; edits are overwritten). Its body is {module}.
        import os, sys
        try:
            sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
            import {Path.GetFileNameWithoutExtension(module)}
        except SystemExit:
            raise
        except BaseException as e:
            sys.stderr.write(os.path.basename(__file__) + " failed open: " + type(e).__name__ + ": " + str(e) + "\n")
            sys.exit(0)

        """.Replace("\r\n", "\n");

    /// <summary>Claude Code's limit on the hook; above <see cref="MaxHoldSeconds"/> so a hold is never cut off as a failure.</summary>
    public const int HookTimeoutSeconds = 330;

    /// <summary>The context gate's hooks' timeout: 10s, then 60s, timed out on a RAM-pegged machine and dropped the prompt's notes (M.ORCH-T683, M.ORCH-T5473).</summary>
    public const int ContextHookTimeoutSeconds = 300;

    /// <summary>How long the context gate's Stop hook lets its slow asks run in all (M.ORCH-T1005), well under
    /// <see cref="ContextHookTimeoutSeconds"/>: Python's start, the save and the answer still fit after it.</summary>
    public const int StopHookBudgetSeconds = 45;

    /// <summary>The longest, in seconds, the pace gate holds a prompt before letting it through.</summary>
    public const int MaxHoldSeconds = 300;

    /// <summary>How often, in seconds, Claude Code re-runs the status line command (written as <c>refreshInterval</c>).</summary>
    public const int StatusLineRefreshSeconds = 60;

    /// <summary>The hooks' timings written into the scripts <see cref="Ensure"/> writes; each defaults to its constant here and
    /// is set from the Vault settings of the same names (M.ORCH-T2829).</summary>
    public sealed record GateTunables(
        int StopHookBudgetSeconds = AgentGate.StopHookBudgetSeconds,
        int MaxHoldSeconds = AgentGate.MaxHoldSeconds,
        int StatusLineRefreshSeconds = AgentGate.StatusLineRefreshSeconds,
        int StopLatchFallbackSeconds = AgentGate.StopLatchFallbackSeconds,
        int SlotLifeSeconds = AgentGate.SlotLifeSeconds,
        int WantLifeSeconds = AgentGate.WantLifeSeconds,
        int SubagentMarkLifeHours = AgentGate.SubagentMarkLifeHours,
        int StaleStopLatchSeconds = AgentGate.StaleStopLatchSeconds,
        int GrantReadSeconds = AgentGate.GrantReadSeconds,
        bool NewClisPaced = false)
    {
        public static GateTunables From(Settings.OrchestratorSettings s) => new(
            s.StopHookBudgetSeconds, s.MaxHoldSeconds, s.StatusLineRefreshSeconds, s.StopLatchFallbackSeconds, s.SlotLifeSeconds, s.WantLifeSeconds,
            s.SubagentMarkLifeHours, s.StaleStopLatchSeconds, s.GrantReadSeconds, s.NewClisPaced);
    }

    /// <summary>The timings the next written scripts carry; set from the settings before <see cref="Ensure"/> runs.</summary>
    public static GateTunables Tunables { get; set; } = new();

    /// <summary>Claude Code's per-user config folder (<c>~/.claude</c>), where hooks and settings are written.</summary>
    public static string ClaudeDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    /// <summary>Python shared by both hooks: the claude.exe process the hook runs under (through the
    /// shell between), so a CLI can be typed into or exempted by process, not by session. Another CLI's process is found by
    /// passing its exe name prefixes as <c>names</c> (Codex's or Gemini's, for their activity records, M.ORCH-T964).</summary>
    private const string CliPid = """
        def cli_pid(names=("claude.exe",)):
            try:
                import ctypes, os
                from ctypes import wintypes
                class Entry(ctypes.Structure):
                    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("th32ProcessID", wintypes.DWORD),
                                ("th32DefaultHeapID", ctypes.c_size_t), ("th32ModuleID", wintypes.DWORD), ("cntThreads", wintypes.DWORD),
                                ("th32ParentProcessID", wintypes.DWORD), ("pcPriClassBase", ctypes.c_long), ("dwFlags", wintypes.DWORD),
                                ("szExeFile", ctypes.c_char * 260)]
                k = ctypes.windll.kernel32
                k.CreateToolhelp32Snapshot.restype = wintypes.HANDLE
                snap = k.CreateToolhelp32Snapshot(2, 0)
                procs, e = {}, Entry()
                e.dwSize = ctypes.sizeof(Entry)
                ok = k.Process32First(snap, ctypes.byref(e))
                while ok:
                    procs[e.th32ProcessID] = (e.th32ParentProcessID, e.szExeFile.decode(errors="ignore").lower())
                    ok = k.Process32Next(snap, ctypes.byref(e))
                k.CloseHandle(snap)
                pid = os.getpid()
                for _ in range(8):
                    pid = procs.get(pid, (0, ""))[0]
                    if not pid:
                        return None
                    if procs.get(pid, (0, ""))[1].startswith(names):  # or claude.exe.old.N, once the updater renames it
                        return pid
            except Exception:
                pass
            return None
        """;

    /// <summary>
    /// Python for a CLI on its own Claude login (M.ORCH-T559, <see cref="Sessions.AccountDirs"/>; needs <c>os</c> and
    /// <c>Path</c>): <c>PROFILE_DIR</c> is the account's own config folder when <c>CLAUDE_CONFIG_DIR</c> names one other than
    /// <c>~/.claude</c>, else None. Such a CLI is paced on its account alone: its status, Claude's meter and its sign-in are
    /// read from that folder (<c>CLAUDE_HOME</c>, <c>CLAUDE_JSON</c>), and its subagents' marks, slots and wants are kept in
    /// that folder's <c>session-context</c> (<c>SUBAGENT_MARKS</c>), never the shared tables, so one account's subagents
    /// never fill another's allowance. Everything else (turn state, /allocate) stays shared.
    /// </summary>
    internal static string ProfilePython => """
        def _profile_dir():
            d = os.environ.get("CLAUDE_CONFIG_DIR")
            if not d:
                return None
            try:
                p = Path(d).expanduser().resolve()
                return None if p == (Path.home() / ".claude").resolve() else p
            except Exception:
                return None
        PROFILE_DIR = _profile_dir()
        CLAUDE_HOME = PROFILE_DIR or (Path.home() / ".claude")
        CLAUDE_JSON = (PROFILE_DIR / ".claude.json") if PROFILE_DIR else (Path.home() / ".claude.json")
        SUBAGENT_MARKS = (PROFILE_DIR / "session-context") if PROFILE_DIR else (Path.home() / ".claude" / "session-context")
        """;

    /// <summary>
    /// Python shared by both hooks (needs <c>json</c>, <c>os</c>, <c>time</c>, <c>datetime</c> and <c>Path</c>): the never-over line
    /// without the orchestrator. While the daemon keeps <c>rl-status.json</c> fresh it decides the stop; if it dies or
    /// stalls, the hooks used to treat the stale file as "no pacing", so nothing stopped a window passing the limit.
    /// Claude Code's own 5-hour percent (the shared statusline saves it every minute) stands in, and a stale file is
    /// reported as the daemon being down (M.ORCH-T167).
    /// <para>A stop, once seen, is latched until its window resets (<see cref="StopLatchName"/>, M.ORCH-T196). Every open
    /// session's statusline rewrites <c>claude-usage.json</c> each minute with its own last percent, so an idle one turned
    /// Claude's 99% back into 85% once a minute and every call held at the stop went through; and a daemon that stalled
    /// right after writing its stop let the stop lapse with its file. Usage in a window never goes down, so neither can.</para>
    /// <para>All of that is one account's usage (<see cref="Budget.ClaudeAccount"/>). Only what's tied to the account signed in
    /// now counts: a latch is kept per account, a <c>claude-usage.json</c> reading must be that account's once another has been
    /// signed in, and an orchestrator status from before the switch is the old account's. A /login to an account with room
    /// left used to stay locked out at the old one's weekly stop until it reset; going back to it brings its stop back.</para>
    /// <para>A CLI billed elsewhere (an API key, a gateway, a cloud provider: <c>session_auth</c>) spends none of the
    /// subscription's windows, so no stop or pace holds it.</para>
    /// <para>A login has a 5-hour window only on positive evidence (<c>has_five_hour_window</c>, M.ORCH-T4561, as
    /// <see cref="Budget.AccountPacer.HasFiveHourWindow"/>): Claude's newest reading names <c>rate_limits.five_hour</c> and the
    /// status doesn't say <c>no_five_hour_window</c>. Without one, no 5-hour stop, cutoff or latch holds it; only the week's.</para>
    /// <para>The one stop such a CLI has is money (M.ORCH-T955): a CLI on the API key person's own login
    /// (<see cref="Billing.ApiKeyPerson"/>) is refused once its starting credit is spent (<c>api_credit_stop</c>, needs
    /// <c>orch_settings</c> and <c>ORCH_DIR</c>), from the <c>ApiCreditUsd</c>/<c>ApiCreditSinceUtc</c> settings and the
    /// daemon's spend ledger (<see cref="Billing.ApiSpendLedger"/>), summed as <see cref="Billing.ApiSpendLedger.Spend"/> does: a
    /// settings read and one small file, no network call. No credit set, or either unreadable, refuses nothing (fail-open).</para>
    /// </summary>
    internal static string ClaudeUsagePython => $$"""
        {{ProfilePython}}
        STOP_PERCENT = {{StopPercent}}
        LATCH = Path.home() / ".claude" / "session-context" / "{{StopLatchName}}"
        ACCOUNT = Path.home() / ".claude" / "session-context" / "{{Budget.ClaudeAccount.FileName}}"
        HISTORY_KEPT = {{(int)Budget.ClaudeAccount.HistoryKept.TotalSeconds}}
        def read_json(path):
            # A file being replaced can't be opened for a moment on Windows: that's a retry, not a missing file.
            for _ in range(20):
                try:
                    return json.loads(path.read_text(encoding="utf-8-sig"))
                except PermissionError:
                    time.sleep(0.05)
            raise PermissionError(str(path))
        RL_STATUS = CLAUDE_HOME / "rl-status.json"
        _no_five = []
        def no_five_hour_window():
            # Hard rule (owner 2026-12-08): an Ultra login has no 5-hour window, so no gate here ever stops, holds or refuses it
            # for one, whatever rl-status, Claude's meter or a latch says, daemon up or down; only its week can. The plan is
            # read as AccountProfile.PlanOf reads it: organizationType claude_ultra, or a Max organization (or none named)
            # whose rate-limit tier is max_20x. Read once per hook run: .claude.json can run to megabytes.
            if not _no_five:
                ultra = False
                try:
                    config = claude_config()
                    oauth = config.get("oauthAccount") if isinstance(config, dict) else None
                    if isinstance(oauth, dict):
                        kind = oauth.get("organizationType") if isinstance(oauth.get("organizationType"), str) else ""
                        tier = oauth.get("userRateLimitTier") or oauth.get("organizationRateLimitTier")
                        tier = tier if isinstance(tier, str) else ""
                        ultra = kind == "claude_ultra" or (kind in ("", "claude_max") and "max_20x" in tier)
                except Exception:
                    ultra = False
                _no_five.append(ultra)
            return _no_five[0]
        def without_five_hour_stop(s):
            # The status with any stop that isn't the week's taken out, for a login with no 5-hour window (the hard rule above).
            if not isinstance(s, dict) or not no_five_hour_window():
                return s
            s = dict(s)
            if s.get("stop") and s.get("stop_window") not in ("weekly", "locked", "borrowed"):  # a lock isn't a window's stop (M.ORCH-T4945)
                for key in ("stop", "stop_note", "stop_until", "stop_window"):
                    s.pop(key, None)
            s.pop("stop_percent", None)
            return s
        def rl_status():
            return without_five_hour_stop(rl_status_raw())
        def rl_status_raw():
            # The orchestrator's pace status (M.ORCH-T526): its rl-status row in the database (needs orch_rows), or
            # rl-status.json, the same status exported for readers outside the orchestrator (and all a daemon from before the
            # move writes), whichever was written later. A database held by a write isn't waited on long: the file stands in.
            # Raises when there's neither. A CLI on its own login (M.ORCH-T559) reads only its account's file: the row is the
            # global login's pace.
            found = []
            rows = None if PROFILE_DIR else orch_rows("SELECT value FROM state WHERE name = ?", ("{{Budget.RateLimitStatusWriter.StateName}}",), timeout=1, path=ORCH_LOCAL_DB)
            if rows:
                try:
                    s = json.loads(rows[0][0])
                    if isinstance(s, dict):
                        found.append(s)
                except Exception:
                    pass
            try:
                s = read_json(RL_STATUS)
                if isinstance(s, dict):
                    found.append(s)
            except Exception:
                if not found:
                    raise
            if not found:
                raise ValueError("no status")
            return without_five_hour(max(found, key=lambda s: str(s.get("timestamp") or "")))
        def write_json(path, value):
            tmp = path.with_name(path.name + "." + str(os.getpid()) + ".tmp")
            try:
                path.parent.mkdir(parents=True, exist_ok=True)
                tmp.write_text(json.dumps(value))
                for _ in range(20):
                    try:
                        os.replace(tmp, path)
                        return
                    except PermissionError:
                        time.sleep(0.05)
            except Exception:
                pass
            try:
                tmp.unlink()
            except Exception:
                pass
        def claude_config():
            # Retried like read_json: CLAUDE_JSON is rewritten often (Claude Code itself, set_aside_key's own replace), and a
            # hook that reads it mid-write sees either a sharing violation (PermissionError) or truncated, undecodable JSON
            # (ValueError) on Windows, not a missing file; without the retry that read {} and config_account() took it for
            # signed out until the next tool call. None (not {}) when the retries ran out still locked or undecodable: that is
            # "couldn't read it", not "no account configured", and every caller keeps its last known state for it (M.ORCH-T2347).
            for _ in range(20):
                try:
                    config = json.loads(CLAUDE_JSON.read_text(encoding="utf-8", errors="ignore"))
                    return config if isinstance(config, dict) else {}
                except (PermissionError, ValueError):
                    time.sleep(0.05)
                except FileNotFoundError:
                    return {}
                except Exception:
                    return None  # any other read failure is "couldn't read it", not "no account configured"
            return None
        def config_account(config):
            # Keyed as ClaudeAccount.Current: a Claude login by account and organization, an API key as "{{Budget.ClaudeAccount.ApiKey}}"; None signed out.
            text = lambda o, k: o.get(k) if isinstance(o, dict) and isinstance(o.get(k), str) and o.get(k) else None
            oauth = config.get("oauthAccount")
            if text(oauth, "accountUuid"):
                return text(oauth, "accountUuid") + ("/" + text(oauth, "organizationUuid") if text(oauth, "organizationUuid") else "")
            if text(config, "primaryApiKey"):
                return "{{Budget.ClaudeAccount.ApiKey}}"
            responses = config.get("customApiKeyResponses")
            approved = responses.get("approved") if isinstance(responses, dict) else None
            return "{{Budget.ClaudeAccount.ApiKey}}" if isinstance(approved, list) and approved else None
        _account = []
        def account():
            # (the account signed in, or the last one while signed out; the epochs [(from, to)] it was signed in; the record).
            # A move to another account closes the last span and opens one for it; the daemon keeps the same record, so whichever
            # sees a switch first dates it for both. ("", [], {}) when no account was ever seen.
            if _account:
                return _account[0]
            result = ("", [], {})
            if PROFILE_DIR:
                # A CLI on its own login (M.ORCH-T559) is that one account for its whole life: it has no switches, and the
                # shared record is the global login's, so it's never written from here.
                config = claude_config()
                if config is None:
                    return ("", [], {})  # unreadable just now: not cached, so the next call reads it again
                signed = config_account(config) or ""
                _account.append((signed, [(0.0, None)] if signed else [], {}))
                return _account[0]
            try:
                config = claude_config()
                if config is None:
                    return ("", [], {})  # unreadable just now: unknown, not signed out; not cached, the next call retries
                signed = config_account(config)
                try:
                    seen = exported_mark("{{Budget.ClaudeAccount.StateName}}", ACCOUNT) or {}  # M.ORCH-T528
                except Exception:
                    seen = {}
                spans = [dict(x) for x in seen.get("spans") or [] if isinstance(x, dict) and x.get("account") and x.get("from") is not None]
                if not spans and seen.get("account") and seen.get("since"):
                    spans = [{"account": seen["account"], "from": float(seen["since"]), "to": None}]  # recorded before spans were kept
                current = spans[-1]["account"] if spans else None
                changed = False
                if signed and current and "/" not in current and signed.startswith(current + "/"):
                    # Recorded before the organization was part of the key: the same sign-in, so keep its dates.
                    for x in spans:
                        if x["account"] == current:
                            x["account"] = signed
                    current, changed = signed, True
                if signed and signed != current:
                    now = time.time()
                    if spans:
                        spans[-1]["to"] = now
                    spans.append({"account": signed, "from": now, "to": None})
                    current, changed = signed, True
                # A closed span ages out on every read, not only at the next switch, or one /login counts as a switch for good.
                kept = [x for x in spans if x.get("to") is None or time.time() - float(x["to"]) <= HISTORY_KEPT]
                if kept and len(kept) != len(spans):
                    spans, changed = kept, True
                if changed:
                    seen.update(account=current, since=spans[-1]["from"], spans=spans)
                    write_exported_mark("{{Budget.ClaudeAccount.StateName}}", ACCOUNT, seen)
                if current:
                    result = (current, [(float(x["from"]), None if x.get("to") is None else float(x["to"])) for x in spans if x["account"] == current], seen)
            except Exception:
                pass
            _account.append(result)
            return result
        def account_tag():
            # The current account, for a gate event (M.ORCH-T774); None rather than raising, so a call on the stop path (not
            # every caller of log_gate_event wraps it) can never fail a refusal just for want of a tag.
            try:
                return account()[0] or None
            except Exception:
                return None
        def switched_at():
            # When the sign-in last moved to the current account (epoch; 0 when no account was ever seen).
            spans = account()[1]
            return spans[-1][0] if spans else 0.0
        def before_switch(stamp, to_the_second=False):
            # Whether an ISO time (a report's or a status file's) is from before the sign-in moved to the current account; never
            # before the first account seen (its first sight isn't a move from anything). rl-status.json's timestamp is cut to
            # the second, so the status the daemon writes in the second of the switch isn't taken for an older one (M.ORCH-T325).
            current, _, seen = account()
            since = switched_at()
            if not since or all(x.get("account") == current for x in seen.get("spans") or []):
                return False
            try:
                return datetime.fromisoformat(str(stamp).replace("Z", "+00:00")).timestamp() < (int(since) if to_the_second else since)
            except Exception:
                return True
        def owns(usage):
            # Whether a claude-usage.json reading is the current account's (ClaudeAccount.Owns). Every open CLI's statusline
            # restamps its own last reply, so after a /login the others keep writing the old account's percent as new. Once
            # another account has been signed in, only a reading the daemon's meter probe tagged with this account, or one whose
            # windows were already confirmed for it, counts.
            current, _, seen = account()
            if usage.get("account"):
                return usage["account"] == current
            if not current or all(x.get("account") == current for x in seen.get("spans") or []):
                return True
            confirmed = seen.get("confirmed") if isinstance(seen.get("confirmed"), dict) else {}
            mine = confirmed.get(current) if isinstance(confirmed.get(current), dict) else None
            if not mine:
                return False
            limits = usage.get("rate_limits") or {}
            reset = lambda w: float(w["resets_at"]) if isinstance(w, dict) and w.get("resets_at") is not None else None
            same = lambda a, b: a is not None and b is not None and abs(float(a) - float(b)) < 90
            five, week = reset(limits.get("five_hour")), reset(limits.get("seven_day"))
            if same(five, mine.get("five_hour")) and (week is None or mine.get("seven_day") is None or same(week, mine["seven_day"])):
                return True
            return same(week, mine.get("seven_day")) and not any(same(week, (c or {}).get("seven_day")) for a, c in confirmed.items() if a != current and isinstance(c, dict))
        def latched_any(by):
            # The stop latched by "claude", "claude-week" or "orchestrator" for the current account, for a window that hasn't
            # reset; None otherwise. Going back to an account brings its stop back while its window runs. The latches are the
            # orchestrator database's stop-latch state row (M.ORCH-T528), with stop-latch.json as hook_mark reads it.
            try:
                every = hook_mark("{{StopLatchStateName}}", LATCH)
                l = every.get(by + "@" + account()[0])
                if l is None:
                    # Latched before latches were kept per account: the current account's if dated from its current span.
                    l = every.get(by)
                    if l and (l.get("account") or float(l.get("epoch") or 0) != switched_at()):
                        l = None
                    elif l:
                        # Moved to the account's key, so it still holds once this account is left and come back to.
                        def move(every):
                            old = every.pop(by, None)
                            if old is None:
                                return None
                            every[by + "@" + account()[0]] = dict(old, account=account()[0])
                            return every
                        change_hook_mark("{{StopLatchStateName}}", LATCH, move)
                if l and float(l["until"]) > time.time():
                    # No 5-hour window (Ultra, the hard rule): only a weekly latch holds it.
                    if no_five_hour_window() and (by == "claude" or (by == "orchestrator" and l.get("window") != "weekly")):
                        return None
                    return l
            except Exception:
                pass
            return None
        def latch(by, until, **fields):
            # Records (or with until=None, clears) a stop seen for the current account's window, so it holds until the reset
            # whatever comes next. Latches whose window has reset are dropped. One write transaction on the stop-latch row.
            def change(every):
                key = by + "@" + account()[0]
                old = every.get(key)
                legacy = every.get(by)
                if legacy and not legacy.get("account") and float(legacy.get("epoch") or 0) == switched_at():
                    old = old or legacy
                    every.pop(by)
                else:
                    legacy = None
                if until is None:
                    if old is None:
                        return None
                    every.pop(key, None)
                else:
                    entry = dict(fields, until=float(until), account=account()[0], epoch=switched_at())
                    if old and old.get("until") == entry["until"] and float(old.get("percent") or 0) > float(entry.get("percent") or 0):
                        entry["percent"] = old["percent"]
                    if old == entry and not legacy:
                        return None
                    every[key] = entry
                now = time.time()
                return {k: v for k, v in every.items() if isinstance(v, dict) and float(v.get("until") or 0) > now}
            try:
                change_hook_mark("{{StopLatchStateName}}", LATCH, change)
            except Exception:
                pass
        def claude_usage():
            # Claude's own report: the statusline's claude-usage.json, or the orchestrator's meter probe reading in its
            # database (M.ORCH-T528: the probe never replaces the statusline's file), whichever is later. Raises when neither.
            found = []
            rows = None if PROFILE_DIR else orch_rows("SELECT value FROM state WHERE name = ?", ("{{Budget.ReportedUsage.StateName}}",), timeout=1, path=ORCH_LOCAL_DB)
            if rows:
                try:
                    found.append(json.loads(rows[0][0]))
                except Exception:
                    pass
            try:
                found.append(read_json(CLAUDE_HOME / "claude-usage.json"))
            except Exception:
                if not found:
                    raise
            def at(u):
                try:
                    return datetime.fromisoformat(str(u.get("at")).replace("Z", "+00:00")).timestamp()
                except Exception:
                    return 0.0
            return max(found, key=at)
        _five_reading = []
        def has_five_hour_window(status=None):
            # A 5-hour window only on positive evidence, as AccountPacer.HasFiveHourWindow (M.ORCH-T4556, M.ORCH-T4561): Claude's
            # newest reading names rate_limits.five_hour and the orchestrator's status (status, else rl_status()) doesn't say
            # no_five_hour_window. No reading, or one without five_hour, is no window; the plan alone never says there is one.
            # The reading is taken once per hook run.
            if not _five_reading:
                try:
                    limits = claude_usage().get("rate_limits")
                    _five_reading.append(isinstance(limits, dict) and bool(limits.get("five_hour")))
                except Exception:
                    _five_reading.append(False)
            if not _five_reading[0]:
                return False
            if status is None:
                try:
                    status = rl_status()
                except Exception:
                    status = {}
            return not (isinstance(status, dict) and status.get("no_five_hour_window") is True)
        def without_five_hour(s):
            # The status s with its 5-hour stop and cutoff taken out when the login has no 5-hour window: only the week's stop
            # stays.
            if not isinstance(s, dict) or has_five_hour_window(s):
                return s
            s = dict(s)
            if s.get("stop") and s.get("stop_window") not in ("weekly", "locked", "borrowed"):  # a lock isn't a window's stop (M.ORCH-T4945)
                for key in ("stop", "stop_note", "stop_until", "stop_window"):
                    s.pop(key, None)
            s.pop("stop_percent", None)
            return s
        def latched(by):
            # latched_any(by), but with no 5-hour window a latch from Claude's 5-hour reading, or the orchestrator's for any window
            # but the week, holds nothing.
            l = latched_any(by)
            if l and (by == "claude" or (by == "orchestrator" and l.get("window") != "weekly")) and not has_five_hour_window():
                return None
            if l and by == "orchestrator" and abandoned_latch():
                return None
            return l
        def abandoned_latch():
            # The orchestrator's latch outlived its daemon: the status has been stale past the bound and Claude's own meter
            # (claude_stop: its readings and its own latches) doesn't hold the login at a cutoff, so nothing but the dead
            # daemon's last word stops it. Claude's own stops keep holding with the daemon dead (SPEC 5).
            try:
                age = daemon_down()
                return age is not None and age > {{Tunables.StaleStopLatchSeconds}} and claude_stop() is None
            except Exception:
                return False
        WEEK_STOP_DEFAULT ={{WeeklyStopDefault}}
        _week_stop = []
        def week_stop_percent():
            # The account's weekly stop line (M.ORCH-T609): 100 minus the weekly reserve on the Settings page, read live (never
            # baked in here), so a changed reserve applies within a daemon tick. The line the daemon wrote into this login's
            # status (rl-status.json, or the global login's row) first, then the settings (a daemon from before the line, or none
            # yet), then the default ({{WeeklyStopDefault}}%).
            if _week_stop:
                return _week_stop[0]
            line = None
            try:
                v = rl_status().get("weekly_stop_percent")
                if isinstance(v, (int, float)) and not isinstance(v, bool) and {{100 - Settings.OrchestratorSettings.MaxWeeklyReservePercent}} <= v <= 100:
                    line = float(v)
            except Exception:
                pass
            if line is None:
                try:
                    # Weekly-aware pacing's target is this same line (M.ORCH-T680), so on or off the week stops here.
                    reserve = orch_settings().get("WeeklyReservePercent")
                    if isinstance(reserve, (int, float)) and not isinstance(reserve, bool):
                        line = 100.0 - min(max(float(reserve), 0.0), {{Settings.OrchestratorSettings.MaxWeeklyReservePercent}}.0)
                except Exception:
                    pass
            _week_stop.append(WEEK_STOP_DEFAULT if line is None else line)
            return _week_stop[0]
        _five_stop = []
        def five_hour_stop_percent():
            # The login's own 5-hour cutoff (org limit --5h, 98% by default) as the daemon last wrote it into this login's
            # status, read even when that status is stale, so a daemon that's down doesn't let the login run to STOP_PERCENT;
            # STOP_PERCENT only when no status names one (bughunt 2026-10-27).
            if _five_stop:
                return _five_stop[0]
            line = None
            try:
                v = rl_status().get("five_hour_stop_percent")
                if isinstance(v, (int, float)) and not isinstance(v, bool) and {{Budget.UsageCutoffs.MinFiveHourPercent}} <= v <= 100:
                    line = float(v)
            except Exception:
                pass
            _five_stop.append(STOP_PERCENT if line is None else line)
            return _five_stop[0]
        def claude_stop():
            # (percent, reset epoch, window) when Claude itself reports a window at the stop line, now or earlier in the same
            # window (an idle session's later, lower report doesn't lift it); None otherwise. The week counts as much as the
            # 5 hours: a daemon that's down mustn't let a week at its stop line run into a wall that locks you out for days.
            # The 5 hours stop at five_hour_stop_percent() (the login's cutoff), the week at week_stop_percent() (the weekly
            # reserve, M.ORCH-T609).
            windows = (("five_hour", "claude", "5-hour"), ("seven_day", "claude-week", "weekly"))
            if no_five_hour_window():
                windows = windows[1:]  # Ultra: Claude's 5-hour reading never stops it (the hard rule)
            line = lambda key: week_stop_percent() if key == "seven_day" else five_hour_stop_percent()
            try:
                usage = claude_usage()
                limits = usage["rate_limits"] if owns(usage) and (usage.get("account") or not before_switch(usage.get("at"))) else {}
                if not has_five_hour_window():
                    limits = {k: v for k, v in limits.items() if k != "five_hour"}
                for key, by, name in windows:
                    try:
                        w = limits.get(key)
                        if not w:
                            continue
                        used, resets = float(w["used_percentage"]), float(w["resets_at"])
                    except Exception:
                        continue
                    if used >= line(key) and resets > time.time():
                        try:
                            latch(by, resets, percent=used)
                        except Exception:
                            pass
                        return used, resets, name
            except Exception:
                pass
            for key, by, name in windows:
                l = latched(by)
                # A weekly latch below the line as it is now (the reserve lowered since) no longer holds.
                if l and float(l.get("percent") or line(key)) >= line(key):
                    return float(l.get("percent") or line(key)), float(l["until"]), name
            return None
        def flag(value):
            return bool(value) and str(value).strip().lower() not in ("0", "false", "no", "off")
        KEY_SET_ASIDE = Path.home() / ".claude" / "session-context" / "{{ApiKeySetAsideName}}"
        def key_mark(key):
            # The record of a set-aside key names it by a hash of the 20 characters Claude Code keeps, never the key.
            import hashlib
            return hashlib.sha256(key[-20:].encode("utf-8")).hexdigest()[:16]
        def process_started(pid):
            # When a process started (epoch), or None when that can't be told.
            try:
                import ctypes
                from ctypes import wintypes
                k = ctypes.windll.kernel32
                k.OpenProcess.restype = wintypes.HANDLE
                k.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
                k.GetProcessTimes.argtypes = [wintypes.HANDLE] + [ctypes.POINTER(wintypes.FILETIME)] * 4
                k.CloseHandle.argtypes = [wintypes.HANDLE]
                k.GetExitCodeProcess.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.DWORD)]
                h = k.OpenProcess(0x1000, False, int(pid))  # PROCESS_QUERY_LIMITED_INFORMATION
                if not h:
                    return None
                try:
                    # An exited process stays openable while anything (its parent, the host) holds a handle to it: it's gone all the same.
                    code = wintypes.DWORD()
                    if not k.GetExitCodeProcess(h, ctypes.byref(code)) or code.value != 259:  # STILL_ACTIVE
                        return None
                    t = [wintypes.FILETIME() for _ in range(4)]
                    if not k.GetProcessTimes(h, *[ctypes.byref(x) for x in t]):
                        return None
                    return ((t[0].dwHighDateTime << 32) | t[0].dwLowDateTime) / 1e7 - 11644473600
                finally:
                    k.CloseHandle(h)
            except Exception:
                return None
        def still_on_set_aside_key(key):
            # The key was set aside while this CLI already ran on it (M.ORCH-T434): Claude Code settled on the key at its start,
            # so it's what this CLI bills until it's closed and reopened.
            try:
                at = hook_mark("{{ApiKeySetAsideStateName}}", KEY_SET_ASIDE).get(key_mark(key))
                if at is None:
                    return False
                pid = os.environ.get("MINDATTIC_CLI_PID") or cli_pid()
                started = process_started(pid) if pid else None
                return started is not None and started < float(at)
            except Exception:
                return False
        BILLING = Path.home() / ".claude" / "session-context" / "{{Billing.BillingModeFile.FileName}}"
        def billing_mode():
            # The billing mode the orchestrator's switch set (M.ORCH-T436): {"mode": "team"|"api", "since", "login", ...}; {} when
            # no switch was ever made, and the last sign-in alone decides, as before.
            try:
                mode = exported_mark("{{Billing.BillingModeFile.StateName}}", BILLING) or {}  # M.ORCH-T528
                return mode if isinstance(mode, dict) and mode.get("mode") in ("{{Billing.BillingModes.Team}}", "{{Billing.BillingModes.Api}}") else {}
            except Exception:
                return {}
        def approved_since_start():
            # The switch to the API key approved the key after this CLI started: Claude Code settled on the login at its start, so
            # that's what it bills until it's restarted.
            try:
                at = billing_mode().get("approved_at")
                if at is None:
                    return False
                pid = os.environ.get("MINDATTIC_CLI_PID") or cli_pid()
                started = process_started(pid) if pid else None
                return started is not None and started < float(at)
            except Exception:
                return False
        def auth_sources(cwd=None):
            # (environment, settings files): this CLI's own environment over the settings' env blocks, and the settings read.
            settings = []
            places = [CLAUDE_HOME / "settings.json", Path(os.environ.get("ProgramFiles", "C:/Program Files")) / "ClaudeCode" / "managed-settings.json"]
            if cwd:
                places += [Path(cwd) / ".claude" / "settings.json", Path(cwd) / ".claude" / "settings.local.json"]
            for place in places:
                try:
                    found = json.loads(place.read_text(encoding="utf-8", errors="ignore"))
                    if isinstance(found, dict):
                        settings.append(found)
                except Exception:
                    pass
            env = {}
            for found in settings:
                if isinstance(found.get("env"), dict):
                    env.update({k: str(v) for k, v in found["env"].items()})
            env.update(os.environ)
            return env, settings
        CLOUDS = (("CLAUDE_CODE_USE_BEDROCK", "Amazon Bedrock"), ("CLAUDE_CODE_USE_VERTEX", "Google Vertex AI"),
                  ("CLAUDE_CODE_USE_FOUNDRY", "Microsoft Foundry"), ("CLAUDE_CODE_USE_ANTHROPIC_AWS", "Claude Platform on AWS"),
                  ("CLAUDE_CODE_USE_MANTLE", None))
        LAST_CONFIG = [None]  # the last ~/.claude.json read that succeeded
        SAVED_SLIM = [None]  # what billing_config last saved to (or read from) its file
        def billing_config():
            # claude_config(), or when it can't be read just now (lock past the retry budget) the last good read: this process's
            # (LAST_CONFIG), else the one a previous hook process saved, since each hook event is a fresh process (M.ORCH-T2828).
            # Only what billing reads is saved, and primaryApiKey as a marker, never the key itself.
            import re
            config = claude_config()
            saved = Path.home() / ".claude" / "session-context" / ("billing-last-config-" + re.sub(r"[^A-Za-z0-9]+", "-", str(CLAUDE_JSON)).strip("-")[-80:] + ".json")
            def load_saved():
                try:
                    loaded = read_json(saved)
                    return loaded if isinstance(loaded, dict) else None
                except Exception:
                    return None
            if config is None:
                if LAST_CONFIG[0] is None:
                    LAST_CONFIG[0] = load_saved()
                return LAST_CONFIG[0] or {}
            LAST_CONFIG[0] = config  # the full last good read, in memory only
            slim = dict()
            for k in ("oauthAccount", "customApiKeyResponses"):
                if k in config:
                    slim[k] = config[k]
            if isinstance(config.get("primaryApiKey"), str) and config.get("primaryApiKey"):
                slim["primaryApiKey"] = "set"
            if SAVED_SLIM[0] is None:
                SAVED_SLIM[0] = load_saved() or dict()
            if SAVED_SLIM[0] != slim:
                SAVED_SLIM[0] = slim
                write_json(saved, slim)  # atomic, creates the folder, never raises
            return config
        def billing(cwd=None):
            # (auth, source): what this CLI is billed through, by Claude Code's own precedence (code.claude.com/docs/en/iam,
            # "Authentication precedence"): a cloud provider, then ANTHROPIC_AUTH_TOKEN (a gateway), ANTHROPIC_API_KEY,
            # apiKeyHelper, CLAUDE_CODE_OAUTH_TOKEN, an Anthropic profile, then the /login in ~/.claude.json. Hooks run inside
            # claude.exe and see its environment, settings' env blocks included; the settings files are read too. Outside
            # claude.exe (no CLAUDECODE: Codex, Gemini, Kimi) it's "subscription", paced as ever. CLAUDE_CODE_OAUTH_TOKEN is a
            # subscription whose account can't be told from the token: it's paced as the config's account. source says how:
            # the cloud's variable, "env-p" (-p's key), "env" (an approved key), "env-set-aside" (one set aside since this CLI
            # started on it), "login", "token", "helper", the profile, or None.
            if os.environ.get("CLAUDECODE") != "1":
                return "{{Sessions.ContextCycler.SubscriptionAuth}}", None
            env, settings = auth_sources(cwd)
            for variable, _ in CLOUDS:
                if flag(env.get(variable)):
                    return "cloud", variable
            if env.get("ANTHROPIC_AUTH_TOKEN"):
                return "gateway", None
            config = billing_config()  # the last good read when unreadable just now (M.ORCH-T2347, M.ORCH-T2828)
            key = env.get("ANTHROPIC_API_KEY")
            if key:
                # -p (and the SDK) always uses it; interactively only once approved (Claude Code remembers the key's last 20
                # characters). A rejected key, or one still waiting for its answer, leaves the login in charge, except in a CLI
                # that started on it before it was set aside; an approved one leaves it too in a CLI that started before the
                # billing switch approved it (M.ORCH-T436).
                responses = config.get("customApiKeyResponses") if isinstance(config.get("customApiKeyResponses"), dict) else {}
                if str(os.environ.get("CLAUDE_CODE_ENTRYPOINT") or "").startswith("sdk"):
                    return "api-key", "env-p"
                listed = lambda k: responses.get(k) if isinstance(responses.get(k), list) else []
                if key[-20:] in listed("approved") and not approved_since_start():
                    return "api-key", "env"
                if key[-20:] in listed("rejected") and still_on_set_aside_key(key):
                    return "api-key", "env-set-aside"
            if any(found.get("apiKeyHelper") for found in settings):
                return "helper", None
            if env.get("CLAUDE_CODE_OAUTH_TOKEN"):
                return "{{Sessions.ContextCycler.SubscriptionAuth}}", "token"
            if env.get("ANTHROPIC_PROFILE") or (env.get("ANTHROPIC_FEDERATION_RULE_ID") and env.get("ANTHROPIC_ORGANIZATION_ID")):
                return "profile", env.get("ANTHROPIC_PROFILE")
            # A Console login (primaryApiKey, with its oauthAccount) bills the API, not a subscription.
            console = isinstance(config.get("primaryApiKey"), str) and config.get("primaryApiKey")
            return ("api-key" if console or config_account(config) == "{{Budget.ClaudeAccount.ApiKey}}" else "{{Sessions.ContextCycler.SubscriptionAuth}}"), "login"
        def session_auth(cwd=None):
            return billing(cwd)[0]
        def reset_text(epoch):
            # The clock alone today; with the weekday on any other day, even under 24 hours off (M.ORCH-T407).
            at = datetime.fromtimestamp(epoch)
            return at.strftime("%a %I:%M %p" if at.date() != datetime.now().date() else "%I:%M %p").replace(" 0", " ").lstrip("0")
        def claude_stop_note(stop, running=False):
            # running: the daemon's status is fresh (it just hasn't stopped yet), so the note doesn't say it's down.
            window = stop[2] if len(stop) > 2 else "5-hour"
            return ("Claude reports " + str(int(stop[0])) + "% of the " + window + " window used" +
                    ("" if running else " and MindAttic.Orchestrator isn't running to pace it") + ", "
                    "so tool calls are refused until it resets at " + reset_text(stop[1]) + ". End your turn now.")
        ORCHESTRATOR_STOP = "The 5-hour window is at its target: tool calls are refused until it resets. End your turn now."
        def orchestrator_stop(s):
            # The orchestrator's stop note, from its fresh rl-status.json s ({} when stale or unreadable) or latched from an
            # earlier one until the window resets, so a daemon that stalls at the stop can't lift it; None when not stopped.
            # A fresh file without the stop is the orchestrator lifting it, and ends the latch.
            if s:
                if not s.get("stop"):
                    latch("orchestrator", None)
                    return None
                note = s.get("stop_note") or ORCHESTRATOR_STOP
                try:
                    until = datetime.fromisoformat(str(s["stop_until"]).replace("Z", "+00:00")).timestamp()
                except Exception:
                    old = latched("orchestrator")
                    until = float(old["until"]) if old else time.time() + {{Tunables.StopLatchFallbackSeconds}}
                latch("orchestrator", until, note=note, window=s.get("stop_window"), reset_time=s.get("reset_time"))
                return note
            l = latched("orchestrator")
            return (l.get("note") or ORCHESTRATOR_STOP) if l else None
        def lapsed(s):
            # A status worked out before its window reset holds nothing in the new one, though it's still fresh for up to a tick:
            # past stop_until its stop, past window_reset its holds, subagent allowance and judged stop percent (M.ORCH-T387, M.ORCH-T2012: the exempt hold read a stale one).
            def passed(key):
                try:
                    return datetime.fromisoformat(str(s[key]).replace("Z", "+00:00")).timestamp() <= time.time()
                except Exception:
                    return False
            if s.get("stop") and passed("stop_until"):
                s = {k: v for k, v in s.items() if k not in ("stop", "stop_note", "stop_until", "stop_window")}
            if passed("window_reset"):
                s = {k: v for k, v in s.items() if k not in ("pace_delay_seconds", "pace_note", "subagent_allowance", "subagent_note", "stop_percent")}
            return s
        def daemon_down():
            # Seconds since the orchestrator last wrote rl-status.json, once that's past what the gates trust; else None.
            try:
                s = rl_status()
                if s.get("source") not in ("MindAttic.SideBar", "MindAttic.Orchestrator"):
                    return None
                age = time.time() - datetime.fromisoformat(s["timestamp"].replace("Z", "+00:00")).timestamp()
                return age if age > {{(int)Budget.RateLimitStatusWriter.GateStale.TotalSeconds}} else None
            except Exception:
                return None
        API_KEY_PERSON = "{{Billing.ApiKeyPerson.Email}}"
        def api_credit_stop():
            # (spent, credit) in dollars once the API key person's starting credit is spent (M.ORCH-T955), for a CLI on that
            # person's own login folder; None for any other CLI, while credit is left, with no credit set, or when the settings or
            # the daemon's spend ledger can't be read (fail-open). Summed as ApiSpendLedger.Spend does: every session's hours from
            # the hour the credit was entered on. A settings read and one small file: no network call per tool call.
            try:
                if not PROFILE_DIR or PROFILE_DIR.name.strip().lower() != API_KEY_PERSON:
                    return None
                settings = orch_settings()
                credit = settings.get("ApiCreditUsd")
                if isinstance(credit, bool) or not isinstance(credit, (int, float)):
                    return None
                start = None
                since = settings.get("ApiCreditSinceUtc")
                if since:
                    stamp = str(since).strip().replace("Z", "+00:00")
                    if "." in stamp:
                        # .NET writes up to 7 fractional digits; Python's fromisoformat takes at most 6 before 3.11.
                        head, rest = stamp.split(".", 1)
                        digits = len(rest) - len(rest.lstrip("0123456789"))
                        stamp = head + ("." + rest[:min(digits, 6)] if digits else "") + rest[digits:]
                    at = datetime.fromisoformat(stamp)
                    if at.tzinfo is None:
                        at = at.replace(tzinfo=__import__("datetime").timezone.utc)
                    start = int(at.timestamp() // 3600) * 3600
                ledger = read_json(ORCH_DIR / "{{Billing.ApiSpendLedger.FileName}}")
                spent = 0.0
                # Anthropic's own bill (M.ORCH-T953), when the daemon has read one with the Vault's Admin API key: its hours up to
                # the read, then the estimate's hours from the read's hour on, as ApiSpendLedger.Spend sums them.
                cut = None
                billed = ledger.get("billed")
                if isinstance(billed, dict) and isinstance(billed.get("hours"), dict) and isinstance(billed.get("through"), int) \
                        and not isinstance(billed.get("through"), bool):
                    cut = billed["through"]
                    for hour, usd in billed["hours"].items():
                        if (start is None or int(hour) >= start) and isinstance(usd, (int, float)) and not isinstance(usd, bool):
                            spent += float(usd)
                for hours in (ledger.get("sessions") or {}).values():
                    if isinstance(hours, dict):
                        for hour, usd in hours.items():
                            if (start is None or int(hour) >= start) and (cut is None or int(hour) >= cut) \
                                    and isinstance(usd, (int, float)) and not isinstance(usd, bool):
                                spent += float(usd)
                return (spent, float(credit)) if float(credit) - spent <= 0 else None
            except Exception:
                return None
        def api_money(usd):
            return "$" + format(usd, ",.0f" if abs(usd) >= 100 else ",.2f")
        def api_credit_note(stop):
            return ("The API key's starting credit is spent (" + api_money(stop[0]) + " spent of " + api_money(stop[1]) + "), so tool calls "
                    "are refused until a new credit is set (orchestrator billing credit <usd>). End your turn now.")
        """;

    /// <summary>The percent of the 5-hour window at which every tool call is refused when no status names the login's own
    /// cutoff (<c>five_hour_stop_percent</c>, bughunt 2026-10-27), whoever is counting. The week stops at
    /// its own line, <see cref="Settings.OrchestratorSettings.WeeklyStopPercent"/> (the weekly reserve, M.ORCH-T609), which the
    /// hooks read live.</summary>
    public const int StopPercent = 99;

    /// <summary>The weekly stop line the hooks fall back to when neither the settings nor the daemon's status name one.</summary>
    public static int WeeklyStopDefault => Settings.OrchestratorSettings.WeeklyStopFor(Settings.OrchestratorSettings.DefaultWeeklyReservePercent);

    /// <summary>Where the hooks latch a stop they've seen until its window resets (in <c>~/.claude/session-context</c>).</summary>
    public const string StopLatchName = "stop-latch.json";

    /// <summary>The folder (in <c>~/.claude/session-context</c>) where the hooks mark each <c>/rename &lt;name&gt;</c> an owner types into a
    /// Claude CLI, one file per CLI process, so SideBar tells that title from Claude Code's own topic title (M.ORCH-T5404).</summary>
    public const string CliRenamesName = "cli-renames";

    /// <summary>When the context gate set each <c>ANTHROPIC_API_KEY</c> aside for a claude.ai login (in <c>~/.claude/session-context</c>,
    /// keyed by a hash of the key's last 20 characters): a CLI started before then still bills the key until it's reopened.</summary>
    public const string ApiKeySetAsideName = "api-key-set-aside.json";

    /// <summary>The <c>state</c> rows of the orchestrator's database the hooks keep the stop latch and the key set-asides in
    /// (M.ORCH-T528), written through pyodbc into SQL Server's <c>machine_state</c> (M.ORCH-T5096) and left out of the dump; <see cref="StopLatchName"/> and
    /// <see cref="ApiKeySetAsideName"/> are read in once (kept as .bak) and written again only while the database is held,
    /// missing or older. The context gate's billing check names the set-aside row literally (its Python isn't interpolated).</summary>
    public const string StopLatchStateName = "stop-latch";
    /// <summary>Store state recording the API keys the context gate has set aside.</summary>
    public const string ApiKeySetAsideStateName = "api-key-set-aside";

    /// <summary>
    /// Python for the context gate (needs <c>json</c>, <c>os</c>, <c>re</c>, <c>time</c>, <c>Path</c> and <see cref="ClaudeUsagePython"/>):
    /// the last sign-in decides what a CLI bills (M.ORCH-T434). With a claude.ai login in <c>~/.claude.json</c> (<c>oauthAccount</c>,
    /// no <c>primaryApiKey</c>), an <c>ANTHROPIC_API_KEY</c> in a CLI's environment that was approved before the /login would
    /// go on winning in every CLI started with it (Claude Code's precedence puts it above the login), so it's set aside the way
    /// Claude Code records a "no" to it: its last 20 characters move from <c>customApiKeyResponses.approved</c> to
    /// <c>.rejected</c>. A Console login, or no claude.ai login at all, leaves the key alone: the API is what was chosen. Each
    /// CLI is told at its start what it bills, a warning when that's the key rather than the claude.ai login.
    /// <para>The billing switch (<see cref="Billing.BillingSwitch"/>, M.ORCH-T436) is followed: with its mode on the API key the
    /// key is what was chosen, so it's left approved and a CLI on the login is the one warned, until a /login to another
    /// claude.ai account than the one signed in at the switch, which sets the mode back to Claude Team.</para>
    /// </summary>
    private const string BillingPython = """
        def top_level_value(text, name):
            # (start, end, value) of a top-level key's value in a JSON object's text (the last, as JSON.parse keeps); None if absent.
            dec, ws = json.JSONDecoder(), re.compile(r"[ \t\r\n]*")
            i = ws.match(text, 0).end()
            if text[i:i + 1] != "{":
                return None
            i = ws.match(text, i + 1).end()
            found = None
            while i < len(text) and text[i] != "}":
                key, i = dec.raw_decode(text, i)
                i = ws.match(text, i).end()
                if text[i:i + 1] != ":":
                    return None
                i = ws.match(text, i + 1).end()
                value, end = dec.raw_decode(text, i)
                if key == name:
                    found = (i, end, value)
                i = ws.match(text, end).end()
                if text[i:i + 1] == ",":
                    i = ws.match(text, i + 1).end()
            return found
        def dumped_like(value, text, start, end):
            # value as JSON laid out as the text it replaces was: Claude Code's two-space indent at that depth, its line endings.
            old = text[start:end]
            if "\n" not in old:
                return json.dumps(value, ensure_ascii=False, separators=(", ", ": ") if ": " in old else (",", ":"))
            newline = "\r\n" if "\r\n" in old else "\n"
            line = text[text.rfind("\n", 0, start) + 1:start]
            indent = line[:len(line) - len(line.lstrip(" \t"))]
            inner = re.search(r"\n([ \t]*)\S", old)
            step = inner.group(1)[len(indent):] if inner and len(inner.group(1)) > len(indent) else "  "
            lines = json.dumps(value, ensure_ascii=False, indent=step).split("\n")
            return lines[0] + "".join(newline + indent + l for l in lines[1:])
        def set_aside_key(key):
            # Moves the key's last 20 characters from customApiKeyResponses.approved to .rejected in ~/.claude.json; True when it
            # did. That's Claude Code's own file, large and rewritten often: only that field's text changes, the rest is kept byte
            # for byte, and it's put in place whole, re-read just before so a write Claude Code made meanwhile is never lost.
            path, tail = CLAUDE_JSON, key[-20:]
            for _ in range(5):
                raw = None
                for _ in range(20):
                    try:
                        raw = path.read_bytes()
                        break
                    except PermissionError:
                        time.sleep(0.05)
                if raw is None:
                    return False
                bom = raw.startswith(b"\xef\xbb\xbf")
                text = raw[3 if bom else 0:].decode("utf-8")
                span = top_level_value(text, "customApiKeyResponses")
                if not span or not isinstance(span[2], dict) or not isinstance(span[2].get("approved"), list) or tail not in span[2]["approved"]:
                    return False
                value = dict(span[2])
                rejected = value.get("rejected") if isinstance(value.get("rejected"), list) else []
                value["approved"] = [x for x in value["approved"] if x != tail]
                value["rejected"] = rejected + ([] if tail in rejected else [tail])
                out = text[:span[0]] + dumped_like(value, text, span[0], span[1]) + text[span[1]:]
                json.loads(out)
                tmp = path.with_name(path.name + "." + str(os.getpid()) + ".tmp")
                try:
                    tmp.write_bytes((b"\xef\xbb\xbf" if bom else b"") + out.encode("utf-8"))
                    for _ in range(20):
                        try:
                            if path.read_bytes() != raw:
                                break  # Claude Code wrote it meanwhile: start over from its new text
                            os.replace(tmp, path)
                            return True
                        except PermissionError:
                            time.sleep(0.05)
                    else:
                        return False
                finally:
                    try:
                        tmp.unlink()
                    except Exception:
                        pass
            return False
        def plan_name(oauth):
            # The plan the config names (organizationType "claude_team": Claude Team); None when it names none.
            kind = oauth.get("organizationType") if isinstance(oauth.get("organizationType"), str) else ""
            return "Claude " + " ".join(w.capitalize() for w in kind[len("claude_"):].split("_") if w) if kind.startswith("claude_") and len(kind) > len("claude_") else None
        def account_folder_mismatch():
            # (folder_email, actual_email) when this CLI's CLAUDE_CONFIG_DIR is a per-login folder under
            # ~/.claude-accounts/<email> but a /login left it signed in as a different email -- e.g. one that picked up
            # another login's shared browser session (M.ORCH-T1881): Amy's folder held Ryan's OAuth, and every Amy CLI
            # billed his seat with no warning. None when this isn't a per-login folder, or there's nothing to compare.
            try:
                if not PROFILE_DIR:
                    return None
                if PROFILE_DIR.parent.resolve() != (Path.home() / ".claude-accounts").resolve():
                    return None
                folder_email = PROFILE_DIR.name
                config = claude_config()
                if config is None:
                    return None
                oauth = config.get("oauthAccount")
                actual_email = oauth.get("emailAddress") if isinstance(oauth, dict) and isinstance(oauth.get("emailAddress"), str) else None
                if not folder_email or not actual_email or actual_email.strip().lower() == folder_email.strip().lower():
                    return None
                return folder_email, actual_email
            except Exception:
                return None
        def launched_billing():
            # How MindAttic.Orchestrator started this claude.exe (M.ORCH-T3553): "token", "login" or "api", as its pane recorded in
            # MINDATTIC_CLAUDE_BILLING (PaneRequest.DirectClaudeSetup) beside the credential it set. Claude Code strips
            # CLAUDE_CODE_OAUTH_TOKEN and ANTHROPIC_API_KEY from a hook's environment, so those can't be read here; None for a CLI
            # it didn't start, whose line is worked out from what the hook can see.
            started = (os.environ.get("MINDATTIC_CLAUDE_BILLING") or "").strip().lower()
            return started if os.environ.get("CLAUDECODE") == "1" and started in ("token", "login", "api") else None
        def billing_check(cwd=None):
            # (auth, line, warn) for a CLI starting, with the folder-mismatch warning above layered over it. Only layered
            # when auth is "subscription": that's the one case _billing_check's line names the oauth seat (the claude.ai
            # login itself, or CLAUDE_CODE_OAUTH_TOKEN paced as the config's account); anything else bills something else.
            auth, line, warn = _billing_check(cwd)
            mismatch = account_folder_mismatch() if auth == "subscription" else None  # ContextCycler.SubscriptionAuth: BillingPython is a plain constant, nothing is filled in here
            if mismatch:
                folder_email, actual_email = mismatch
                line = ("[Billing] WARNING: this CLI's login folder is ~/.claude-accounts/" + folder_email + ", but it's signed in as " +
                        actual_email + " -- it bills " + actual_email + "'s seat, not " + folder_email + "'s (M.ORCH-T1881). Run "
                        "'orchestrator login --account " + folder_email + "' to sign this folder back into its own login.\n" + line)
                warn = True
            return auth, line, warn
        def _billing_check(cwd=None):
            # (auth, line, warn) for a CLI starting: one [Billing] line naming what it bills. A claude.ai login sets an approved
            # ANTHROPIC_API_KEY aside first; a CLI already running on it is warned to close and reopen. With the billing switch
            # on the API key (M.ORCH-T436) the key is what was chosen: it's left approved, and a CLI on the login is warned
            # instead; it stays until an explicit switch back to Claude Team.
            config = billing_config()  # unreadable just now: the last good read, else empty (M.ORCH-T2347, M.ORCH-T2828)
            text = lambda o, k: o.get(k) if isinstance(o, dict) and isinstance(o.get(k), str) and o.get(k) else None
            oauth = config.get("oauthAccount") if isinstance(config.get("oauthAccount"), dict) else {}
            claude_ai = bool(text(oauth, "accountUuid")) and not text(config, "primaryApiKey")
            mode = billing_mode()
            # A /login to another account does not switch the API key back (M.ORCH-T676): only an explicit switch does.
            api_mode = mode.get("mode") == "api"
            auth, source = billing(cwd)
            env, _ = auth_sources(cwd)
            who = (text(oauth, "emailAddress") or text(oauth, "accountUuid") or "") + (" (" + text(oauth, "organizationName") + ")" if text(oauth, "organizationName") else "")
            plan = plan_name(oauth) if claude_ai else None
            login = (plan or "the claude.ai login") + ": " + who
            started = launched_billing()
            if started == "api":
                line = "[Billing] This CLI bills the API key: MindAttic.Orchestrator started it with the Vault's Claude API key, not a Claude subscription."
                own = bool(PROFILE_DIR) and PROFILE_DIR.name.strip().lower() == API_KEY_PERSON
                if not api_mode and not own:
                    line += " Billing is set to Claude Team: close and reopen this CLI so it bills its login."
                if own and claude_ai:
                    # Whether the key was turned off since can't be seen from a hook (M.ORCH-T5720), so both are said.
                    line += " Its folder is also signed in to " + login + ": with \"Use custom API key\" off in /config, it bills that login instead."
                return "api-key", line, not api_mode and not own
            if started in ("token", "login"):
                how = " (long-lived token)" if started == "token" else " (its login folder's sign-in)"
                if not claude_ai and started == "login":
                    return "subscription", "[Billing] This CLI isn't signed in to anything it can bill: run /login.", False
                billed = (login if claude_ai else "the Claude subscription") + how
                if api_mode:
                    return "subscription", ("[Billing] Warning: billing is set to the API key, but this CLI bills " + billed + ". A Launcher tab"
                                            " restarts it at its next idle point; outside the Launcher, close it and reopen it with ANTHROPIC_API_KEY set to the Vault key."), True
                return "subscription", "[Billing] This CLI bills " + billed + ".", False
            key = env.get("ANTHROPIC_API_KEY") or ""
            keyed = "the API key in ANTHROPIC_API_KEY (…" + key[-4:] + ")"
            if auth == "api-key" and source in ("env", "env-p", "env-set-aside") and claude_ai and not api_mode:
                setaside = source == "env-set-aside"
                if source in ("env", "env-p"):
                    responses = config.get("customApiKeyResponses") if isinstance(config.get("customApiKeyResponses"), dict) else {}
                    if isinstance(responses.get("approved"), list) and key[-20:] in responses["approved"]:
                        try:
                            # Dated first, so this CLI (started before it) reads as still on the key the moment the file changes.
                            # The orchestrator database's api-key-set-aside row (M.ORCH-T528), else the file as before.
                            at = time.time()
                            change_hook_mark("api-key-set-aside", KEY_SET_ASIDE, lambda marks: dict(marks, **{key_mark(key): at}))
                        except Exception:
                            pass
                        try:
                            setaside = set_aside_key(key)
                        except Exception:
                            setaside = False
                    elif source == "env-p":
                        setaside = True  # nothing approved to set aside: only -p uses it
                line = "[Billing] Warning: this CLI bills " + keyed + ", not " + login + ", which is signed in."
                if source == "env-p":
                    line += (" -p always uses ANTHROPIC_API_KEY when it's set: remove it from the environment that starts this CLI so it bills " +
                             (plan or "the claude.ai login") + ".")
                elif setaside:
                    line += " The key has now been set aside: close and reopen this CLI so it bills " + (plan or "the claude.ai login") + "."
                else:
                    line += (" The key couldn't be set aside in ~/.claude.json: turn off \"Use custom API key\" in /config, then close and "
                             "reopen this CLI so it bills " + (plan or "the claude.ai login") + ".")
                return auth, line, True
            if auth == "cloud":
                name = dict(CLOUDS).get(source)
                line = "[Billing] This CLI bills " + (name + " (" + source + ")" if name else "the cloud provider " + str(source) + " selects") + "."
            elif auth == "gateway":
                url = env.get("ANTHROPIC_BASE_URL")
                line = "[Billing] This CLI bills the LLM gateway " + ("at " + url + " " if url else "") + "through ANTHROPIC_AUTH_TOKEN."
            elif auth == "helper":
                line = "[Billing] This CLI bills the API key from apiKeyHelper."
            elif auth == "profile":
                line = "[Billing] This CLI bills the Anthropic profile " + (source + "." if source else "set by the federation variables.")
            elif auth == "api-key" and source in ("env", "env-p", "env-set-aside"):
                line = "[Billing] This CLI bills " + keyed + "."
                if api_mode:
                    line += (" Billing is set to the API key, for emergencies only: 'orchestrator billing team' (or the dashboard's toggle)"
                             " switches every CLI back to Claude Team.")
            elif auth == "api-key":
                line = ("[Billing] This CLI bills the Anthropic Console API: " + who + "." if text(config, "primaryApiKey") and who
                        else "[Billing] This CLI bills the Anthropic Console API." if text(config, "primaryApiKey") else "[Billing] This CLI bills an approved Anthropic API key.")
            elif source == "token":
                line = "[Billing] This CLI bills the Claude subscription in CLAUDE_CODE_OAUTH_TOKEN."
            elif claude_ai and api_mode:
                line = ("[Billing] Warning: billing is set to the API key, but this CLI bills " + login + ". A Launcher tab restarts it"
                        " at its next idle point; outside the Launcher, close it and reopen it with ANTHROPIC_API_KEY set to the Vault key.")
                return auth, line, True
            elif claude_ai:
                line = "[Billing] This CLI bills " + login + "."
            else:
                line = "[Billing] This CLI isn't signed in to anything it can bill: run /login."
            return auth, line, False
        """;

    /// <summary>A stop from an orchestrator that didn't say when its window resets is latched this long.</summary>
    public const int StopLatchFallbackSeconds = 600;

    /// <summary>The orchestrator's own stop latch is ignored once its status has been stale this long (M.ORCH-T3560), unless Claude's
    /// own meter is itself at a cutoff: a daemon that died holding a stop doesn't hold every tool call until the window resets.</summary>
    public const int StaleStopLatchSeconds = 1800;

    /// <summary>How long the pace gate goes on asking for a CLI's /crossrepo and /allocate marks before it refuses work in another
    /// repo (M.ORCH-T5576); on top of <see cref="MaxHoldSeconds"/> it stays under <see cref="HookTimeoutSeconds"/>.</summary>
    public const int GrantReadSeconds = 15;

    /// <summary>Python shared by both hooks (needs <c>json</c>, <c>os</c>, <c>time</c> and <c>Path</c>): the orchestrator's
    /// database and the settings and state it keeps (M.ORCH-T524), the workspace and which repo a folder is in, so the
    /// repo-window guard and keep-going can't disagree about it.</summary>
    /// <summary>The setup's workspace (<see cref="Term.SetupConfig"/>) with forward slashes, safe inside a Python raw string even
    /// when it is a drive root.</summary>
    private static string SetupWorkspace => Term.SetupConfig.Current.Workspace.Replace('\\', '/');

    /// <summary>The deployed headless daemon in the engine's install folder in the setup's Release folder (M.ORCH-T5021): the
    /// one process that writes the pace, so the daemon-down warning names it rather than a frontend, escaped for a plain
    /// Python string.</summary>
    private static string DaemonExePython =>
        PythonString(Term.SetupConfig.Current.ReleaseExe(MindAttic.SideBar.Platform.SideBarNames.Engine, Installer.DaemonExeName));

    /// <summary>The deployed orchestrator CLI in the setup's Release folder, escaped for a plain Python string.</summary>
    private static string OrchestratorCliPython => PythonString(Term.SetupConfig.Current.OrchestratorCli);

    private static string PythonString(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>The state rows kept in the machine-local file (<see cref="Settings.OrchestratorDb.Local"/>), as the items of a
    /// Python set.</summary>
    private static string LocalStatePython => string.Join(", ", Settings.OrchestratorDb.Local.Select(n => "\"" + PythonString(n) + "\""));

    /// <summary>The tables kept in the machine-local file (<see cref="Settings.OrchestratorDb.LocalTables"/>), as the items of
    /// a Python set.</summary>
    private static string LocalTablesPython => string.Join(", ", Settings.OrchestratorDb.LocalTables.Select(n => "\"" + n + "\""));

    /// <summary>The folder names this repo's checkout may have (<see cref="Platform.SideBarNames.RepoFolders"/>), as the items of a
    /// Python tuple.</summary>
    private static string RepoFoldersPython => string.Join(", ", Platform.SideBarNames.RepoFolders.Select(n => "\"" + n + "\"")) + ",";

    internal static string WorkspacePython => $$"""
        # The orchestrator's database (M.ORCH-T524), found as OrchestratorDb.StatePath finds it: MINDATTIC_ORCHESTRATOR_DB when
        # set, else the main checkout's data/orchestrator.db under the default workspace (never a worktree's copy): the
        # MindAttic.Orchestrator checkout's, or one under the repo's earlier names (MindAttic.SideBar, MindAttic.Helm) while
        # only that one has the file (M.ORCH-T5276), a folder holding the repo's solution first; else the machine-local one in
        # the store's folder under %APPDATA%, the engine's, the Orchestrator's, always (M.ORCH-T4966).
        ORCH_DIR = Path(os.environ.get("APPDATA", "")) / "MindAttic" / "{{Platform.SideBarNames.Engine}}"
        def orchestrator_db():
            if os.environ.get("{{Settings.OrchestratorDb.EnvVar}}"):
                return os.environ["{{Settings.OrchestratorDb.EnvVar}}"]
            checkouts = sorted((Path(r"{{SetupWorkspace}}") / name for name in ({{RepoFoldersPython}})),
                               key=lambda c: not (c / "{{Platform.SideBarNames.Solution}}").exists())
            if any(c.is_dir() for c in checkouts):
                return str(next((c / "data" / "orchestrator.db" for c in checkouts if (c / "data" / "orchestrator.db").exists()),
                                next(c for c in checkouts if c.is_dir()) / "data" / "orchestrator.db"))
            return str(ORCH_DIR / "orchestrator.db")
        ORCH_DB = orchestrator_db()
        # The untracked machine-local file beside it (OrchestratorDb.LocalPath, M.ORCH-T3037): the volatile state rows are kept
        # there (the pace status, the account, the marks below), so their writes leave the committed file alone.
        ORCH_LOCAL_DB = os.path.splitext(ORCH_DB)[0] + ".local.db"
        LOCAL_STATE = {{{LocalStatePython}}}
        def state_db(name):
            # The file name's state row is kept in.
            return ORCH_LOCAL_DB if name in LOCAL_STATE else ORCH_DB
        # The tables only this machine writes are kept there too (OrchestratorDb.LocalTables, M.ORCH-T3039): the leases, the
        # pace gate's events, the subagent slots and wants, the CLI marks and the session states.
        LOCAL_TABLES = {{{LocalTablesPython}}}
        # The orchestrator's SQL Server store (M.ORCH-T5096): with database.json (or {{Settings.OrchestratorServer.EnvVar}}) naming one
        # and no MINDATTIC_ORCHESTRATOR_DB, every row above is there, a machine's own (LOCAL_STATE, LOCAL_TABLES) under its name,
        # read and written through pyodbc. Without pyodbc or the server the hooks run as with no database: on their files,
        # never blocking a call, with one line saying so.
        SQL_DB = "sqlserver:"
        SQL_MACHINE = os.environ.get("COMPUTERNAME") or ""
        def sql_configured():
            if os.environ.get("{{Settings.OrchestratorDb.EnvVar}}"):
                return None
            text = os.environ.get("{{Settings.OrchestratorServer.EnvVar}}")
            if text is None:
                try:
                    text = json.loads((ORCH_DIR / "database.json").read_text(encoding="utf-8-sig")).get("SqlServer")
                except Exception:
                    text = None
            text = (text or "").strip()
            return None if not text or text.lower() == "off" else text
        SQL_CONNECTION = sql_configured()
        if SQL_CONNECTION:
            ORCH_DB = ORCH_LOCAL_DB = SQL_DB
        _sql = {}  # "odbc": the ODBC connection string; "down": why the store can't be used in this run
        def sql_down(why):
            if "down" not in _sql:
                _sql["down"] = why
                if _sql.get("said"):
                    return
                _sql["said"] = True
                try:
                    import sys
                    sys.stderr.write("orchestrator hooks: the SQL Server store is unavailable (" + why + "); the gates run on their files this call.\n")
                except Exception:
                    pass
        def sql_odbc():
            # database.json's ADO.NET string as ODBC Driver 18's (17's without it); None, said once, when it can't be.
            if "down" in _sql or "odbc" in _sql:
                return _sql.get("odbc") if "down" not in _sql else None
            try:
                import pyodbc
            except Exception:
                sql_down("pyodbc isn't installed: pip install --user pyodbc")
                return None
            parts = {}
            for piece in SQL_CONNECTION.split(";"):
                if "=" in piece:
                    k, v = piece.split("=", 1)
                    parts[k.strip().lower().replace(" ", "")] = v.strip()
            server = parts.get("datasource") or parts.get("server") or parts.get("address")
            database = parts.get("initialcatalog") or parts.get("database")
            drivers = [d for d in ("ODBC Driver 18 for SQL Server", "ODBC Driver 17 for SQL Server") if d in pyodbc.drivers()]
            if not server or not drivers:
                sql_down("no server in database.json" if not server else "no ODBC Driver 18 for SQL Server")
                return None
            odbc = "DRIVER={" + drivers[0] + "};SERVER=" + server + (";DATABASE=" + database if database else "")
            if parts.get("integratedsecurity", "").lower() in ("true", "yes", "sspi"):
                odbc += ";Trusted_Connection=yes"
            elif parts.get("userid") and parts.get("password"):
                odbc += ";UID=" + parts["userid"] + ";PWD=" + parts["password"]
            else:
                sql_down("its login's password is sealed for the engine")
                return None
            odbc += ";Encrypt=" + ("yes" if parts.get("encrypt", "false").lower() in ("true", "yes", "mandatory", "strict") else "no")
            if parts.get("trustservercertificate", "").lower() in ("true", "yes"):
                odbc += ";TrustServerCertificate=yes"
            odbc += ";APP=MindAttic.Orchestrator.Hooks"
            _sql["odbc"] = odbc
            return odbc
        def has_db(path):
            # Whether path (a file, or SQL_DB) is a store a hook can open now.
            return sql_odbc() is not None if path == SQL_DB else os.path.isfile(path)
        _SQL_KEYS = {"state": ("name",), "leases": ("name",), "cli_marks": ("kind", "pid"), "session_states": ("session_id",),
                     "subagent_wants": ("cli", "gate_pid")}
        def sql_statements(sql, args):
            # A hook's SQLite statement as SQL Server's: a machine's own table (LOCAL_TABLES, LOCAL_STATE's rows in
            # machine_state) keyed by this machine, INSERT OR REPLACE as a delete and an insert, a new id OUTPUT for lastrowid.
            import re
            args = list(args)
            m = re.search(r"\b(?:FROM|INTO|UPDATE)\s+(\w+)", sql, re.I)
            table = m.group(1) if m else ""
            keyed = table in LOCAL_TABLES
            target = table
            if table == "state" and args and args[0] in LOCAL_STATE:  # each hook statement on state names its row first
                target, keyed = "machine_state", True
                sql = sql[:m.start(1)] + target + sql[m.end(1):]
            if table == "gate_events":
                sql = re.sub(r"(?<![\"\w])percent(?![\"\w])", '"percent"', sql)
            replace = re.match(r"\s*INSERT\s+OR\s+REPLACE\s+INTO\b", sql, re.I)
            if re.match(r"\s*INSERT\b", sql, re.I):
                sql = re.sub(r"^\s*INSERT\s+OR\s+REPLACE\s+INTO\b", "INSERT INTO", sql, flags=re.I)
                c = re.search(r"\(([^)]*)\)\s*VALUES\s*\(", sql, re.I)
                cols = [x.strip() for x in c.group(1).split(",")]
                mine = ["machine"] if keyed else []
                out = []
                if replace:
                    keys = _SQL_KEYS[table]
                    out.append(("DELETE FROM " + target + " WHERE " + " AND ".join(k + " = ?" for k in mine + list(keys)),
                                [SQL_MACHINE] * len(mine) + [args[cols.index(k)] for k in keys]))
                into = "(" + ", ".join(mine + cols) + ")" + (" OUTPUT INSERTED.id" if target in ("gate_events", "subagent_slots") else "")
                out.append((sql[:c.start()] + into + " VALUES (" + "?, " * len(mine) + sql[c.end():], [SQL_MACHINE] * len(mine) + args))
                return out
            if not keyed:
                return [(sql, args)]
            w = re.search(r"\bWHERE\b", sql, re.I)
            if w:
                # Past 2,000 characters pyodbc sends a text as ntext, which SQL Server won't compare with leases.holder, an
                # nvarchar(max) (M.ORCH-T5581). It is the one such column a hook's WHERE names; setting or inserting one is fine.
                sql = sql[:w.end()] + re.sub(r"\bholder = \?", "holder = CAST(? AS nvarchar(max))", sql[w.end():])
                at, piece = w.end(), " machine = ? AND"
            else:
                o = re.search(r"\b(?:ORDER|GROUP)\s+BY\b", sql, re.I)
                at, piece = (o.start() if o else len(sql)), " WHERE machine = ? "
            n = sql[:at].count("?")
            return [(sql[:at] + piece + sql[at:], args[:n] + [SQL_MACHINE] + args[n:])]
        class SqlResult:
            def __init__(self, rows=(), rowcount=-1, lastrowid=None):
                self.rows, self.rowcount, self.lastrowid = list(rows), rowcount, lastrowid
            def fetchall(self):
                return self.rows
            def fetchone(self):
                return self.rows[0] if self.rows else None
            def __iter__(self):
                return iter(self.rows)
        class SqlStore:
            # A pyodbc connection that takes the hooks' SQLite statements: BEGIN IMMEDIATE takes the store's one write lock
            # (OrchestratorServer.Lock's), as the engine's own writes do.
            def __init__(self, timeout):
                import pyodbc
                self.timeout = timeout
                self.db = pyodbc.connect(_sql["odbc"], autocommit=True, timeout=max(1, int(timeout)))
                self.db.timeout = max(1, int(timeout)) + 2
                self.tx = False
            def execute(self, sql, args=()):
                s = sql.strip().rstrip(";").strip()
                u = s.upper()
                if u == "BEGIN IMMEDIATE":
                    cur = self.db.execute("SET NOCOUNT ON; BEGIN TRANSACTION; DECLARE @r int; EXEC @r = sp_getapplock @Resource = N'MindAttic.Orchestrator.write', "
                                          "@LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = " + str(int(self.timeout * 1000)) + "; SELECT @r; SET NOCOUNT OFF;")
                    self.tx = True
                    if cur.fetchone()[0] < 0:
                        self.execute("ROLLBACK")
                        raise Exception("database is locked (held past " + str(self.timeout) + "s)")
                    return SqlResult()
                if u in ("COMMIT", "ROLLBACK"):
                    if self.tx:
                        self.tx = False
                        self.db.execute("IF @@TRANCOUNT > 0 " + u + " TRANSACTION;")
                    return SqlResult()
                if u.startswith("SELECT 1 FROM") and u.endswith("LIMIT 0"):
                    return SqlResult()
                result = SqlResult()
                for q, a in sql_statements(s, args):
                    cur = self.db.execute(q, a)
                    rows = cur.fetchall() if cur.description else []
                    result = SqlResult(rows, cur.rowcount, rows[0][0] if rows and q.find("OUTPUT INSERTED.id") >= 0 else None)
                return result
            def commit(self):
                self.execute("COMMIT")
            def close(self):
                try:
                    if self.tx:
                        self.execute("ROLLBACK")
                finally:
                    self.db.close()
        def local_db():
            # The store those tables are kept in: SQL Server's, else the local file, or the database until the orchestrator has
            # made it (its rows move over the first time it opens the local file, as a row an older hook writes there does).
            return ORCH_LOCAL_DB if ORCH_LOCAL_DB == SQL_DB or os.path.isfile(ORCH_LOCAL_DB) else ORCH_DB
        _held = {}  # "long": a read already waited and found the database held; "at": when a mark's read last did
        # One budget for every wait on the database in a hook run (M.ORCH-T653): a hook's several reads each waited out their
        # own timeout while a write held it (25s in all). The waits that found it locked add up here; once DB_BUDGET seconds
        # are spent, every access goes straight to the files without connecting.
        DB_BUDGET = 3.0
        _db_spent = [0.0]
        def db_connect(timeout, path=None, budget=True, **kw):
            import sqlite3
            left = DB_BUDGET - _db_spent[0] if budget else timeout
            if left <= 0:
                raise sqlite3.OperationalError("database is locked (budget spent)")
            if (path or ORCH_DB) == SQL_DB:
                if sql_odbc() is None:
                    raise sqlite3.OperationalError("no such store: " + _sql.get("down", ""))
                try:
                    return SqlStore(max(1, min(timeout, left)))
                except Exception as e:
                    sql_down(type(e).__name__ + " " + (str(e.args[0]) if e.args else ""))
                    raise
            return sqlite3.connect(path or ORCH_DB, timeout=max(0.05, min(timeout, left)), **kw)
        def db_locked(e, started):
            # Counts the time a use of the database waited when it found it locked.
            if "locked" in str(e) and "budget spent" not in str(e):
                _db_spent[0] += time.monotonic() - started
        def orch_rows(sql, args=(), timeout=5, path=None):
            # Rows from the orchestrator's database (or path, its local file); None when it isn't there (a read never creates
            # it) or couldn't be read (held by a write past timeout seconds, or from before the table).
            try:
                import sqlite3
                path = path or ORCH_DB
                if not has_db(path):
                    return None
                started = time.monotonic()
                try:
                    db = db_connect(min(timeout, 1) if _held.get("long") else timeout, path)
                    try:
                        return db.execute(sql, args).fetchall()
                    finally:
                        db.close()
                except Exception as e:
                    db_locked(e, started)
                    raise
            except Exception as e:
                if "locked" in str(e):
                    _held["long"] = True
                return None
        def orch_settings():
            # The orchestrator's settings, one row per setting; empty when they can't be read.
            out = {}
            for name, value in orch_rows("SELECT name, value FROM settings") or []:
                try:
                    out[name] = json.loads(value)
                except Exception:
                    pass
            return out
        def orch_state(name, max_age=None):
            # A state value the orchestrator keeps (allocate holds, stale claims, ...); None when it isn't kept, can't be read,
            # or was written more than max_age seconds ago (a daemon that stopped).
            rows = orch_rows("SELECT value, written_at FROM state WHERE name = ?", (name,), path=state_db(name))
            if not rows:
                return None
            value, at = rows[0]
            if max_age is not None and time.time() - at > max_age:
                return None
            try:
                return json.loads(value)
            except Exception:
                return None
        GATE_LOG = Path.home() / ".claude" / "session-context" / "{{GateLogName}}"
        def log_gate_event(at, decision, held, tool, percent, account=None):
            # One of the pace gate's events (a hold, a refusal, an exempt call, a prompt answered at the stop) for the pace
            # ledger (M.ORCH-T526): a row of the database's gate_events; appended to the old pace-gate.jsonl instead when the
            # database can't take it right now (held past a short wait, or from before the table), which the daemon reads in.
            # Tagged with the Claude login it ran for (M.ORCH-T774), so a per-CLI login's own window counts only its own gate
            # events, not another account's sharing the same machine-wide log.
            try:
                import sqlite3
                # Only the machine-local file takes an event (M.ORCH-T3116): the committed database a hook used to fall back to
                # before the orchestrator made the local one is replaced by a git pull or sync, taking the rows with it (the
                # 2026-12-04 events behind M.ORCH-T2887); without the local file the event goes to the log, which the daemon reads in.
                path = ORCH_LOCAL_DB
                if has_db(path):
                    started = time.monotonic()
                    try:
                        db = db_connect(2, path)
                        try:
                            db.execute("INSERT INTO gate_events (at, decision, held, tool, percent, account) VALUES (?, ?, ?, ?, ?, ?)",
                                       (at, decision, float(held), tool, percent if isinstance(percent, (int, float)) else None, account or None))
                            db.commit()
                            return
                        finally:
                            db.close()
                    except Exception as e:
                        db_locked(e, started)
            except Exception:
                pass
            try:
                GATE_LOG.parent.mkdir(parents=True, exist_ok=True)
                with open(GATE_LOG, "a", encoding="utf-8") as log:
                    log.write(json.dumps({"at": at, "decision": decision, "held": held, "tool": tool, "percent": percent, "account": account}) + "\n")
            except Exception:
                pass
        def state_tx(timeout=2, table="state", path=None):
            # The orchestrator's database (or path, its local file) with a write transaction open on it, for a mark the hooks
            # keep in it (M.ORCH-T528); None when it isn't there, is from before the table, or stays held past timeout seconds.
            try:
                import sqlite3
                path = path or ORCH_DB
                if not has_db(path):
                    return None
                db = db_connect(timeout, path, isolation_level=None)
            except Exception:
                return None
            started = time.monotonic()
            try:
                db.execute("BEGIN IMMEDIATE")
                db.execute("SELECT 1 FROM " + table + " LIMIT 0")
                return db
            except Exception as e:
                db_locked(e, started)
                db.close()
                return None
        def mark_file(path):
            # A mark's old JSON object file; {} when there's none (or it can't be read).
            try:
                for _ in range(20):
                    try:
                        value = json.loads(path.read_text(encoding="utf-8-sig"))
                        return value if isinstance(value, dict) else {}
                    except PermissionError:
                        time.sleep(0.05)
            except Exception:
                pass
            return {}
        def mark_text(path):
            # A mark file's text; None when there's none (or it can't be read).
            for _ in range(20):
                try:
                    return path.read_text(encoding="utf-8-sig")
                except PermissionError:
                    time.sleep(0.05)
                except Exception:
                    return None
            return None
        def retire_mark_file(path, seen):
            # Moves a mark's file aside as .bak once its text (seen) is in the row, only if it still holds that text
            # (M.ORCH-T544): another hook whose write found the database held may have written it since. It's claimed by a
            # rename first, so a write meanwhile lands as a new file; a claim that isn't what was read goes back.
            claim = path.with_name(path.name + "." + str(os.getpid()) + ".retiring")
            try:
                os.rename(path, claim)
            except Exception:
                return
            bak = path.with_name(path.name + ".bak")
            try:
                if mark_text(claim) == seen:
                    os.replace(claim, bak)
                    return
                try:
                    os.rename(claim, path)  # not when a newer one is already there: that one is kept
                except FileExistsError:
                    os.replace(claim, bak)
            except Exception:
                pass
        _marks_read, _unknown = {}, set()
        def mark_rows(key, sql, args, path=None):
            # A mark's rows (M.ORCH-T542): [] without a database or from before its table. A database held by another write (it's
            # read on every call) isn't waited on long once this hook has read the mark: its copy stands in, and while it was held
            # a moment ago it isn't asked again (a check reads several marks). A fresh hook has no copy, so it waits longer, once,
            # unless a read here already waited and found it held; still held, it's None and the key is in _unknown: the files are
            # all a reader has, and nothing is written from a value that couldn't be read.
            import sqlite3
            path = path or ORCH_DB
            if not has_db(path):
                return []
            def query(timeout):
                started = time.monotonic()
                try:
                    db = db_connect(timeout, path)
                    try:
                        return db.execute(sql, args).fetchall()
                    finally:
                        db.close()
                except sqlite3.OperationalError as e:
                    db_locked(e, started)
                    return [] if "no such table" in str(e) else None
                except Exception:
                    return None
            if time.monotonic() - _held.get("at", -60.0) <= 5:
                if key in _marks_read:
                    return _marks_read[key]
                _unknown.add(key)
                return None
            rows = query(1)
            if rows is None and key not in _marks_read and not _held.get("long"):
                rows = query(5)
                _held["long"] = rows is None
            if rows is None:
                _held["at"] = time.monotonic()
                if key in _marks_read:
                    return _marks_read[key]
                _unknown.add(key)
                return None
            _marks_read[key] = rows
            _unknown.discard(key)
            return rows
        def hook_mark(name, path):
            # A mark the hooks keep (the stop latch, when a key was set aside: M.ORCH-T528): its state row in the orchestrator's
            # database, with the entries of its old file over it, a file being one no hook has read in yet or one a hook kept
            # while the database was held (newer, so it wins). The file is read first: a write reading it in commits the row
            # before it moves the file aside, so a hook reading meanwhile sees the entries in one or the other.
            found = mark_file(path)
            value = {}
            rows = mark_rows(name, "SELECT value FROM state WHERE name = ?", (name,), state_db(name))
            if rows:
                try:
                    v = json.loads(rows[0][0])
                    value = v if isinstance(v, dict) else {}
                except Exception:
                    pass
            value.update(found)
            return json.loads(json.dumps(value))
        def change_hook_mark(name, path, change):
            # Applies change (a function of the mark's entries returning the new entries, or None for no change) as one write
            # transaction on its state row, reading its old file in (kept as .bak) the first time. While the database is held
            # past a short wait, missing or from before the state table, the file is written as before, and read in later.
            # Nothing is written when change has nothing to do.
            if change(json.loads(json.dumps(hook_mark(name, path)))) is None and not path.exists():
                return
            db = state_tx(path=state_db(name))
            if db is not None:
                try:
                    rows = db.execute("SELECT value FROM state WHERE name = ?", (name,)).fetchall()
                    value = {}
                    if rows:
                        try:
                            v = json.loads(rows[0][0])
                            value = v if isinstance(v, dict) else {}
                        except Exception:
                            pass
                    seen = mark_text(path)
                    try:
                        found = json.loads(seen) if seen is not None else {}
                    except Exception:
                        found = {}
                    value.update(found if isinstance(found, dict) else {})
                    new = change(json.loads(json.dumps(value)))
                    if new is None and seen is None:
                        db.execute("ROLLBACK")
                        return
                    db.execute("INSERT OR REPLACE INTO state (name, value, written_at) VALUES (?, ?, ?)",
                               (name, json.dumps(value if new is None else new), time.time()))
                    db.execute("COMMIT")
                    if seen is not None:
                        retire_mark_file(path, seen)
                    return
                except Exception:
                    try:
                        db.execute("ROLLBACK")
                    except Exception:
                        pass
                finally:
                    db.close()
            current = hook_mark(name, path)
            if name in _unknown:
                return  # the row couldn't be read: a file made from the rest would lose what it holds (M.ORCH-T542)
            new = change(json.loads(json.dumps(current)))
            if new is not None:
                write_json(path, new)
        def exported_mark(name, path, table="state", key="name"):
            # A mark kept as a state row and still exported as its file for readers outside the orchestrator (the billing mode
            # for the Launcher, the account record for the statusline: M.ORCH-T528, Settings.ExportedState): whichever of the
            # two was written later; None when there's neither. A database held by a write isn't waited on long.
            row = None
            rows = orch_rows("SELECT value, written_at FROM " + table + " WHERE " + key + " = ?", (name,), timeout=1,
                             path=state_db(name) if table == "state" else local_db() if table in LOCAL_TABLES else None)
            if rows:
                try:
                    row = (json.loads(rows[0][0]), float(rows[0][1]))
                except Exception:
                    pass
            try:
                at = path.stat().st_mtime
                if row is None or at >= row[1]:
                    return read_json(path)
            except Exception:
                pass
            return row[0] if row else None
        def write_exported_mark(name, path, value, table="state", key="name"):
            # The row in one write transaction (when the database takes it), then the exported file.
            # A session's state carries the agent its CLI runs as (M.ORCH-T1743): the stable id the orchestrator started it with,
            # which outlives its pid, /clear and restarts, so a session_states row names its agent.
            agent = (os.environ.get("MINDATTIC_AGENT_ID") or "").strip()
            if table == "session_states" and agent and isinstance(value, dict) and value.get("agent") != agent:
                value = dict(value, agent=agent)
            db = state_tx(table=table, path=state_db(name) if table == "state" else local_db() if table in LOCAL_TABLES else None)
            if db is not None:
                try:
                    db.execute("INSERT OR REPLACE INTO " + table + " (" + key + ", value, written_at) VALUES (?, ?, ?)", (name, json.dumps(value), time.time()))
                    db.execute("COMMIT")
                except Exception:
                    try:
                        db.execute("ROLLBACK")
                    except Exception:
                        pass
                finally:
                    db.close()
            write_json(path, value)
        CLI_MARKS_DIR = Path.home() / ".claude" / "session-context"
        def cli_marks(kind, read=None):
            # {pid: value} of one kind of per-CLI mark ("allocate", "noallocate", "crossrepo": M.ORCH-T528): the database's
            # cli_marks rows, with any <kind>-<pid> file over them (one the daemon hasn't read in yet, or one kept while the
            # database was held: newer either way), less those a <kind>-<pid>.cleared file says were removed while it was held.
            # The files are listed first: the daemon reading one in commits its row before it moves the file aside. Rows a caller
            # has just read itself are passed as read.
            files, cleared = {}, set()
            try:
                for f in CLI_MARKS_DIR.glob(kind + "-*"):
                    rest = f.name[len(kind) + 1:]
                    try:
                        if rest.isdigit():
                            files[rest] = f.read_text(encoding="utf-8", errors="replace")
                        elif rest.endswith(".cleared") and rest[:-len(".cleared")].isdigit():
                            cleared.add(rest[:-len(".cleared")])
                    except Exception:
                        pass
            except Exception:
                pass
            key = "cli:" + kind
            rows = mark_rows(key, "SELECT pid, value FROM cli_marks WHERE kind = ?", (kind,), local_db()) if read is None else read
            if read is None and local_db() == SQL_DB and "down" in _sql:
                # The server didn't answer this run, which mark_rows reads as no rows: this run's own copy stands in, else the
                # marks are unknown, not absent (M.ORCH-T5576: a typed /crossrepo read as never typed).
                if key in _marks_read:
                    rows = _marks_read[key]
                elif "odbc" in _sql:
                    _unknown.add(key)
            rows = rows or []
            out = {str(pid): str(value) for pid, value in rows if str(pid) not in cleared}
            out.update(files)
            return out
        def cli_mark_since(kind):
            # {pid: when it was first written} for each CLI's mark of the kind (M.ORCH-T558: /allocate warms up from when it
            # turned on): its row's since (written_at from before the column), or for a mark only a file holds, the file's time.
            # Read through the gate's deciding transaction while one is open (TX_SINCE).
            marks = cli_marks(kind)
            rows = {}
            def query(sql):
                if TX_SINCE[0] is not None:
                    return TX_SINCE[0].execute(sql, (kind,)).fetchall()
                return orch_rows(sql, (kind,), timeout=1, path=local_db())
            try:
                got = query("SELECT pid, COALESCE(since, written_at) FROM cli_marks WHERE kind = ?")
            except Exception:
                got = None
            if got is None:
                try:
                    got = query("SELECT pid, written_at FROM cli_marks WHERE kind = ?")
                except Exception:
                    got = None
            for pid, at in got or []:
                try:
                    rows[str(pid)] = float(at)
                except Exception:
                    pass
            out = {}
            for pid in marks:
                f = CLI_MARKS_DIR / (kind + "-" + pid)
                try:
                    at = f.stat().st_mtime if f.exists() else None
                except Exception:
                    at = None
                row = rows.get(pid)
                if (CLI_MARKS_DIR / (kind + "-" + pid + ".cleared")).exists() and at is not None:
                    row = None
                out[pid] = min(t for t in (row, at) if t is not None) if (row is not None or at is not None) else time.time()
            return out
        TX_SINCE = [None]  # the gate's deciding transaction while one is open: cli_mark_since reads through it
        def cli_mark(kind, pid):
            # This CLI's mark of the kind (its text), or None when it has none.
            return cli_marks(kind).get(str(pid)) if pid else None
        def cli_mark_sure(kind, pid, until):
            # (this CLI's mark of the kind or None, whether that's known): rows that couldn't be read are asked for again, past
            # the hook's own budget, until the monotonic time until (M.ORCH-T5576). Unknown is never taken for a mark: only the
            # row or file itself is, and a removal kept as a .cleared file while the store was down counts at once.
            mark = cli_mark(kind, pid)
            key = "cli:" + kind
            while pid and mark is None and key in _unknown:
                if (CLI_MARKS_DIR / (kind + "-" + str(pid) + ".cleared")).exists():
                    return None, True
                left = until - time.monotonic()
                if left <= 0:
                    return None, False
                if local_db() == SQL_DB:
                    _sql.pop("down", None)
                try:
                    db = db_connect(left / 2, local_db(), budget=False)
                    try:
                        rows = [tuple(r) for r in db.execute("SELECT pid, value FROM cli_marks WHERE kind = ?", (kind,)).fetchall()]
                    finally:
                        db.close()
                except Exception:
                    time.sleep(0.05)
                    continue
                _marks_read[key] = rows
                _unknown.discard(key)
                mark = cli_marks(kind, rows).get(str(pid))
            return mark, True
        def may_have_cli_mark(kind, pid):
            # Whether this CLI has (or, its rows unreadable, may have) a mark of the kind: a removal goes ahead either way.
            return cli_mark(kind, pid) is not None or "cli:" + kind in _unknown or "down" in _sql
        def set_cli_mark(kind, pid, value):
            # Sets (or with None, removes) a CLI's mark: its cli_marks row in one write transaction, any file for it gone; the
            # file while the database is held past a short wait, missing or older (a removal then leaves <kind>-<pid>.cleared).
            # False when neither could be written.
            if not pid:
                return
            f = CLI_MARKS_DIR / (kind + "-" + str(pid))
            gone = CLI_MARKS_DIR / (kind + "-" + str(pid) + ".cleared")
            def drop(p):
                try:
                    if p.exists():
                        p.unlink()
                except Exception:
                    pass
            db = state_tx(table="cli_marks", path=local_db())
            if db is not None:
                try:
                    if value is None:
                        db.execute("DELETE FROM cli_marks WHERE kind = ? AND pid = ?", (kind, int(pid)))
                    else:
                        # A mark already there keeps when it was first written (M.ORCH-T558: /allocate warms up from when it
                        # turned on); a new one is from now, or from its file kept while the database was held. One removed
                        # while it was held (its .cleared file) starts again. A database from before the column is written as before.
                        now = time.time()
                        try:
                            first = f.stat().st_mtime if f.exists() and not gone.exists() else now
                        except Exception:
                            first = now
                        try:
                            if gone.exists():
                                db.execute("DELETE FROM cli_marks WHERE kind = ? AND pid = ?", (kind, int(pid)))
                            kept = db.execute("SELECT COALESCE(since, written_at) FROM cli_marks WHERE kind = ? AND pid = ?", (kind, int(pid))).fetchall()
                            if kept and kept[0][0] is not None:
                                first = min(first, float(kept[0][0]))
                            db.execute("INSERT OR REPLACE INTO cli_marks (kind, pid, value, written_at, since) VALUES (?, ?, ?, ?, ?)",
                                       (kind, int(pid), str(value), now, first))
                        except Exception as e:
                            if "since" not in str(e):
                                raise
                            db.execute("INSERT OR REPLACE INTO cli_marks (kind, pid, value, written_at) VALUES (?, ?, ?, ?)", (kind, int(pid), str(value), now))
                    db.execute("COMMIT")
                    _marks_read.pop("cli:" + kind, None)
                    drop(f)
                    drop(gone)
                    return True
                except Exception:
                    try:
                        db.execute("ROLLBACK")
                    except Exception:
                        pass
                finally:
                    db.close()
            def write(p, text):
                # A file held open by another process for a moment is retried; one held longer isn't written (M.ORCH-T545:
                # the error went up through the context gate, which isn't inside a try where it's called).
                for _ in range(20):
                    try:
                        p.write_text(text, encoding="utf-8")
                        return True
                    except PermissionError:
                        time.sleep(0.05)
                    except Exception:
                        return False
                return False
            try:
                CLI_MARKS_DIR.mkdir(parents=True, exist_ok=True)
            except Exception:
                return False
            if value is None:
                drop(f)
                if local_db() == SQL_DB or has_db(local_db()):  # a server that's down still holds the row (M.ORCH-T5576)
                    return write(gone, "")
            else:
                if not write(f, str(value)):
                    return False
                drop(gone)
            return True
        def slot_db(timeout=3):
            # The orchestrator's database with a write transaction open on it, for the subagent slots and wants (M.ORCH-T527):
            # a pace gate's check and the slot it takes are one transaction, so Agent calls sent together queue on SQLite's
            # lock instead of the old subagent-slots.lock file. None when the database isn't there, is from before the tables,
            # or stays held past timeout seconds: the gate keeps its slot as a file then, which every gate counts too.
            # None for a CLI on its own login (M.ORCH-T559): its slots are files in its account's folder, apart from every
            # other account's.
            if globals().get("PROFILE_DIR"):
                return None
            try:
                path = local_db()
                if not has_db(path):
                    return None
                # Not held to the run's wait budget (M.ORCH-T653): the slot claim has no file fallback that
                # keeps the allowance, so it waits its own timeout.
                db = db_connect(timeout, path, budget=False, isolation_level=None)
            except Exception:
                return None
            try:
                db.execute("BEGIN IMMEDIATE")
                db.execute("SELECT 1 FROM subagent_slots, subagent_wants LIMIT 0")
                return db
            except Exception:
                db.close()
                return None
        def slot_done(db, commit=True):
            # Ends slot_db's transaction; False when its writes didn't go in.
            ok = True
            try:
                db.execute("COMMIT" if commit else "ROLLBACK")
            except Exception:
                ok = False
            try:
                db.close()
            except Exception:
                pass
            return ok and commit
        def slot_sql(tx, sql, args=()):
            # One statement on the slot tables: in the open transaction tx when there is one, else its own short one. False
            # when the database can't take it (the caller keeps a file instead).
            if tx is not None:
                tx.execute(sql, args)
                return True
            db = slot_db(2)
            if db is None:
                return False
            try:
                db.execute(sql, args)
            except Exception:
                slot_done(db, False)
                return False
            return slot_done(db)
        def release_oldest_slot(cli, marks):
            # SubagentStart: the subagent's mark now counts it, so this CLI's oldest slot (a row, or a file a gate kept while
            # the database was held) is let go.
            mine = str(cli) + "-"
            held = []
            try:
                for f in (marks / "{{SlotDirName}}").iterdir():
                    try:
                        if f.name.startswith(mine):
                            held.append((int(f.name.split("-")[1]), f))
                    except Exception:
                        pass
            except Exception:
                pass
            db = slot_db()
            try:
                if db is not None:
                    held += [(int(ns), rid) for rid, ns in db.execute("SELECT id, taken_ns FROM subagent_slots WHERE cli = ?", (str(cli),))]
                if held:
                    oldest = min(held, key=lambda h: h[0])[1]
                    if isinstance(oldest, int):
                        db.execute("DELETE FROM subagent_slots WHERE id = ?", (oldest,))
                    else:
                        oldest.unlink()
            except Exception:
                pass
            finally:
                if db is not None:
                    slot_done(db)
        def orch_assignments():
            # The tickets the orchestrator has handed out.
            return [r[0] or "" for r in orch_rows("SELECT ticket_id FROM assignments") or []]

        # The folders the orchestrator is set to (settings' WorkspaceRoot and WorktreeRoot), not always the default ones
        # (M.ORCH-T409); MINDATTIC_WORKSPACE still overrides both, its worktrees beside it as before.
        def orchestrator_roots():
            if os.environ.get("MINDATTIC_WORKSPACE"):
                return (os.environ["MINDATTIC_WORKSPACE"], None)
            s = orch_settings()
            return (s.get("WorkspaceRoot") or None, s.get("WorktreeRoot") or None)
        _ws_root, _wt_root = orchestrator_roots()
        WS = Path(_ws_root or r"{{SetupWorkspace}}")
        WT = Path(_wt_root) if _wt_root else WS.parent / (WS.name + ".worktrees")
        # The ticket database the orchestrator and the tickets CLI open (M.ORCH-T398): MINDATTIC_TICKETS_DB when set (or
        # MINDATTIC_WORKFLOW_DB, its name before the rename), else MindAttic.Tickets\data\Tickets.db, in the MindAttic.Workflow
        # folder while only that one exists, as TicketsDb.DefaultPath/HomeFolder find it (M.ORCH-T564).
        def tickets_home():
            return "MindAttic.Workflow" if not (WS / "MindAttic.Tickets").is_dir() and (WS / "MindAttic.Workflow").is_dir() else "MindAttic.Tickets"
        TICKETS_DB = (os.environ.get("MINDATTIC_TICKETS_DB") or os.environ.get("MINDATTIC_WORKFLOW_DB")
                      or str(WS / tickets_home() / "data" / "Tickets.db"))
        def tickets_db(timeout=5.0):
            # The ticket database opened read-only: a missing one raises instead of being created empty (M.ORCH-T546). A caller
            # on a time budget passes how long a locked read may wait.
            import sqlite3
            return sqlite3.connect(Path(os.path.abspath(TICKETS_DB)).as_uri() + "?mode=ro", uri=True, timeout=timeout)

        def repo_of(path, worktrees=True):
            # A repo checkout under the workspace, or (with worktrees) one of /allocate's worktrees of it; None elsewhere.
            try:
                # Git Bash's /d/Projects/... is D:/Projects/... (Windows Python would read it as a folder on this drive).
                p = Path(re.sub(r"^/([a-zA-Z])(?=/|$)", r"\1:", str(path))).resolve()
            except Exception:
                return None
            for base, in_ws in ((WS, True), (WT, False)):
                if not (in_ws or worktrees):
                    continue
                try:
                    rel = p.relative_to(base.resolve())
                except Exception:
                    continue
                if not rel.parts:
                    return None
                name = rel.parts[0]
                if in_ws and not (base / name / ".git").exists():
                    return None
                return name
            return None

        def in_workspace(path):
            # The workspace root or a folder under it. With no repo_of, that's the root's own checkout (M.ORCH-T5592).
            try:
                p = Path(re.sub(r"^/([a-zA-Z])(?=/|$)", r"\1:", str(path))).resolve() if path else None
                return p is not None and (p == WS.resolve() or WS.resolve() in p.parents)
            except Exception:
                return False

        _canonical_repo_cache = {}
        def canonical_repo(name):
            # name's current name, by the ticket database's repo rename history (repo_renames): the same chain
            # TicketsDb's own rename resolver follows for a former repo name (M.ORCH-T565). A repo's folder on disk
            # is renamed by hand, sometime after `tickets repo rename` moves every ticket to the new name there, so
            # a window still standing in the old folder (or a ticket, or a typed --repo, naming the old one) would
            # otherwise look like a different repo from the one the ticket database now calls it. Cached per name
            # for this call: the chain is walked at most once per name per hook invocation.
            key = (name or "").lower()
            if not key:
                return name
            if key in _canonical_repo_cache:
                return _canonical_repo_cache[key]
            cur, seen = name, {key}
            try:
                db = tickets_db()
                try:
                    while True:
                        row = db.execute("SELECT new_name FROM repo_renames WHERE old_name = ? COLLATE NOCASE ORDER BY seq DESC LIMIT 1", (cur,)).fetchone()
                        if not row or row[0].lower() in seen:
                            break
                        cur = row[0]
                        seen.add(cur.lower())
                finally:
                    db.close()
            except Exception:
                pass
            _canonical_repo_cache[key] = cur
            return cur

        def same_repo(a, b):
            # Whether a and b name the same repo: the same folder, or one a former name of the other's current one
            # (M.ORCH-T565), so a rename doesn't make a window refuse its own repo's tickets until its folder catches up.
            if not a or not b:
                return False
            return a.lower() == b.lower() or canonical_repo(a).lower() == canonical_repo(b).lower()
        """;

    /// <summary>
    /// Python shared by both hooks (needs <c>json</c>, <c>os</c> and <c>time</c>): <c>publish_status(kind, payload)</c> writes one
    /// envelope line to the daemon's status inbox (<see cref="Status.StatusInbox"/>, M.ORCH-T872), so a turn that ended reaches it
    /// the moment it did rather than at its next look at <c>refresh.now</c>. Best effort and never blocking: the pipe is opened
    /// only if it exists (no daemon, or every listener busy, fails at once), the line is a few hundred bytes (well inside the
    /// pipe's buffer), and any failure is swallowed, so it can never fail or hold up the hook.
    /// </summary>
    internal static string StatusInboxPython => $$"""
        def publish_status(kind, payload):
            if os.name != "nt":
                return
            try:
                envelope = dict(kind=kind, v=1, at=time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), pid=os.getpid(), payload=payload or dict())
                line = json.dumps(envelope) + "\n"
                for name in ("{{Status.StatusStream.InboxPipeName}}", "{{Status.StatusStream.LegacyInboxPipeName}}"):
                    try:
                        fd = os.open("\\\\.\\pipe\\" + name, os.O_WRONLY | getattr(os, "O_BINARY", 0))
                    except OSError:
                        continue
                    try:
                        os.write(fd, line.encode("utf-8"))
                    finally:
                        os.close(fd)
                    return
            except Exception:
                pass
        """;

    /// <summary>Python shared by both hooks (needs <c>json</c>, <c>os</c>, <c>re</c> and <c>Path</c>): the commands exempt from
    /// orchestration pacing (<see cref="Settings.OrchestratorSettings.ExemptCommands"/>), read live from the orchestrator's
    /// settings.json so an edit applies to the next prompt, and which of them a prompt or Skill names (M.ORCH-T198).</summary>
    internal static string ExemptPython => $$"""
        EXEMPT_DEFAULT = [{{string.Join(", ", Settings.OrchestratorSettings.DefaultExemptCommands.Select(c => "\"" + c + "\""))}}]
        def exempt_commands():
            try:
                names = orch_settings().get("ExemptCommands")
            except Exception:
                names = None
            if not isinstance(names, list):
                names = EXEMPT_DEFAULT
            # /throttle and /unthrottle are gone: a list still naming them means /pacing, which replaced them (M.ORCH-T483).
            names = {str(n).strip().lstrip("/").lower() for n in names if str(n).strip().lstrip("/")}
            return {"pacing" if n in ("throttle", "unthrottle") else n for n in names}
        def exempt_prompt(text):
            # The exempt command a typed prompt starts with ("/deploy now" -> "/deploy"), or None.
            m = re.match(r"\s*/([^\s/]+)(?:\s|$)", text or "")
            return "/" + m.group(1).lower() if m and m.group(1).lower() in exempt_commands() else None
        def exempt_skill(name):
            return bool(name) and str(name).strip().lstrip("/").lower() in exempt_commands()
        """;

    /// <summary>Python shared by both hooks (needs <c>json</c>, <c>os</c>, <c>re</c>, <c>time</c>, <c>Path</c> and <c>repo_of</c>):
    /// the per-CLI <c>crossrepo-&lt;pid&gt;</c> and <c>allocate-&lt;pid&gt;</c> marks. The context gate writes them for a typed
    /// /crossrepo or /allocate, the pace gate for the same command called through the Skill tool, but only when the user's
    /// own latest prompt asked for it (M.ORCH-T435): both are the user's choice, never the model's.</summary>
    internal const string MarksPython = """
        SESSION_MARKS = Path.home() / ".claude" / "session-context"
        # What the user's typed prompt asks for by name ("use crossrepo for X", "turn auto-pilot on", or the command itself).
        ASKS_FOR = {"crossrepo": re.compile(r"\bcross[\s_-]?repos?\b", re.I), "allocate": re.compile(r"\bauto[\s_-]?pilot\b|\ballocate\b", re.I)}
        def asked_for(prompt):
            return sorted(k for k, r in ASKS_FOR.items() if r.search(prompt or ""))
        def session_state(sid):
            sid = re.sub(r"[^A-Za-z0-9_.-]", "_", str(sid or ""))
            if not sid:
                return {}
            # Its session_states row or its exported .state.json, whichever was written later (M.ORCH-T528).
            try:
                value = exported_mark(sid, SESSION_MARKS / (sid + ".state.json"), table="session_states", key="session_id")
                return value if isinstance(value, dict) else {}
            except Exception:
                return {}
        def allocate_repos(pid):
            # What /allocate turned on in THIS CLI (its repos, or "*"): it works them through its own subagents.
            # Never another CLI's: one you're using is never pushed onto tickets because its repo was named elsewhere.
            # Its cli_marks row (M.ORCH-T528), or its allocate-<pid> file as cli_marks reads it.
            try:
                return [n.strip() for n in (cli_mark("allocate", pid) or "").split(",") if n.strip()] if pid else []
            except Exception:
                return []
        ALLOCATE_NOTE = [None]
        def known_clis():
            # {pid: {"sessions": [ids], "cwd": its latest cwd}} of every CLI still running that a session's state (its
            # session_states row or .state.json) or an /allocate mark names (M.ORCH-T599).
            found = {}
            def add(sid, s, at):
                if not isinstance(s, dict) or not str(s.get("pid") or "").isdigit():
                    return
                e = found.setdefault(str(s["pid"]), {"sessions": [], "cwd": None, "at": -1.0})
                if sid and sid not in e["sessions"]:
                    e["sessions"].append(sid)
                if s.get("cwd") and at > e["at"]:
                    e["cwd"], e["at"] = s.get("cwd"), at
            try:
                for sid, value, at in orch_rows("SELECT session_id, value, written_at FROM session_states", (), timeout=1, path=local_db()) or []:
                    try:
                        add(str(sid), json.loads(value), float(at))
                    except Exception:
                        pass
            except Exception:
                pass
            try:
                for f in SESSION_MARKS.glob("*.state.json"):
                    try:
                        add(f.name[:-len(".state.json")], json.loads(f.read_text(encoding="utf-8")), f.stat().st_mtime)
                    except Exception:
                        pass
            except Exception:
                pass
            for kind in ("allocate", "noallocate"):
                try:
                    for each in cli_marks(kind):
                        found.setdefault(str(each), {"sessions": [], "cwd": None, "at": -1.0})
                except Exception:
                    pass
            return {p: e for p, e in found.items() if process_started(p) is not None}
        def cli_label(pid, cwd):
            r = repo_of(cwd) if cwd else None
            return "CLI " + str(pid) + (" (" + r + ")" if r else "")
        ALLOCATE_RESUME = "orchestrator settings --allocate true resumes it"
        def allocation_paused():
            # The master switch (orchestrator settings --allocate false, M.ORCH-T1491): while it's off, orchestrator next hands
            # no CLI anything, whatever its own /allocate says. Read as on when the settings can't be read.
            try:
                return orch_settings().get("Allocate") is False
            except Exception:
                return False
        def set_allocate(pid, args, cwd):
            # /allocate, then a word when it's switched on in a CLI while allocation is paused globally (M.ORCH-T1491): it's
            # recorded, but nothing is handed out until the master switch is back on, and the reply has to say so.
            why = set_allocate_targets(pid, args, cwd)
            if why is None and not re.match(r"\s*off\b", args or "", re.I) and allocation_paused():
                ALLOCATE_NOTE[0] = ((ALLOCATE_NOTE[0] + " ") if ALLOCATE_NOTE[0] else "/allocate on was recorded for this CLI. ") + (
                    "But allocation is paused globally (orchestrator settings --allocate false), so orchestrator next hands no CLI "
                    "any ticket, this one included, until " + ALLOCATE_RESUME + ". Say so plainly in your reply, and don't "
                    "start working tickets for it here until then.")
            return why
        def set_allocate_targets(pid, args, cwd):
            # /allocate [off|all] [-repo=A,B] [-target=X,Y|others|all] (M.ORCH-T599): -target names the CLIs whose own records
            # change (PIDs, session ids or a CLI's repo or folder name; "others" is every CLI but this one, "all" every one);
            # without it, this CLI's alone. ALLOCATE_NOTE says which it changed and any target that matched none.
            ALLOCATE_NOTE[0] = None
            m = re.search(r"(?:^|\s)-{1,2}targets?\b\s*[=:]?\s*(\[[^\]]*\]|\"[^\"]*\"|'[^']*'|\S+(?:\s*,\s*\S+)*)", args, re.I)
            if not m:
                return set_allocate_one(pid, args, cwd)
            # "off all" with a -target is off for those targets: -target=all is how every CLI is named.
            rest = re.sub(r"^off\s+all\b", "off", (args[:m.start()] + " " + args[m.end():]).strip(), flags=re.I)
            wanted = [t.strip(" \t.;:'\"`()[]<>") for t in re.split(r"[\s,]+", m.group(1).strip("[]\"'"))]
            wanted = [t for t in wanted if t]
            if not wanted:
                return "/allocate -target= names the CLIs (PIDs or session ids or names, comma-separated), others or all. Nothing changed."
            clis = known_clis()
            me = str(pid or "")
            if me:
                clis.setdefault(me, {"sessions": [], "cwd": cwd, "at": -1.0})
                clis[me]["cwd"] = cwd or clis[me]["cwd"]
            import fnmatch
            picked, missed = [], []
            for t in wanted:
                low = t.lower()
                if low in ("all", "*", "every", "everyone"):
                    hits = list(clis)
                elif low in ("others", "other", "rest"):
                    hits = [p for p in clis if p != me]
                elif low in ("this", "me", "self", "here"):
                    hits = [me] if me else []
                elif t.isdigit():
                    hits = [t] if t in clis else []
                else:
                    hits = []
                    for p, e in clis.items():
                        c = e.get("cwd") or ""
                        names = [n.lower() for n in (repo_of(c) if c else None, Path(c).name if c else None) if n]
                        if (any(s.lower() == low or (len(low) >= 4 and s.lower().startswith(low)) for s in e["sessions"])
                                or any(n == low or fnmatch.fnmatchcase(n, low) for n in names)):
                            hits.append(p)
                if not hits:
                    missed.append(t)
                for p in hits:
                    if p not in picked:
                        picked.append(p)
            if not picked:
                return ("/allocate -target=" + ",".join(wanted) + " matched no running CLI, so nothing changed. Name them by PID, session id or "
                        "repo (orchestrator clis lists them), or use -target=others or -target=all.")
            changed, refused = [], []
            for p in sorted(picked, key=lambda x: int(x) if x.isdigit() else 0):
                c = clis.get(p, {}).get("cwd") or (cwd if p == me else "")
                if not re.match(r"(off|all)\b", rest, re.I) and not re.search(r"-{1,2}repo\b", rest, re.I) and not repo_of(c or ""):
                    refused.append(cli_label(p, c) + ": its repo isn't known, so name the repos with -repo=")
                    continue
                why = set_allocate_one(p, rest, c)
                if why:
                    refused.append(cli_label(p, c) + ": " + why)
                else:
                    changed.append(cli_label(p, c) + (" (this one)" if p == me else ""))
            if not changed:
                return "/allocate -target changed no CLI. " + " ".join(refused)
            what = "off" if re.match(r"off\b", rest, re.I) else "on"
            note = "/allocate " + what + " was recorded for " + ", ".join(changed) + "."
            if refused:
                note += " Not changed: " + "; ".join(refused) + "."
            if missed:
                note += " No running CLI matched " + ", ".join(missed) + "."
            if me not in picked:
                note += " This CLI's own /allocate is unchanged, so don't work any tickets here for it: just say which CLIs changed."
            ALLOCATE_NOTE[0] = note
            return None
        def set_allocate_one(pid, args, cwd):
            # /allocate [off|all] [-repo=A,B]: the CLI works those repos' tickets through its own subagents (its own
            # repo when none are named, or every child repo at the workspace root, M.ORCH-T5592) until /allocate off there. Nothing is marked for any other CLI. A name may be a
            # wildcard (-repo=GTFO.*), kept as typed and matched wherever the repos are read (M.ORCH-T165).
            # Returns why nothing changed, or None once it's recorded.
            import fnmatch
            if re.search(r"-{1,2}repos\b", args, re.I):
                # The -repos alias is gone (it read as a different switch); say so rather than guess what was meant.
                return "/allocate takes -repo=A,B (wildcards too: -repo=GTFO.*); -repos is gone. Nothing changed: type it again with -repo."
            names = allocate_repos(pid)
            if "cli:allocate" in _unknown:
                # Its row couldn't be read (M.ORCH-T542): a list made from nothing would drop the repos it already has.
                return "The orchestrator's database is held by another write, so this CLI's /allocate couldn't be read. Nothing changed: type it again in a moment."
            mine = repo_of(cwd or "")
            m = re.search(r"-{1,2}repo\b\s*[=:]?\s*\[?([^\]\s,]+(?:\s*,\s*[^\]\s,]+)*)\]?", args, re.I)
            named = [r.strip() for r in m.group(1).replace(" ", ",").split(",") if r.strip() and r.strip().lower() not in ("on", "off", "this", "all")] if m else ([mine] if mine else [])
            lower = {n.lower() for n in named}
            if re.match(r"off\b", args, re.I):
                # A repo this CLI covers only through "*" or a wildcard can't be switched off on its own: removing its name
                # would change nothing and it would go on being worked, so say so and change nothing.
                covered = [(n, p) for n in named if m for p in names
                           if p.lower() != n.lower() and fnmatch.fnmatchcase(n.lower(), p.lower())]
                if covered and not re.match(r"off\s+all\b", args, re.I):
                    n, p = covered[0]
                    return (n + " is worked here through /allocate " + ("all" if p == "*" else "-repo=" + p) + ", so it can't be switched "
                            "off on its own. Nothing changed: type /allocate off, then /allocate -repo= with the repos you do want.")
                names = [] if re.match(r"off\s+all\b", args, re.I) or not m else [n for n in names if n.lower() not in lower]
            elif re.match(r"all\b", args, re.I):
                names = ["*"]
            elif not m and not mine and in_workspace(cwd):
                names = ["*"]  # at the workspace root: drill down into every child repo (M.ORCH-T5592)
            else:
                names = [n for n in names if n != "*" and n.lower() not in lower] + named
            try:
                (SESSION_MARKS / "autopilot.order").unlink()  # the old workspace-wide list: nothing reads it any more
            except Exception:
                pass
            if re.match(r"off\s+all\b", args, re.I):
                for each in cli_marks("allocate"):  # off everywhere: every CLI's, recorded as typed off, each winding down
                    try:
                        set_cli_mark("noallocate", each, WIND)
                        set_cli_mark("allocate", each, None)
                        if may_have_cli_mark("foreman", each):
                            set_cli_mark("foreman", each, None)
                    except Exception:
                        pass
                # Off in the CLIs it wasn't on in too, so the Foreman (M.ORCH-T5554) never turns it on there: marked wound down
                # already, there being nothing to quicksave for.
                for each in known_clis():
                    try:
                        if cli_mark("noallocate", each) is None:
                            set_cli_mark("noallocate", each, "")
                        if may_have_cli_mark("foreman", each):
                            set_cli_mark("foreman", each, None)
                    except Exception:
                        pass
            if may_have_cli_mark("foreman", pid):  # typed by you: this CLI's /allocate is yours now, not the Foreman's (M.ORCH-T5549)
                set_cli_mark("foreman", pid, None)
            if pid and names:
                if set_cli_mark("allocate", pid, ",".join(names)) is False:
                    return ("The orchestrator's database is held by another write and this CLI's /allocate file is held open, so it "
                            "couldn't be recorded. Nothing changed: type it again in a moment.")
                if may_have_cli_mark("noallocate", pid):
                    set_cli_mark("noallocate", pid, None)
            else:
                if may_have_cli_mark("allocate", pid):
                    set_cli_mark("allocate", pid, None)
                if pid and re.match(r"off\b", args, re.I):
                    set_cli_mark("noallocate", pid, WIND)
            return None
        # A freshly opened CLI starts with /allocate off (M.ORCH-T522, reversing M.ORCH-T476's on-by-default): only a typed
        # /allocate marks it.
        CROSSREPO_NOTE = [None]
        def set_crossrepo(pid, args):
            # /crossrepo <A,B|all> lets this CLI work other repos too (the explicit exception to M.ORCH-T95); /crossrepo off ends it.
            if not pid:
                return None
            if not args or re.match(r"off\b", args, re.I):
                if may_have_cli_mark("crossrepo", pid):
                    set_cli_mark("crossrepo", pid, None)
            else:
                # The -repo= form /allocate takes is accepted too, and each name is trimmed of surrounding punctuation
                # ("-repo=A,B." is A and B, M.ORCH-T591): the mark holds clean names the write guard can match.
                body = re.sub(r"^\s*-{1,2}repo\b\s*[=:]?\s*", "", args, flags=re.I)
                names = []
                for r in re.split(r"[\s,;]+", body):
                    r = r.strip(" \t.,;:'\"`()[]<>")
                    if r and r.lower() not in [n.lower() for n in names]:
                        names.append(r)
                if len(names) == 1 and names[0].lower() == "on":
                    set_cli_mark("crossrepo", pid, "all")
                    CROSSREPO_NOTE[0] = "/crossrepo: this CLI may work any repo."
                elif names:
                    set_cli_mark("crossrepo", pid, ",".join(names))
                    import fnmatch
                    def known(n):
                        if n in ("*",) or n.lower() == "all":
                            return True
                        try:
                            dirs = [d.name for d in WS.iterdir() if (d / ".git").exists()]
                            canon = (canonical_repo(n) or n).lower()
                            return any(fnmatch.fnmatchcase(d.lower(), n.lower()) or d.lower() == canon for d in dirs)
                        except Exception:
                            return False
                    ok = [n for n in names if known(n)]
                    bad = [n for n in names if n not in ok]
                    note = "/crossrepo: this CLI may work " + (", ".join(ok) if ok else "no known repo") + "."
                    if bad:
                        note += " Not a known repo here (check the spelling): " + ", ".join(bad) + "; edits there stay refused."
                    CROSSREPO_NOTE[0] = note
                elif may_have_cli_mark("crossrepo", pid):
                    set_cli_mark("crossrepo", pid, None)
            return None
        # /allocate off winds this CLI down (M.ORCH-T572, which retired /handoff): no new ticket is claimed, the subagents working
        # finish, land and close, and once the last of them has, its turn quicksaves this repo's handoff as /quicksave does. Its
        # noallocate mark reads WIND until that quicksave, then "" (off, wound down).
        WIND = "wind"
        # The shared runner's save, as /quicksave runs it.
        QUICKSAVE = re.compile(r"prose-agent\.ps1['\"]?\s+(?:-Command\s+)?save\b", re.I)
        def winding_down(pid):
            # Whether /allocate off left this CLI to quicksave once its last subagent has landed.
            try:
                return bool(pid) and cli_mark("noallocate", pid) == WIND
            except Exception:
                return False
        def wound_down(pid):
            # Its quicksave is made: off stays off, nothing more to save.
            if winding_down(pid):
                set_cli_mark("noallocate", pid, "")
        def wind_down_told(repo):
            # What a winding-down CLI is told when its turn ends with none of its subagents still working.
            return ("/allocate is off in this CLI and its last subagent has landed and closed. Quicksave this repo's handoff now, "
                    "exactly as /quicksave does: compose Task, Decisions, State and Next for what this CLI was doing and run the shared "
                    "runner's save from this CLI's folder (& <workspace root>\\MindAttic.Agency\\prose-agent.ps1 save "
                    "-RepoRoot (Get-Location) -Task '...' -Decisions '...' -State '...' -Next '...'; with no MindAttic.Agency there, "
                    "mindattic-agent-standard\\prose-agent.ps1 is the same script). Then say exactly \"" + repo +
                    " quiet, handoff saved\" and end your turn. Start no ticket or subagent.")
        """;

    // The context gate acts on these when they're typed (UserPromptSubmit), and the pace gate when the model calls them through the
    // Skill tool after the user's own prompt asked for them (M.ORCH-T435); the files make them real slash commands.
    internal const string PacingCommand = """
        ---
        description: "/pacing off runs this CLI without pace holds until it closes or /pacing on; a new CLI starts off; a bare /pacing says which this CLI is on. The week's pace is held and lifted with it; the stops at the login's cutoffs still apply."
        argument-hint: "[on|off]"
        disable-model-invocation: true
        ---
        /pacing $ARGUMENTS was typed in this CLI, and MindAttic.Orchestrator's context gate has recorded it for this CLI process only. With off: no pace holds (subagents included) until the CLI closes or /pacing on is typed, the week's pace included: neither its tool-call hold and slower subagents above the week's line to its cutoff, nor its wind-down just under the cutoff. Its usage still counts toward its login's pace, so other CLIs absorb it, and the stops at the login's cutoffs still apply. With on: this CLI is held to the pace again. Reply with one short line confirming which, then carry on with whatever was asked.
        """;

    /// <summary>The /unthrottle and /throttle command files earlier versions wrote, word for word: /pacing replaced them
    /// (M.ORCH-T483), so a copy still exactly ours is deleted, and one the user rewrote is left alone.</summary>
    internal static readonly (string File, string Body)[] RetiredCommands =
    [
        ("unthrottle.md", """
            ---
            description: Run this CLI unthrottled (no pace holds) until it closes, for when something has to get done fast.
            ---
            MindAttic.Orchestrator's context gate has exempted this CLI process from pace holds, subagents included, until the CLI closes or you run /throttle. Its usage still counts toward the 5-hour pace, so other CLIs absorb the slowdown. Reply with one short line confirming this CLI is now unthrottled, then carry on with whatever was asked.
            """),
        ("throttle.md", """
            ---
            description: Put this CLI back under the orchestrator's pace holds after /unthrottle.
            ---
            MindAttic.Orchestrator's context gate has put this CLI process back under pace holds. Reply with one short line confirming this CLI is paced again.
            """),
        // /autopilot and its alias /work, replaced by /allocate (M.ORCH-T560): deleted while they're still the installed text.
        ("autopilot.md", RetiredAutopilotCommand),
        ("work.md", RetiredAutopilotCommand
            .Replace("description: This CLI works", "description: The same as /autopilot. This CLI works")
            .Replace("/autopilot $ARGUMENTS is running", "/work $ARGUMENTS (the same as /autopilot $ARGUMENTS) is running")),
        // /handoff, folded into /allocate off (M.ORCH-T572).
        ("handoff.md", RetiredHandoffCommand),
    ];

    /// <summary>Deletes a retired command file in <paramref name="commandsDir"/> that's still exactly ours; returns what went.</summary>
    private const string RetiredAutopilotCommand = """
        ---
        description: This CLI works the open tickets of its own repo (or -repo=A,B, wildcards like -repo=GTFO.*, or "all") through its own subagents, each in its own worktree, landing on main and closing the ticket, until none are left. /autopilot off stops it in this CLI; /autopilot off all in every CLI.
        argument-hint: "[off|off all|all] [-repo=A,B | -repo=GTFO.*]"
        ---
        /autopilot $ARGUMENTS is running in this CLI. MindAttic.Orchestrator's gates record it for this CLI only (no other CLI is affected) when the user typed it, or when you called it through the Skill tool because the user's own latest prompt asked for autopilot; a Skill call the user didn't ask for is refused and records nothing, so never start it on your own. Once recorded, while it's on, the repos named (a wildcard such as GTFO.* names every repo it matches) are this CLI's cross-repo exception so your subagents can work and close tickets there.

        If the arguments start with "off": reply with one short line confirming autopilot is off in this CLI (with -repo, just for those repos; "off all": in every CLI). Subagents already working finish their tickets. Then end your turn.

        Otherwise you work the tickets yourself, through subagents, now:
        1. Run `orchestrator next --repos "<repos>" --claim`, where <repos> is the -repo list as typed (wildcards included), * for all, or this CLI's own repo when none are named; keep the quotes so no shell expands a wildcard. It claims the next workable tickets (fixes and tickets the user approved, in queue order, as many as the pace allows right now), makes each its own git worktree, and prints each ticket's id and a full prompt.
        2. Start one subagent per ticket it printed, every one of them at once, all in one message, each with exactly the prompt printed for it (a general-purpose subagent, in the foreground). Don't hold a claimed ticket back because its files overlap another's: each works only in its own worktree, commits, rebases onto the repo's main line as it lands, and closes its ticket.
        3. When they've returned, say in one line per ticket what happened, and go back to step 1.
        4. Stop when `orchestrator next` hands out nothing (it says why: none left, waiting for approval, or the pace), and say so in one short line. Don't start anything else on your own. Nothing works these tickets in the background: it's this CLI's own subagents or nobody. Autopilot stays on here, so when this turn ends while the repos still have workable tickets and the pace has room, the orchestrator sends this CLI back to step 1; /autopilot off stops that.
        """;

    internal static IEnumerable<string> DeleteRetiredCommands(string commandsDir)
    {
        foreach (var (file, body) in RetiredCommands)
        {
            var path = Path.Combine(commandsDir, file);
            bool gone;
            try { gone = File.Exists(path) && File.ReadAllText(path) == body && TryDeleteFile(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { gone = false; }
            if (gone) yield return "deleted commands/" + file;
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal const string AllocateCommand = """
        ---
        description: Auto-allocates the open tickets of this CLI's repo (at the workspace root, every child repo's; or -repo=A,B, wildcards like -repo=GTFO.*, or "all") to its own subagents whenever one has a free slot, all in the repo's own checkout on main (no worktrees or branches), each landing on main and closing its ticket, until none are left. /allocate off stops it in this CLI (its subagents finish, then it quicksaves its repo's handoff); /allocate off all in every CLI; -target=PID,PID|others|all turns it on or off in other CLIs.
        argument-hint: "[off|off all|all] [-repo=A,B | -repo=GTFO.*] [-target=PID,session,name | -target=others | -target=all]"
        ---
        /allocate $ARGUMENTS is running in this CLI. MindAttic.Orchestrator's gates record it for this CLI only (no other CLI is affected) when the user typed it, or when you called it through the Skill tool because the user's own latest prompt asked for it; a Skill call the user didn't ask for is refused and records nothing, so never start it on your own. Once recorded, while it's on, the repos named (a wildcard such as GTFO.* names every repo it matches) are this CLI's cross-repo exception so your subagents can work and close tickets there.

        -target= points it (on or off) at other CLIs instead of this one, each changed in its own record: a comma-separated list of CLIs, each a PID, a session id (or its first 4+ characters) or a name (the repo or folder the CLI runs in, wildcards too), or a selector: -target=others (every running CLI except this one) or -target=all (every running CLI, this one included). For example /allocate off -target=others, /allocate off -target=4120,8836, /allocate -target=GTFO.Api, /allocate all -target=all. Without -repo a targeted CLI works its own repo, or every child repo when it runs at the workspace root. If the arguments have -target: say in one short line each CLI the orchestrator's note says it changed (and any target that matched none). Only if it was switched on and this CLI is among those changed, go on to the steps below; otherwise end your turn without working any tickets here. A target that matches no running CLI changes nothing.

        If the arguments start with "off" (and have no -target): reply with one short line confirming /allocate is off in this CLI (with -repo, just for those repos; "off all": in every CLI). Claim no new ticket and start no new subagent; subagents already working finish, land and close their tickets. Once it's off for every repo here and this CLI's last subagent has, the orchestrator has it quicksave this repo's handoff, as /quicksave does, and say "<repo> quiet, handoff saved" (with nothing working, that's at the end of this turn). Then end your turn.

        Otherwise you work the tickets yourself, through subagents, now:
        1. Run `orchestrator next --repos "<repos>" --claim`, where <repos> is the -repo list as typed (wildcards included), * for all, or when none are named this CLI's own repo; at the workspace root, drill down: pass * so every child repo's tickets are found, never just the root's own; keep the quotes so no shell expands a wildcard. It claims the next workable tickets (fixes and tickets the user approved, in queue order, as many as the pace allows right now), records each as this CLI's, and prints each ticket's id, its `model:` line and a full prompt. When this CLI works one repo and that has nothing for it, next may hand out another repo's approved tickets instead, saying so on a `switched:` line: work them the same way, in their repo, and keep asking for this CLI's own repo, which always comes first. Every ticket is worked in its repo's own checkout on main: no worktree or branch is made.
        2. Start one subagent per ticket it printed, every one of them at once, all in one message, each with exactly the prompt printed for it and on the model its `model:` line names (the Agent tool's model: sonnet or opus; a general-purpose subagent, in the foreground). Don't hold a claimed ticket back because its files overlap another's: they share the checkout, and each touches only its own ticket's files, stages them by explicit path (never git add -A), commits one ticket per commit naming its paths (git commit -m ... -- <path> ..., so another agent's staged files never ride along, M.ORCH-T1149), lands with git fetch + git merge --no-edit origin/main (never a stash, M.ORCH-T1417), pushes to main, and closes its ticket with --ref.
        3. When they've returned, say in one line per ticket what happened, and go back to step 1.
        4. Stop when `orchestrator next` hands out nothing (it says why: none left, waiting for approval, or the pace), and say so in one short line. Don't start anything else on your own. Nothing works these tickets in the background: it's this CLI's own subagents or nobody. /allocate stays on here, so when this turn ends while the repos still have workable tickets and the pace has room, the orchestrator sends this CLI back to step 1; /allocate off stops that.
        5. When it says the repos ran dry (no open tickets left at all, none waiting or being worked), and no subagent of yours is still working, offer a bug hunt and only offer it: ask the user in one line whether to run /bughunt on those repos, then end your turn. Never start a hunt unasked. Hunt only if the user's reply is an explicit yes (anything else, silence included, is a no; after a no, don't ask again until a ticket has been worked there since). On a yes, hunt those repos for real bugs as /bughunt does, but fix nothing yourself: file each confirmed bug as its own fix ticket in its repo (`tickets ticket new --repo <repo> --type fix --summary '<the bug and where> (found by bughunt)'`), say in one line how many you filed, and go back to step 1 so /allocate's subagents work them.
        """;

    /// <summary>The /handoff command file, word for word: retired by M.ORCH-T572 (/allocate off winds a CLI down and quicksaves
    /// it instead), so a copy still exactly ours is deleted.</summary>
    private const string RetiredHandoffCommand = """
        ---
        description: Wind every CLI down for an account switch and pick up after it. Nothing new starts, what's working finishes, lands and closes, each CLI quicksaves its repo's handoff, and you're told when it's all quiet. /handoff off cancels it; /handoff status lists what's still working.
        argument-hint: "[off|status]"
        ---
        /handoff $ARGUMENTS is running in this CLI. MindAttic.Orchestrator's gates record it for every CLI when the user typed it, or when you called it through the Skill tool because the user's own latest prompt asked for a handoff; a Skill call the user didn't ask for is refused and records nothing, so never start it on your own.

        If the arguments start with "off" or "cancel": reply with one short line confirming the handoff is cancelled and new work starts again. Then end your turn.

        If the arguments are "status": run `orchestrator handoff status` and show what it prints. Then end your turn.

        Otherwise a handoff is under way in every CLI: `orchestrator next` hands out nothing, autopilot sends no CLI back for work, no new subagent starts, and tickets claimed for a subagent that never started go back to the queue. In this CLI:
        1. Start no ticket or subagent. If subagents of yours are still working, let them finish, land and close their tickets.
        2. Then quicksave this repo's handoff exactly as /quicksave does: compose Task, Decisions, State and Next for what this CLI was doing, and run the shared runner's save from this CLI's folder: `& <workspace root>\mindattic-agent-standard\prose-agent.ps1 save -RepoRoot (Get-Location) -Task '...' -Decisions '...' -State '...' -Next '...'` (the workspace root is the folder this repo sits in; single-quote the strings, doubling any ' inside).
        3. Then say exactly "<repo> quiet, handoff saved", <repo> being this CLI's repo, and end your turn.

        The orchestrator's daemon says "All quiet, safe to switch accounts" once nothing is working in any CLI. On the new account each CLI's start loads its handoff (as /quickload does) and gets its /allocate back; memories are local files, so they carry over.
        """;

    internal const string CrossRepoCommand = """
        ---
        description: Let this CLI work other repos too (the one exception to "a repo's window works only that repo"). /crossrepo off ends it.
        argument-hint: "<Repo,Repo|all|off>"
        ---
        /crossrepo $ARGUMENTS is running in this CLI. MindAttic.Orchestrator's gates record it for this CLI process, until it closes, when the user typed it, or when you called it through the Skill tool because the user's own latest prompt asked for cross-repo work; a Skill call the user didn't ask for is refused and records nothing, so never start it on your own.

        If the arguments are empty or "off": reply with one short line confirming this window is back to its own repo only.

        Otherwise reply with one short line confirming this window may now also edit and close tickets in the repos named ("all" means any repo), then carry on with whatever was asked.
        """;

    /// <summary>/org and /organization (M.ORCH-T686): the organization's commands, each only running <c>orchestrator org</c>.</summary>
    internal static readonly string OrgCommand = OrgCommandFor("org");
    internal static readonly string OrganizationCommand = OrgCommandFor("organization");

    private static string OrgCommandFor(string name) => """
        ---
        description: "The organization: /NAME usage prints every member's usage table; /NAME login <who> signs a member in; /NAME members lists them (add, set and remove change them); /NAME start <repo> <who> starts a CLI on a member's login; /NAME allow <who> [--until <reset|time>] lets that member's login take work past its weekly target until its weekly reset, /NAME disallow <who> takes it back, and /NAME limit [<who> --weekly <pct> --5h <pct> | --reset] lists or sets each member's usage cutoffs (90% of the week and 98% of the 5-hour window by default). <who> is a member's email, the part before the @, name, first name, login alias or initials. Each works on the org chosen in the dashboard's switcher; --org <id|name> picks another. /NAME help lists them."
        argument-hint: "[usage [--detail] [--since <date>] [--csv|--json] [--md|--html <file>] | login <who> | members [add|set|remove ...] | start <repo> <who> | allow <who> [--until <reset|time>] | disallow <who> | limit [<who> --weekly <pct> --5h <pct> | --reset] | help] [--org <id|name>]"
        ---
        /NAME $ARGUMENTS was asked for. All it does is run MindAttic.Orchestrator's CLI: do nothing else, and don't work out any answer yourself.

        If the arguments start with "login": that opens a browser sign-in, which has to run in the user's own terminal, so don't run it. Reply with only this line, for the user to type at the prompt:
        `! orchestrator org $ARGUMENTS`

        If the arguments start with "allow" or "disallow", or are "limit" with a member and a percent or --reset: letting a login past its weekly target or changing its cutoffs is the user's decision alone, so run it only when the user's own latest prompt asked for it, never on your own, for another agent, or to get a ticket worked.

        Otherwise (allow, disallow and limit changes included, once the user asked) run `orchestrator org $ARGUMENTS` (from any folder) and show what it prints exactly as printed, in one code block so the table's columns line up: no summary, nothing reformatted, left out or added. Then end your turn.
        """.Replace("/NAME", "/" + name);

    internal static string Script => $$"""
        #!/usr/bin/env python3
        # MindAttic.Orchestrator's pace gate (written by the orchestrator; edits are overwritten).
        # Holds each tool call for rl-status.json's pace_delay_seconds so agents slow down instead of
        # hitting the usage limit. Re-reads the file while waiting: a lifted hold ends at once.
        import json, os, sys, time
        from datetime import datetime
        from pathlib import Path

        {{CliPid}}

        {{ClaudeUsagePython}}

        {{StatusInboxPython}}

        STALE ={{(int)Budget.RateLimitStatusWriter.GateStale.TotalSeconds}}
        # MINDATTIC_MAX_HOLD shortens the longest hold so tests can run the held-then-refused paths in seconds.
        try:
            MAX_HOLD = float(os.environ.get("MINDATTIC_MAX_HOLD") or {{Tunables.MaxHoldSeconds}})
        except ValueError:
            MAX_HOLD = {{Tunables.MaxHoldSeconds}}

        def status():
            try:
                s = rl_status()
                if s.get("source") not in ("MindAttic.SideBar", "MindAttic.Orchestrator") or before_switch(s["timestamp"], True):
                    return {}
                at = datetime.fromisoformat(s["timestamp"].replace("Z", ""))
                return lapsed(s) if (datetime.utcnow() - at).total_seconds() <= STALE else {}
            except Exception:
                return {}

        def pace_seconds(s):
            # The status's pace_delay_seconds held to 0..MAX_HOLD: a half-deployed daemon's wild or non-numeric value can't
            # hold every tool call for hours (M.ORCH-T3561).
            try:
                v = float(s.get("pace_delay_seconds", 0))
                return min(max(v, 0.0), MAX_HOLD) if v == v else 0
            except Exception:
                return 0

        def weekly_why():
            # When the week's pace set the allowance (M.ORCH-T4545): its line and cutoff, as the daemon wrote them; "" otherwise.
            try:
                s = status()
                cutoff = s.get("weekly_cutoff_percent")
                if s.get("weekly_wind_down_percent") is not None:
                    return ("; it's the week's wind-down: this login's week is at " + str(round(float(s["weekly_wind_down_percent"]))) +
                            "%, just under its " + str(round(float(cutoff))) + "% weekly cutoff, so nothing new starts while the work in flight finishes")
                if s.get("weekly_pace_line_percent") is not None:
                    return ("; it's the week's pace: this login's week is at " + str(round(float(s["weekly_pace_used_percent"]))) + "%, above the " +
                            str(round(float(s["weekly_pace_line_percent"]))) + "% its line to its " + str(round(float(cutoff))) +
                            "% weekly cutoff at the reset is at now, so fewer subagents run until it's back under")
            except Exception:
                pass
            return ""

        def delay():
            # The pace's hold. While the daemon is stalled or down (its file stale), the last pace it wrote still holds
            # until the window it was worked out for resets (M.ORCH-T205: the daemon stalled for 4 minutes under heavy
            # load at 88% and every call ran unheld until 96%); past that reset nothing is known, so nothing is held.
            try:
                s = status()
                if s:
                    return pace_seconds(s)
                s = rl_status()
                if s.get("source") not in ("MindAttic.SideBar", "MindAttic.Orchestrator") or not s.get("window_reset") or before_switch(s.get("timestamp"), True):
                    return 0
                until = datetime.fromisoformat(str(s["window_reset"]).replace("Z", "+00:00")).timestamp()
                return pace_seconds(s) if time.time() < until else 0
            except Exception:
                return 0

        # Every hold of a second or more and every refusal at the stop goes to the pace ledger's event log (M.ORCH-T166),
        # so a window that went over can be traced to the calls around it.
        def gate_log(decision, held):
            try:
                # The judged stop percent when the daemon wrote one, so a refusal below the line shows what it was judged at
                # (M.ORCH-T2009: 96.0 logged for a refusal that was 98+ with the spend since and the in-flight lead).
                s = status()
                log_gate_event(datetime.utcnow().strftime("%Y-%m-%dT%H:%M:%SZ"), decision, round(held, 1), tool, s.get("stop_percent", s.get("percent_used")), account_tag())
            except Exception:
                pass

        try:
            # UTF-8 as Claude Code writes it, not the ANSI code page Python reads a pipe in on Windows (M.ORCH-T392).
            data = json.loads(sys.stdin.buffer.read().decode("utf-8", errors="replace"))
        except Exception:
            data = {}
        tool = data.get("tool_name")

        # A repo's window works only that repo (M.ORCH-T95): its own folder and worktrees, and its own tickets. Another
        # repo's files and tickets belong to that repo's window, /allocate, or the General (workspace-root) session.
        import fnmatch, os, re, sqlite3
        {{WorkspacePython}}
        {{EditClaimsPython}}
        {{ActivityPython}}

        # The activity feed (M.ORCH-T961): a Claude session's record shows this call as its tool before the call runs, held while
        # the pace, the stop, RAM or the subagent allowance holds it (once each way), and working again once it's let through. Only a
        # session the context gate already recorded as Claude's: the same script runs unnamed under Codex's, Gemini's and Kimi's
        # pre-tool hooks. One small read and one replace; any error writes nothing and never holds or refuses the call.
        ACTIVITY_HELD = [False]
        def activity_hold(on=True):
            if ACTIVITY_HELD[0] != on:
                ACTIVITY_HELD[0] = on
                activity_record("claude", data, "PreToolUse", state="held" if on else None, require="claude")
        activity_record("claude", data, "PreToolUse", require="claude")

        def ticket_repo(ticket_id):
            try:
                db = tickets_db()
                try:
                    row = db.execute("SELECT repo FROM tickets WHERE id = ? COLLATE NOCASE", (ticket_id,)).fetchone()
                finally:
                    db.close()
                return row[0] if row else None
            except Exception:
                return None

        def refuse(why):
            print(json.dumps(dict(hookSpecificOutput=dict(hookEventName="PreToolUse", permissionDecision="deny", permissionDecisionReason=why))))
            raise SystemExit(0)

        # M.ORCH-T3198: the git commands that sweep a shared checkout's uncommitted work (every agent's, not just the caller's).
        SHARED_TREE_LAND = ("Land with git fetch origin main, then orchestrator land-merge (it never resets the tree, and changes "
                            "nothing when an incoming change touches a file someone has dirty: wait a moment and retry); undo your "
                            "own edits file by file (git checkout HEAD -- <your path>).")
        # M.ORCH-T5766: a merge of a diverged branch that git refuses over uncommitted work runs reset --hard and re-applies a
        # stash, which can fail and leave the tree reverted. moved: the same command fetches or commits first, so whether the
        # branches have diverged by then can't be known here.
        def plain_merge_resets(where, sub, words, moved):
            if any(w in ("--abort", "--continue", "--quit", "--ff-only") for w in words):
                return False
            if sub == "pull" and any(w in ("-r", "--rebase") or w.startswith("--rebase=") for w in words):
                return False
            dirty = False
            try:
                import subprocess
                git = lambda *a: subprocess.run(["git", "-C", where, *a], capture_output=True, text=True, timeout=10,
                                                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
                dirty = bool(git("status", "--porcelain", "--untracked-files=no").stdout.strip())
                if not dirty:
                    return False
                if sub == "pull" or moved or "--no-ff" in words:
                    return True
                targets, skip = [], False
                for w in words:
                    if skip or w.startswith("-") or ">" in w:
                        skip = not skip and (w in ("-m", "-s", "-X", "-F", "--into-name") or w.endswith(">"))
                        continue
                    targets.append(w)
                targets = targets or ["@{u}"]
                # Only a target known to be in HEAD, or a single one HEAD can fast-forward to, is safe: a ref git can't resolve may have diverged.
                held = lambda x, y: git("merge-base", "--is-ancestor", x, y).returncode == 0
                return not (all(held(t, "HEAD") for t in targets) or (len(targets) == 1 and held("HEAD", targets[0])))
            except Exception:
                return dirty
        def shared_tree_refusal(command, cwd):
            # A heredoc's body is data, and a separator inside quotes (a commit message) doesn't start a command.
            c = re.sub(r"<<-?\s*([\"']?)(\w+)\1[^\n]*\n.*?\n\s*\2\s*(?=\n|$)", "", command, flags=re.S)
            c = re.sub(r"@([\"'])\s*\n.*?\n\1@", "", c, flags=re.S)
            c = re.sub(r"\"[^\"]*\"|'[^']*'", lambda m: re.sub(r"[;\n|&]", " ", m.group(0)), c)
            whole = re.compile(r"[\"']?(?:\.|\./|\.\\|\*|:/|:/\*|:\(top\)|:\(top\)\*|:/\.)[\"']?")
            truthy = lambda v: v is None or v.strip("\"'").lower() not in ("false", "no", "off", "0")
            moved = False
            for segment in re.split(r"[;\n|]|&&", c):
                m = re.match(r"\s*(?:&\s*)?['\"]?git(?:\.exe)?['\"]?((?:\s+(?:-C\s+(?:\"[^\"]*\"|'[^']*'|\S+)|-c\s+\S+|--?[\w-]+(?:=\S+)?))*)\s+([\w-]+)(.*)", segment, re.S)
                if not m:
                    continue
                opts, sub, rest = m.group(1), m.group(2).lower(), m.group(3)
                words = [w[1:-1] if len(w) > 1 and w[0] == w[-1] and w[0] in "\"'" else w for w in re.findall(r"\"[^\"]*\"|'[^']*'|\S+", rest)]
                # Only a workspace repo's own checkout is shared: the folder git -C names (from the cwd), or the cwd itself.
                where = cwd
                for d in re.findall(r"-C\s+(\"[^\"]*\"|'[^']*'|\S+)", opts):
                    d = d.strip("\"'")
                    where = os.path.join(where, d) if where and not re.match(r"^(?:[A-Za-z]:|[\\/])", d) else d
                if not where or not repo_of(where, worktrees=False):
                    continue
                why = None
                autostash = [v for v in re.findall(r"-c\s+['\"]?(?:merge|rebase)\.autostash(?:=([^\s'\"]*))?", opts, re.I)]
                if any(truthy(v or None) for v in autostash):
                    why = "-c merge.autoStash/rebase.autoStash stashes every agent's uncommitted edits around the merge"
                elif sub == "stash" and not (words and words[0].lower() in ("list", "show")):
                    why = "git stash takes every agent's uncommitted edits out of the shared tree, not just yours"
                elif sub in ("merge", "pull", "rebase") and any(w.lower() == "--autostash" for w in words):
                    why = f"git {sub} --autostash stashes every agent's uncommitted edits around it, and a failed or retried run leaves them in a dangling stash"
                elif sub == "config" and len(words) > 1 and re.fullmatch(r"(?:merge|rebase)\.autostash", words[-2], re.I) \
                        and not any(w in ("--get", "--get-all", "--get-regexp", "--unset", "--unset-all", "get", "unset") for w in words) \
                        and truthy(words[-1]):
                    # Setting it (git config [--global] merge.autoStash true): reading or unsetting it changes nothing.
                    why = "turning autostash on makes every merge stash the other agents' uncommitted edits"
                elif sub == "reset" and any(w.lower() == "--hard" for w in words):
                    why = "git reset --hard throws away every agent's uncommitted edits in the shared tree"
                elif sub == "checkout":
                    paths = words[words.index("--") + 1:] if "--" in words else [w for w in words if not w.startswith("-")]
                    if any(w in ("-f", "--force") for w in words):
                        why = "git checkout --force throws away every agent's uncommitted edits in the shared tree"
                    elif any(whole.fullmatch(p) for p in paths):
                        why = "git checkout on the whole tree throws away every agent's uncommitted edits, not just yours"
                elif sub == "restore":
                    staged_only = any(w in ("--staged", "-S") or re.fullmatch(r"-[A-Za-z]*S[A-Za-z]*", w) for w in words) \
                        and not any(w in ("--worktree", "-W") or re.fullmatch(r"-[A-Za-z]*W[A-Za-z]*", w) for w in words)
                    paths = words[words.index("--") + 1:] if "--" in words else [w for w in words if not w.startswith("-")]
                    if not staged_only and any(whole.fullmatch(p) for p in paths):
                        why = "git restore on the whole tree throws away every agent's uncommitted edits, not just yours"
                elif sub == "clean" and any(w == "--force" or re.fullmatch(r"-[A-Za-z]*f[A-Za-z]*", w) for w in words):
                    why = "git clean deletes every agent's new, not yet added files in the shared tree"
                elif sub in ("merge", "pull") and plain_merge_resets(where, sub, words, moved):
                    why = (f"git {sub} here, with uncommitted changes and branches that have (or may have) diverged, can reset --hard "
                           "the tree and lose them")
                moved = moved or sub in ("fetch", "commit")
                if why:
                    return (f"Refused in a checkout shared by agents ({repo_of(where, worktrees=False)}): {why}. Never stash, autostash, "
                            f"reset --hard, or check out or restore the whole tree here. " + SHARED_TREE_LAND)
            return None

        # The orchestrator's last-resort cool-off (M.ORCH-T786): a subagent it aborted to pull its login's 5-hour trend back under
        # the pace line has every tool call refused from here on, so it stops between calls (never mid-write or mid-commit, as a
        # call already running finishes) and its uncommitted work stays as it is. Its claim is already released
        # and its ticket put first in the queue by the orchestrator.
        if data.get("agent_id"):
            aborted = abort = None
            try:
                aborted = SUBAGENT_MARKS / "{{Scheduling.AgentAbort.DirName}}" / re.sub(r"[^A-Za-z0-9_.-]", "_", str(data["agent_id"]))
                abort = json.loads(aborted.read_text(encoding="utf-8")) if aborted.exists() else None
            except Exception:
                try:
                    abort = {} if aborted is not None and aborted.exists() else None  # a mark caught mid-write still aborts
                except Exception:
                    abort = None
            if abort is not None:
                ticket = (abort.get("ticket") if isinstance(abort, dict) else None) or "your ticket"
                why = (abort.get("why") if isinstance(abort, dict) else None) or "this login's 5-hour window is on course past its pace line"
                # What the abort is for: cooling a login off (M.ORCH-T786), or freeing RAM (M.ORCH-T1497).
                lead = (abort.get("lead") if isinstance(abort, dict) else None) or "to cool off this login"
                refuse(f"ABORTED by the orchestrator {lead}: {why}. Stop now: make no more tool calls (each one is refused) "
                       f"and end your turn with a short report saying you were aborted, what you finished, and what's left uncommitted. "
                       f"Don't commit, push, close or release anything: your uncommitted work is kept as it is, and "
                       f"the orchestrator already released {ticket}'s claim and put it first in the queue for the next round, so the "
                       f"CLI that started you shouldn't restart it now.")

        # /crossrepo and /allocate called through the Skill tool (M.ORCH-T435): the model starts them when the user asks in words
        # ("use crossrepo for X"), and the guard below refused every edit for want of the mark a typed command writes. They're
        # the user's choice, never the model's: recorded exactly as typed only when the user's latest prompt asked for it (the
        # context gate notes that), refused otherwise. Switching off is always safe, so it always goes through.
        {{MarksPython}}
        if tool == "Skill":
            called = str((data.get("tool_input") or {}).get("skill") or "").strip().lstrip("/").lower().split(":")[-1]
            if called in ("crossrepo", "allocate"):
                given = str((data.get("tool_input") or {}).get("args") or "").strip()
                off = bool(re.match(r"off\b", given, re.I)) or (called == "crossrepo" and not given)
                if not off and called not in (session_state(data.get("session_id")).get("asked") or []):
                    # The turn now ends asking you to type it: the context gate's Stop marks the CLI blocked on you (M.ORCH-T790).
                    try:
                        sid = re.sub(r"[^A-Za-z0-9_.-]", "_", str(data.get("session_id") or ""))
                        if sid:
                            marked = dict(session_state(sid), needs_typed="/" + called)
                            write_exported_mark(sid, SESSION_MARKS / (sid + ".state.json"), marked, table="session_states", key="session_id")
                    except Exception:
                        pass
                    refuse(f"/{called} is the user's to switch on, never yours: their latest prompt didn't ask for it, so nothing was "
                           f"recorded. Ask the user to type " + ("/crossrepo <repos>" if called == "crossrepo" else "/allocate") + " themselves.")
                pid = os.environ.get("MINDATTIC_CLI_PID") or cli_pid()
                why = set_allocate(pid, given, data.get("cwd") or "") if called == "allocate" else set_crossrepo(pid, given)
                if why:
                    refuse(why)
                if called == "allocate" and ALLOCATE_NOTE[0]:
                    # -target (M.ORCH-T599): the model's reply names the CLIs it changed; and says when allocation is paused
                    # globally, so switching it on here hands out nothing yet (M.ORCH-T1491).
                    told = dict(hookEventName="PreToolUse", additionalContext=ALLOCATE_NOTE[0])
                    print(json.dumps(dict(hookSpecificOutput=told)))
                raise SystemExit(0)

        # The one exception is explicit, per CLI and until it closes: /crossrepo <A,B|all> (the context gate writes the mark).
        unread = []  # the marks that couldn't be read, so a refusal says that instead of that nothing was granted (M.ORCH-T5576)
        def allowed_here():
            # /crossrepo's repos, and the repos /allocate is working in this CLI ("*" for all): its subagents edit and close there.
            pid = os.environ.get("MINDATTIC_CLI_PID") or cli_pid()
            found = set()
            until = time.monotonic() + {{Tunables.GrantReadSeconds}}
            for kind in ("crossrepo", "allocate"):
                try:
                    mark, known = cli_mark_sure(kind, pid, until)
                    if not known:
                        # An unread /crossrepo may name fewer repos than /allocate does, so nothing is excepted on a guess.
                        unread.append("/" + kind)
                        return set()
                    found |= {r.strip().lower() for r in (mark or "").split(",") if r.strip()}
                except Exception:
                    pass
                # M.ORCH-T1258: the /crossrepo list bounds the work. /allocate -repo=Unity.* widened it to every Unity repo, so
                # when /crossrepo named repos, only those are excepted; /allocate's own list adds nothing beyond them.
                if kind == "crossrepo" and found:
                    return {"all" if r == "*" else r for r in found}
            # The one other repo orchestrator next handed this CLI tickets from while its own was dry (M.ORCH-T5655), while /allocate
            # is on here or winds down (its last subagents still land there).
            try:
                if found or cli_mark("noallocate", pid) == "wind":
                    mark, known = cli_mark_sure("switch", pid, until)
                    if not known:
                        unread.append("/allocate")
                    elif (mark or "").strip():
                        found.add(mark.strip().lower())
            except Exception:
                pass
            return {"all" if r == "*" else r for r in found}

        here = repo_of(data.get("cwd") or "")
        if here:
            args = data.get("tool_input") or {}
            excepted = None
            def other(r):
                global excepted
                if not r or same_repo(r, here):
                    return False
                if excepted is None:
                    excepted = allowed_here()
                if "all" in excepted:
                    return False
                # A name may be a wildcard (/allocate -repo=GTFO.*): every repo it matches is excepted, by either
                # name it's known by (a rename doesn't drop it from what was already named, M.ORCH-T565).
                names = {r.lower(), canonical_repo(r).lower()}
                if any(fnmatch.fnmatchcase(n, p) for n in names for p in excepted):
                    return False
                if unread:
                    refuse(f"This window is for {here}, and the orchestrator's database didn't answer, so whether {unread[0]} here covers "
                           f"{r} couldn't be read. Nothing was switched off: a {unread[0]} the user typed in this CLI still stands. Make "
                           "this same call again in a moment.")
                return True
            if tool in ("Edit", "Write", "MultiEdit", "NotebookEdit"):
                target = args.get("file_path") or args.get("notebook_path") or ""
                if other(repo_of(target)):
                    refuse(f"This window is for {here}; {target} belongs to {repo_of(target)}. Work {repo_of(target)} in its own window "
                           f"(or /allocate, or the General session), or file a ticket for it: tickets ticket new --repo {repo_of(target)} ...")
            if tool in ("Bash", "PowerShell"):
                command = str(args.get("command") or "")
                # Only a segment that IS a ticket command (tickets, or the legacy workflow shim) counts: the words inside a message or a string don't.
                for segment in re.split(r"[;\n|]|&&", command):
                    # Any case, as Windows runs it and the ticket lookup matches it (M.ORCH-T468).
                    called = re.match(r"\s*(?:&\s*)?['\"]?(?:tickets|workflow)(?:\.exe)?['\"]?\s+ticket\s+(close|correct)\b\s*(.*)", segment, re.I)
                    if not called:
                        continue  # filing a new ticket in another repo is how work is handed to it, so `new` is never refused
                    action = called.group(2)
                    named = re.search(r"--repo[\s=]+['\"]?([^\s'\"]+)", action)
                    owners = [named.group(1)] if named else []
                    # The ticket a close/correct acts on is its first argument; IDs in --summary or --ref are just text.
                    first = re.match(r"['\"]?((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)\b", action.strip(), re.I)
                    owners += [ticket_repo(first.group(1))] if first else []
                    for owner in owners:
                        if other(owner):
                            refuse(f"This window is for {here}; that ticket belongs to {owner}. Only {here}'s tickets are worked here: "
                                   f"leave {owner}'s to its own window, /allocate or the General session.")
                # Only a write that `git -C` itself runs in the other repo: reading it is fine, and a word in a message, a file
                # name or this repo's own git on the same line isn't that repo's change.
                for segment in re.split(r"[;\n|]|&&", command):
                    for target in re.findall(r"\bgit\s+-C\s+['\"]?([^'\"\s]+)['\"]?(?:\s+-c\s+\S+|\s+--[\w-]+(?:=\S+)?)*\s+"
                                         r"(?:commit|push|pull|add|rm|mv|reset|restore|checkout|switch|merge|rebase|cherry-pick|revert|am|apply|clean|tag|branch|worktree|stash(?!\s+(?:list|show)\b))\b", segment):
                        if other(repo_of(target)):
                            refuse(f"This window is for {here}; git changes in {repo_of(target)} belong to that repo's window.")

        # Every repo lands on main (the master repos were renamed 2026-10-16): a push to master would only recreate a stray
        # branch on GitHub that triggers nothing (found live: an agent told to push main to a master repo made a stray main).
        if tool in ("Bash", "PowerShell"):
            for segment in re.split(r"[;\n|]|&&", str((data.get("tool_input") or {}).get("command") or "")):
                # push as git's own subcommand (after its global options), never the word inside a commit message
                if re.match(r"\s*(?:&\s*)?['\"]?git(?:\.exe)?['\"]?(?:\s+(?:-C\s+(?:\"[^\"]*\"|'[^']*'|\S+)|-c\s+\S+|--?[\w-]+(?:=\S+)?))*\s+push\b", segment) and re.search(r"(?:\s|:|\+|refs/heads/|['\"])master(?![\w./-])", segment) and not re.search(r"--delete\b", segment):
                    refuse("Every MindAttic repo's main line is main now (renamed from master 2026-10-16); pushing master would "
                           "recreate a stray branch. Push main instead: git push origin HEAD:main.")

        # A repo's own checkout is shared by every agent working it, so its uncommitted edits are theirs too (M.ORCH-T3198: a
        # retried landing merge run with autostash left five dangling 'WIP on main' stashes and every other agent's uncommitted
        # edits vanished with no error). Whatever stashes, autostashes, or throws the whole tree's changes away is refused there;
        # /allocate's worktrees and folders outside the workspace aren't shared, so they're left alone.
        if tool in ("Bash", "PowerShell"):
            refusal = shared_tree_refusal(str((data.get("tool_input") or {}).get("command") or ""), data.get("cwd") or "")
            if refusal:
                refuse(refusal)

        # Advisory edit claims (M.ORCH-T1193): with EditClaims "Block", a subagent's edit of a file another live agent has claimed
        # in a shared checkout is refused, naming the holder. Warn (the default) and Off refuse nothing here; the context gate warns.
        if tool in EDIT_TOOLS:
            claimed = edit_claim_refusal(data)
            if claimed:
                refuse(claimed)

        # A search of a whole drive never finishes in time and, orphaned when its agent stops, leaks handles until
        # Windows can't draw (found live: two `find /` held 660k handles and froze the desktop). Refuse it up front.
        import re
        cmd = str((data.get("tool_input") or {}).get("command") or "")
        ROOT_SEARCH = (r"(?:^|[;&|(\n])\s*(?:\"[^\"]*[\\/]|'[^']*[\\/]|[^\s\"';&|]*[\\/])?(find|fd|rg|grep|ls|dir|Get-ChildItem|gci|where)(?:\.exe)?[\"']?"
                       r"(?=\s)[^|;&\n]*?\s[\"']?(/|/[a-zA-Z]|[A-Za-z]:[\\/]?|~|\$HOME|\$env:USERPROFILE)[\"']?(?=\s|$|[;&|)])")
        # A heredoc's or here-string's body is data (a script, a file's text), not commands: `open(DIR / x)` in a Python
        # heredoc read as `dir /` (M.ORCH-T168). Each line of what's left starts a command, so `cd x` then `find /` is caught.
        def commands_only(c):
            c = re.sub(r"<<-?\s*([\"']?)(\w+)\1[^\n]*\n.*?\n\s*\2\s*(?=\n|$)", "", c, flags=re.S)
            c = re.sub(r"@([\"'])\s*\n.*?\n\1@", "", c, flags=re.S)
            # What cmd /c or powershell -c runs is a command too: `cmd /c dir C:\ /s` walks the drive all the same (M.ORCH-T362).
            return re.sub(r"\b(?:cmd(?:\.exe)?\s+/[ck]|(?:powershell|pwsh)(?:\.exe)?(?:\s+-(?!c\b|command\b)\w+(?:\s+(?!-)\S+)?)*\s+-c(?:ommand)?)\s+[\"']?",
                          "\n", c, flags=re.I)
        def arguments(segment):
            return [t[1:-1] if len(t) > 1 and t[0] == t[-1] and t[0] in "\"'" else t for t in re.findall(r"\"[^\"]*\"|'[^']*'|\S+", segment)][1:]
        def root_search(c, powershell):
            c = commands_only(c)
            # Each command naming a root is judged on its own: `ls && find / ...` is a search, `find . ; ls /` isn't.
            for m in re.finditer(ROOT_SEARCH, c, re.I):
                name = m.group(1).lower()
                segment = re.split(r"[;&|\n]", c[m.start(1):], maxsplit=1)[0]
                if name == "where":
                    # where /r <dir> walks <dir>: only a root after /r is a whole-drive search (M.ORCH-T362).
                    if re.search(r"\s/r\s+[\"']?(?:[A-Za-z]:[\\/]?|/|~)[\"']?(?=\s|$)", segment, re.I):
                        return True
                    continue
                # Only a path argument naming a root counts, never a switch or a search pattern (M.ORCH-T364): in PowerShell
                # find is find.exe (/i is its case switch, and it reads only the files it's given), cmd's dir takes /s and
                # /b, and grep's, rg's and fd's first argument is what they look for.
                if powershell and name == "find":
                    continue
                args = arguments(segment)
                paths = [a for a in args if not a.startswith("-") and not (name == "dir" and re.fullmatch(r"/[A-Za-z?]", a))]
                if name in ("grep", "rg", "fd") and not any(a in ("-e", "-f", "--regexp", "--file") or a.startswith(("--regexp=", "--file=")) for a in args):
                    paths = paths[1:]
                unix = not powershell and name in ("find", "fd", "rg", "grep", "ls")
                def is_root(a):
                    return bool(re.fullmatch(r"/|[A-Za-z]:[\\/]?|~|\$HOME|\$env:USERPROFILE", a, re.I) or (unix and re.fullmatch(r"/[A-Za-z]", a)))
                # `dir /s C:\x.exe` looks for x.exe in every folder of the drive.
                def drive_pattern(a):
                    return name == "dir" and bool(re.fullmatch(r"[A-Za-z]:[\\/][^\\/]*[.*?][^\\/]*", a))
                if not any(is_root(a) or drive_pattern(a) for a in paths):
                    continue
                if name not in ("ls", "dir", "get-childitem", "gci"):
                    return True
                # Listing a root is harmless; only a recursive listing walks the whole drive. PowerShell's parameters ignore
                # case (-recurse, -r), but bash's `ls -r` only reverses the order.
                if powershell or name in ("get-childitem", "gci"):
                    if re.search(r"\s-r(?:e(?:c(?:u(?:r(?:s(?:e)?)?)?)?)?)?\b|\s/s\b", segment, re.I):
                        return True
                elif re.search(r"(\s-\w*R\w*\b|\s/s\b)", segment):
                    return True
            return False
        if tool in ("Bash", "PowerShell") and root_search(cmd, tool == "PowerShell"):
            print(json.dumps(dict(hookSpecificOutput=dict(hookEventName="PreToolUse", permissionDecision="deny",
                permissionDecisionReason="Searching a whole drive or the filesystem root is blocked: it never finishes and leaks handles until "
                "Windows freezes. Search the specific folder instead (a repo under D:\\Projects\\MindAttic, or a known install folder), "
                "or use the Glob/Grep tools with a path."))))
            raise SystemExit(0)

        {{HeavyGate.Python}}
        # Checked here, ahead of every exit below (an exempt turn, /pacing off, a CLI billed elsewhere): one heavy process per
        # machine whoever asks. A call refused further down leaves its lease to lapse: no process is found for it.
        heavy_refusal_note = heavy_gate(data)
        if heavy_refusal_note:
            refuse(heavy_refusal_note)

        # Under Codex (its hook runs this with "codex") the call answers to Codex's own limits alone (M.ORCH-T5624), never to
        # Claude's status, meter, latch or subagent allowance below: those are another provider's windows. It's held while
        # Codex's 5-hour or weekly percent, as the daemon last published it, is at ProviderCapPercent and that window hasn't
        # reset, then refused if the hold runs out first. Fails open: no row, an old one, or one that can't be read holds
        # nothing. Nothing goes to the gate log, which is the Claude login's pace ledger.
        def codex_limit():
            # (window name, used percent, cap, reset time) of the capped window that resets last, or None.
            try:
                rows = orch_rows("SELECT value FROM state WHERE name = ?", ("{{Budget.ProviderLimitsState.StateName}}",), timeout=1, path=ORCH_LOCAL_DB)
                s = json.loads(rows[0][0])
                when = lambda v: datetime.fromisoformat(str(v).replace("Z", "+00:00")).timestamp()
                cap = float(s["cap_percent"])
                if cap <= 0 or time.time() - when(s["timestamp"]) > STALE:
                    return None
                names = {"5h": "5-hour", "week": "weekly"}
                capped = [(names[w["window"]], float(w["used_percent"]), cap, when(w["resets"]))
                          for w in s["providers"].get("codex") or [] if w.get("window") in names]
                return max((c for c in capped if c[1] >= cap and c[3] > time.time()), key=lambda c: c[3], default=None)
            except Exception:
                return None
        if sys.argv[1:2] == ["codex"]:
            began = time.monotonic()
            limit = codex_limit()
            while limit and time.monotonic() - began < MAX_HOLD:
                time.sleep(max(0.1, min(5, limit[3] - time.time(), MAX_HOLD - (time.monotonic() - began))))
                limit = codex_limit()
            if limit:
                refuse(f"Codex is at {limit[1]:.0f}% of its own {limit[0]} limit (cap {limit[2]:g}%), so tool calls are held until it resets at "
                       + datetime.fromtimestamp(limit[3]).strftime("%Y-%m-%d %H:%M") + ". End your turn now with one short line saying where "
                       "you stopped; your uncommitted work stays where it is.")
            raise SystemExit(0)

        # The quicksave of a CLI /allocate off is winding down always goes through, at the window's stop too: winding down is often
        # for the account that's run out, and the CLI's work would be lost to the switch (M.ORCH-T572).
        if tool in ("Bash", "PowerShell") and QUICKSAVE.search(cmd) and winding_down(os.environ.get("MINDATTIC_CLI_PID") or cli_pid()):
            gate_log("exempt", 0)
            raise SystemExit(0)

        # A CLI billed to an API key, a gateway or a cloud provider spends none of the subscription's windows: no stop, latch,
        # pace hold or subagent allowance is its to obey. Only money stops one (M.ORCH-T955): a CLI on the API key person's own
        # login is refused, as a Claude login is at its stop, once the key's starting credit is spent.
        if session_auth(data.get("cwd")) != "{{Sessions.ContextCycler.SubscriptionAuth}}":
            spent = api_credit_stop()
            if spent:
                refuse(api_credit_note(spent))
            raise SystemExit(0)

        # Never past the limit, whatever else is set (/pacing off included): at the window's target a call is held as long
        # as a hook may wait, in case the reset or a lower count lifts it, then refused rather than let through.
        start = time.monotonic()
        slot = None  # the subagent slot this call holds: its subagent_slots row id, or its file (M.ORCH-T527)
        def touch_slot():
            # Still held, not abandoned: other gates drop a slot past its life.
            try:
                if isinstance(slot, int):
                    slot_sql(None, "UPDATE subagent_slots SET touched_at = ? WHERE id = ?", (time.time(), slot))
                elif slot is not None:
                    os.utime(slot)
            except Exception:
                pass
        def release():
            # A subagent slot whose call never runs is given back at once, not left to expire.
            try:
                if isinstance(slot, int):
                    slot_sql(None, "DELETE FROM subagent_slots WHERE id = ?", (slot,))
                elif slot is not None:
                    slot.unlink()
            except Exception:
                pass
        # The memory guard (M.ORCH-T1494/T1495): out of RAM the pagefile grows until the disk is full and only a hard restart
        # recovers. Free RAM is read live here, so a stale or dead daemon can't hide a fall; the daemon's own level (it steps
        # down only once clear of the line for a minute) counts too while its status is fresh. Never latched: it lifts as RAM
        # comes back. /pacing off and exempt commands don't skip it.
        MEMORY_LEVELS = ("ok", "tight", "critical", "emergency")
        def free_ram_gb():
            fake = os.environ.get("MINDATTIC_FAKE_FREE_RAM_GB")
            if fake:
                try:
                    return float(fake)
                except ValueError:
                    pass
            try:
                # MemoryGuard.SimulatePath stands in for a while, for trying the guard out; it lapses by itself.
                sim = Path(os.environ.get("LOCALAPPDATA") or "") / "MindAttic" / "{{Platform.SideBarNames.EngineShort}}" / "memory-simulate.txt"
                if time.time() - sim.stat().st_mtime < {{(int)Activity.MemoryGuard.SimulateFor.TotalSeconds}}:
                    return float(sim.read_text().strip())
            except Exception:
                pass
            try:
                import ctypes
                class MEMORYSTATUSEX(ctypes.Structure):
                    _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong)] + [(n, ctypes.c_ulonglong) for n in (
                        "ullTotalPhys", "ullAvailPhys", "ullTotalPageFile", "ullAvailPageFile", "ullTotalVirtual", "ullAvailVirtual", "ullAvailExtendedVirtual")]
                m = MEMORYSTATUSEX()
                m.dwLength = ctypes.sizeof(MEMORYSTATUSEX)
                if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m)):
                    return m.ullAvailPhys / 1073741824.0
            except Exception:
                pass
            return None
        def total_ram_gb():
            # Installed RAM, what reserve_percent is a percent of (M.ORCH-T5722); None while free RAM is faked or simulated (tests set
            # MINDATTIC_FAKE_TOTAL_RAM_GB) or unreadable, and then the reserve holds nothing, as in the daemon.
            fake = os.environ.get("MINDATTIC_FAKE_TOTAL_RAM_GB")
            if fake:
                try:
                    return float(fake)
                except ValueError:
                    pass
            if ram_load_percent() is None:
                return None
            try:
                import ctypes
                class MEMORYSTATUSEX(ctypes.Structure):
                    _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong)] + [(n, ctypes.c_ulonglong) for n in (
                        "ullTotalPhys", "ullAvailPhys", "ullTotalPageFile", "ullAvailPageFile", "ullTotalVirtual", "ullAvailVirtual", "ullAvailExtendedVirtual")]
                m = MEMORYSTATUSEX()
                m.dwLength = ctypes.sizeof(MEMORYSTATUSEX)
                if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m)):
                    return m.ullTotalPhys / 1073741824.0
            except Exception:
                pass
            return None
        def ram_load_percent():
            # Physical RAM in use, as Windows reports it; None when faked or unreadable (the guard then stays awake).
            if os.environ.get("MINDATTIC_FAKE_FREE_RAM_GB"):
                return None
            try:
                sim = Path(os.environ.get("LOCALAPPDATA") or "") / "MindAttic" / "{{Platform.SideBarNames.EngineShort}}" / "memory-simulate.txt"
                if time.time() - sim.stat().st_mtime < {{(int)Activity.MemoryGuard.SimulateFor.TotalSeconds}}:
                    return None
            except Exception:
                pass
            try:
                import ctypes
                class MEMORYSTATUSEX(ctypes.Structure):
                    _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong)] + [(n, ctypes.c_ulonglong) for n in (
                        "ullTotalPhys", "ullAvailPhys", "ullTotalPageFile", "ullAvailPageFile", "ullTotalVirtual", "ullAvailVirtual", "ullAvailExtendedVirtual")]
                m = MEMORYSTATUSEX()
                m.dwLength = ctypes.sizeof(MEMORYSTATUSEX)
                if ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(m)):
                    return float(m.dwMemoryLoad)
            except Exception:
                pass
            return None
        def perf_now():
            # (commit charge as a percent of the commit limit, the machine's kernel handles), read live in one GetPerformanceInfo
            # call as the daemon's NodeAdmission reads them (M.ORCH-T3157); each None when unknown. MINDATTIC_FAKE_COMMIT_PERCENT
            # and MINDATTIC_FAKE_HANDLES stand in for tests; a fresh memory-simulate file leaves both unknown, as the daemon does.
            def fake(name, cast):
                try:
                    v = os.environ.get(name)
                    return cast(float(v)) if v else None
                except ValueError:
                    return None
            commit, handles = fake("MINDATTIC_FAKE_COMMIT_PERCENT", float), fake("MINDATTIC_FAKE_HANDLES", int)
            if commit is not None and handles is not None:
                return commit, handles or None
            try:
                sim = Path(os.environ.get("LOCALAPPDATA") or "") / "MindAttic" / "{{Platform.SideBarNames.EngineShort}}" / "memory-simulate.txt"
                if time.time() - sim.stat().st_mtime < {{(int)Activity.MemoryGuard.SimulateFor.TotalSeconds}}:
                    return commit, handles or None
            except Exception:
                pass
            try:
                import ctypes
                class PERFORMANCE_INFORMATION(ctypes.Structure):
                    _fields_ = [("cb", ctypes.c_ulong)] + [(n, ctypes.c_size_t) for n in (
                        "CommitTotal", "CommitLimit", "CommitPeak", "PhysicalTotal", "PhysicalAvailable", "SystemCache",
                        "KernelTotal", "KernelPaged", "KernelNonpaged", "PageSize")] + [(n, ctypes.c_ulong) for n in ("HandleCount", "ProcessCount", "ThreadCount")]
                p = PERFORMANCE_INFORMATION()
                p.cb = ctypes.sizeof(PERFORMANCE_INFORMATION)
                try:
                    read = ctypes.windll.kernel32.K32GetPerformanceInfo
                except AttributeError:
                    read = ctypes.windll.psapi.GetPerformanceInfo
                if read(ctypes.byref(p), p.cb):
                    if commit is None and p.CommitLimit > 0:
                        commit = 100.0 * p.CommitTotal / p.CommitLimit
                    if handles is None:
                        handles = int(p.HandleCount)
            except Exception:
                pass
            return commit, handles or None
        def memory_now(s):
            # (level, free GB or None, the lines, what the live reading crossed) now: the worse of the daemon's level and the live
            # reading's. A fresh status without the guard's lines is a daemon with the guard off (or from before it): nothing is
            # held for memory then. Free RAM is judged only past the start line of RAM in use, but commit charge and kernel
            # handles always (M.ORCH-T3157, as the daemon's NodeAdmission does since M.ORCH-T3155): on 12-04 commit ran out while
            # the guard sat dormant. The fixed-pagefile commit lines count only while the daemon says the commit counts.
            if s and not isinstance(s.get("memory_lines"), dict):
                return "ok", None, None, []
            lines = dict(tight_gb={{MemoryDefault(s => s.MemoryTightGb)}}, critical_gb={{MemoryDefault(s => s.MemoryCriticalGb)}},
                         emergency_gb={{MemoryDefault(s => s.MemoryEmergencyGb)}}, per_subagent_gb={{MemoryDefault(s => s.MemoryPerSubagentGb)}},
                         start_percent={{MemoryDefault(s => s.MemoryGuardStartPercent)}}, reserve_percent={{MemoryDefault(s => s.MemoryReservePercent)}},
                         commit_tight_percent={{MemoryDefault(s => s.AdmissionCommitTightPercent)}},
                         commit_critical_percent={{MemoryDefault(s => s.AdmissionCommitCriticalPercent)}},
                         commit_emergency_percent={{MemoryDefault(s => s.AdmissionCommitEmergencyPercent)}},
                         handles_tight={{MemoryDefault(s => s.AdmissionHandleTightCount)}}, handles_critical={{MemoryDefault(s => s.AdmissionHandleCriticalCount)}},
                         handles_emergency={{MemoryDefault(s => s.AdmissionHandleEmergencyCount)}},
                         fixed_commit_tight_percent={{MemoryDefault(s => s.MemoryTightCommitPercent)}},
                         fixed_commit_critical_percent={{MemoryDefault(s => s.MemoryCriticalCommitPercent)}},
                         fixed_commit_emergency_percent={{MemoryDefault(s => s.MemoryEmergencyCommitPercent)}}, commit_counted=0.0)
            if s:
                try:
                    lines.update({str(k): float(v) for k, v in s["memory_lines"].items()})
                except Exception:
                    pass
            def past(value, tight, critical, emergency):
                # The worst line value is at or past, and that line.
                for level, line in (("emergency", emergency), ("critical", critical), ("tight", tight)):
                    if value >= line:
                        return level, line
                return "ok", tight
            free = free_ram_gb()
            # Dormant under the start line of RAM in use (M.ORCH-T1591): full speed until near the edge.
            load = ram_load_percent()
            awake = not (load is not None and load < lines.get("start_percent", 0))
            # The reserve is judged always (M.ORCH-T5722): under reserve_percent of all RAM free, no new work starts. hold_gb is the
            # free-RAM line in force for new work.
            total = total_ram_gb()
            reserve = total * lines["reserve_percent"] / 100.0 if total else 0.0
            lines["hold_gb"] = max(reserve, lines["tight_gb"] if awake else 0.0)
            reserve_held = free is not None and free < reserve
            if not awake and reserve <= 0:
                free = None
            judged_free = free if awake else None
            live = ("ok" if judged_free is None else "emergency" if free < lines["emergency_gb"] else "critical" if free < lines["critical_gb"]
                    else "tight" if free < lines["tight_gb"] else "ok")
            if reserve_held and live == "ok":
                live = "tight"
            crossed = []
            if live != "ok":
                crossed.append(format(free, ".1f") + " GB RAM free")
            commit, handles = perf_now()
            judged = []
            if commit is not None:
                judged.append(("commit", commit, lines["commit_tight_percent"], lines["commit_critical_percent"], lines["commit_emergency_percent"]))
                if awake and lines.get("commit_counted"):
                    judged.append(("commit", commit, lines["fixed_commit_tight_percent"], lines["fixed_commit_critical_percent"], lines["fixed_commit_emergency_percent"]))
            if handles is not None:
                judged.append(("handles", handles, lines["handles_tight"], lines["handles_critical"], lines["handles_emergency"]))
            for what, value, tight, critical, emergency in judged:
                level, line = past(value, tight, critical, emergency)
                if level == "ok":
                    continue
                live = max(live, level, key=MEMORY_LEVELS.index)
                text = ("commit charge " + format(value, ".0f") + "%, past the " + format(line, "g") + "% line" if what == "commit"
                        else format(int(value), ",") + " handles, past the " + format(int(line), ",") + " line")
                if text not in crossed:
                    crossed.append(text)
            daemon = s.get("memory_level") if s and s.get("memory_level") in MEMORY_LEVELS else "ok"
            if daemon == "emergency" and live == "ok":
                daemon = "tight"  # a half-deployed daemon's emergency alone can't refuse every tool call: the live reading must agree
            return max(live, daemon, key=MEMORY_LEVELS.index), free, lines, crossed
        def free_text(free):
            return (format(free, ".1f") + " GB RAM free") if free is not None else "RAM low"
        def short_text(free, crossed):
            # What the memory guard holds for, in a few words: free RAM as before, or what commit or handles crossed.
            if crossed and any(not c.endswith("GB RAM free") for c in crossed):
                return "memory is short (" + "; ".join(crossed) + ")"
            return "RAM is low (" + free_text(free) + ")"
        def memory_stop_note(s):
            level, free, _, crossed = memory_now(s)
            if level != "emergency":
                return None
            what = ("Memory emergency (" + "; ".join(crossed) + ")" if crossed and any(not c.endswith("GB RAM free") for c in crossed)
                    else "RAM emergency (" + free_text(free) + ")")
            return (what + ": tool calls are refused until memory recovers, so the machine doesn't page "
                    "itself to a full disk. End your turn now with one short line saying where you stopped; your uncommitted work stays where it is.")

        # The disk floor (M.ORCH-T1679/T1692): under it no new subagent starts, as at the memory guard's tight level. Free disk is
        # read live here against the daemon's lines, so a stale or dead daemon can't hide a drive filling; the daemon's own hold
        # (it runs a self-cleanup first and lifts only once clear of the floor by its margin) counts too while its status is
        # fresh. A fresh status without the lines is a floor that's off. Fails open: a drive that can't be read holds nothing.
        def disk_held(s):
            try:
                if s and not isinstance(s.get("disk_lines"), dict):
                    return None
                floor = {{MemoryDefault(s => s.DiskHoldGb)}}
                roots = [(os.environ.get("SystemDrive") or "C:") + "\\"]
                daemon_hold = None
                if s:
                    floor = float(s["disk_lines"].get("floor_gb", floor))
                    daemon_hold = str(s["disk_hold"]) if s.get("disk_hold") else None
                    if isinstance(s.get("disk_roots"), list) and s["disk_roots"]:
                        roots = [str(r) for r in s["disk_roots"]]
                if floor <= 0:
                    return None
                fake = os.environ.get("MINDATTIC_FAKE_FREE_DISK_GB")
                free = []
                if fake:
                    free.append((roots[0], float(fake)))
                else:
                    import shutil
                    for r in roots:
                        try:
                            free.append((r, shutil.disk_usage(r).free / 1073741824.0))
                        except Exception:
                            pass
                if not free:
                    return None
                root, gb = min(free, key=lambda f: f[1])
                if daemon_hold:
                    # The daemon's hold counts only while the live reading is near its floor (its resume margin), so a
                    # half-deployed daemon's hold can't freeze every CLI on a drive with room.
                    return daemon_hold if gb < floor * 2 else None
                if gb >= floor:
                    return None
                return "disk is nearly full (" + root + " has " + format(gb, ".1f") + " GB free, under the " + format(floor, "g") + " GB floor)"
            except Exception:
                return None

        def subagent_allowance(s):
            # The status's subagent allowance, a whole number from 0; None (no limit) when it isn't one. An allowance of 0 holds
            # every new subagent, so it counts only while a live check agrees (a stop, Claude's own report at the line, memory
            # or disk held, or the status's cool-off), never on a half-deployed daemon's say-so alone (M.ORCH-T3561).
            try:
                v = s.get("subagent_allowance")
                if v is None or isinstance(v, bool) or not isinstance(v, (int, float)) or v != v or v < 0:
                    return None
                if v >= 1:
                    return v
                if (s.get("stop") or s.get("cool_off_percent") is not None or claude_stop() is not None
                        or memory_now(s)[0] != "ok" or disk_held(s)):
                    return v
                return None
            except Exception:
                return None

        # The orchestrator's stop, or Claude's own percent at the line: a dead daemon can't switch the stop off (M.ORCH-T167),
        # and neither a stalled one nor an idle session's lower report lifts a stop already seen (latched, M.ORCH-T196).
        # Or a RAM emergency, live and unlatched.
        def stop_note():
            s = status()
            note = orchestrator_stop(s)
            if note:
                return note
            own = claude_stop()
            return claude_stop_note(own, running=bool(s)) if own else memory_stop_note(s)
        def hold_at_stop():
            # Checked before every other hold and through each of them, so a call held for the pace delay or a subagent slot
            # when the stop comes on is held on and refused, never let through once its wait ends (M.ORCH-T196: in the
            # minutes after the 99% stop, calls already held each went through when their own wait ran out).
            if stop_note() is None:
                return
            while time.monotonic() - start < MAX_HOLD and stop_note() is not None:
                touch_slot()  # still held: other gates drop a slot past its life, and the call would go through uncounted
                activity_hold()
                time.sleep(5)
            note = stop_note()
            if note is not None:
                release()
                gate_log("refused", time.monotonic() - start)
                refuse(note)
        hold_at_stop()

        # No new subagent for a login at or past NoNewSubagentsPastPercent of its 5-hour window or its week (M.ORCH-T5030): a hard
        # guard like the memory guard, so exempt turns and pacing off included; an Ultra login (no 5-hour window) counts its week
        # alone. Claude's own reading for this login, in its window; subagents already running go on.
        if tool in ("Agent", "Task"):
            def subagent_ceiling():
                try:
                    v = orch_settings().get("NoNewSubagentsPastPercent")
                    if isinstance(v, (int, float)) and not isinstance(v, bool) and 1 <= v <= 100:
                        return float(v)
                except Exception:
                    pass
                return {{Settings.OrchestratorSettings.DefaultNoNewSubagentsPastPercent}}.0
            def past_ceiling(line):
                # (used, window name) for the first window at or past line, or None.
                try:
                    usage = claude_usage()
                    if not owns(usage) or (not usage.get("account") and before_switch(usage.get("at"))):
                        return None
                    limits = usage.get("rate_limits") or {}
                    windows = [("seven_day", "weekly")]
                    if has_five_hour_window() and not no_five_hour_window():
                        windows.insert(0, ("five_hour", "5-hour"))
                    for key, name in windows:
                        w = limits.get(key)
                        if not isinstance(w, dict):
                            continue
                        used, resets = float(w["used_percentage"]), float(w["resets_at"])
                        if used >= line and resets > time.time():
                            return used, name
                except Exception:
                    pass
                return None
            ceiling = subagent_ceiling()
            past = past_ceiling(ceiling)
            if past is not None:
                try:
                    oauth = (billing_config() or {}).get("oauthAccount")
                    who = (oauth.get("emailAddress") if isinstance(oauth, dict) else None) or (PROFILE_DIR.name if PROFILE_DIR else "this login")
                except Exception:
                    who = "this login"
                gate_log("refused", 0)
                refuse("No new subagent: " + str(who) + " has used " + format(past[0], ".0f") + "% of its " + past[1] + " window, at or past the "
                       + format(ceiling, "g") + "% set in \"No new subagents past (%)\" (NoNewSubagentsPastPercent). Subagents already running go on. "
                       "Don't start it: do this work yourself in this turn, or end the turn.")

        # Short of RAM no new subagent starts, exempt turns and /pacing off included (M.ORCH-T1495): it waits, as a full allowance
        # does, until RAM recovers or MAX_HOLD refuses it. One with RAM to spare starts only if free RAM, less what the subagents
        # started in the last minute will take (they're still loading) and itself, stays above the hold line: Agent calls sent
        # in one message decide one at a time under a lock, each recording what it reserved.
        if tool in ("Agent", "Task"):
            RESERVED = Path.home() / ".claude" / "session-context" / "memory-reserved"
            RESERVED_LOCK = RESERVED.parent / "memory-reserved.lock"
            def reserve_for_memory():
                # True once this subagent's RAM is reserved; False to keep waiting, with why.
                level, free, lines, crossed = memory_now(status())
                if lines is None:
                    return True, None
                # Past ok holds even with the RAM side dormant: commit and handles are never dormant (M.ORCH-T3157).
                if level != "ok":
                    return False, short_text(free, crossed)
                if free is None:
                    return True, None
                RESERVED.mkdir(parents=True, exist_ok=True)
                give_up = time.monotonic() + 5
                while True:
                    try:
                        os.close(os.open(str(RESERVED_LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY))
                        break
                    except FileExistsError:
                        try:
                            if time.time() - RESERVED_LOCK.stat().st_mtime > 10:
                                RESERVED_LOCK.unlink()
                        except Exception:
                            pass
                        if time.monotonic() > give_up:
                            return False, "another gate is deciding"
                        time.sleep(0.05)
                try:
                    recent = 0
                    for f in RESERVED.iterdir():
                        try:
                            if time.time() - f.stat().st_mtime > 60:
                                f.unlink()
                            else:
                                recent += 1
                        except Exception:
                            pass
                    left = free - (recent + 1) * lines["per_subagent_gb"]
                    if left < lines["hold_gb"]:
                        return False, (free_text(free) + ", " + str(recent) + " subagent" + ("" if recent == 1 else "s") +
                                       " just started and still loading: no room for one more above the " + format(round(lines["hold_gb"], 1), "g") + " GB line")
                    (RESERVED / (str(os.getpid()) + "-" + str(time.time_ns()))).write_text("")
                    return True, None
                finally:
                    try:
                        RESERVED_LOCK.unlink()
                    except Exception:
                        pass
            why = None
            while True:
                # Under the disk floor (M.ORCH-T1692) it waits the same way, checked first so no RAM is reserved for it.
                why = disk_held(status())
                full = why is not None
                ok = False
                if not full:
                    ok, why = reserve_for_memory()
                if ok:
                    break
                if time.monotonic() - start >= MAX_HOLD:
                    gate_log("refused", time.monotonic() - start)
                    if full:
                        refuse(why[:1].upper() + why[1:] + ", so this subagent wasn't started: its transcript, scratch and builds would fill the drive. "
                               "Don't start it now: finish this turn's work yourself, or end the turn, and try again once disk space is freed (orchestrator disk-cleanup).")
                    refuse(why[:1].upper() + why[1:] + ", so this subagent wasn't started: the machine would page itself to a full disk. "
                           "Don't start it now: finish this turn's work yourself, or end the turn, and try again once memory recovers.")
                activity_hold()
                time.sleep(5)
                hold_at_stop()

        # Exempt commands (M.ORCH-T198): a turn typed as one of them (the context gate marks its session state) and a Skill
        # call naming one skip every pacing gate below: no pace delay, no subagent hold. Never the stop, held above first
        # (bughunt 2026-10-27: an exempt /allocate turn, its subagents sharing the session, ran a ticket round past the stop).
        # Each is logged as "exempt" and the daemon is told to recount, so the spend still lands in the pace at once.
        {{ExemptPython}}
        def exempt_turn():
            # The session's state as the context gate saved it: its session_states row or its exported file, whichever was
            # written later (M.ORCH-T543: the file alone stayed exempt when a Stop's write of it failed).
            return bool(session_state(data.get("session_id")).get("exempt"))
        def within_lead():
            # The judged stop percent (reported + spend since + the lead for subagents in flight, M.ORCH-T2002) at or past the
            # login's cutoff: an exempt call must not pass then (M.ORCH-T2009: five went through at 97.0, a turn short of 98).
            try:
                judged = status().get("stop_percent")
                return isinstance(judged, (int, float)) and not isinstance(judged, bool) and float(judged) >= five_hour_stop_percent()
            except Exception:
                return False
        if exempt_turn() or (tool == "Skill" and exempt_skill((data.get("tool_input") or {}).get("skill"))):
            if within_lead():
                while time.monotonic() - start < MAX_HOLD and within_lead():
                    touch_slot()
                    activity_hold()
                    time.sleep(5)
                if within_lead():
                    release()
                    gate_log("refused", time.monotonic() - start)
                    refuse("The 5-hour window is within a turn of its cutoff (the subagents running now would pass it with one more turn each), "
                           "so even this exempt command's tool calls are held until it resets. End your turn now with one short line saying where you stopped.")
            gate_log("exempt", 0)
            # Said on the daemon's inbox at once (M.ORCH-T872); the file stays for a daemon from before it.
            publish_status("poke", {"source": "pace-gate", "why": "exempt"})
            try:
                (Path.home() / ".claude" / "session-context" / "refresh.now").write_text(datetime.utcnow().strftime("%Y-%m-%dT%H:%M:%S.%fZ"))
            except Exception:
                pass
            raise SystemExit(0)

        # /pacing off exempts one CLI (its process, so subagents and /clear included) from holds until it closes or /pacing on (M.ORCH-T483).
        MARKS = Path.home() / ".claude" / "session-context"
        if MARKS.exists() and any(MARKS.glob("unthrottled-*")):
            pid = os.environ.get("MINDATTIC_CLI_PID") or cli_pid()
            if pid is not None and (MARKS / ("unthrottled-" + str(pid))).exists():
                raise SystemExit(0)

        # A new subagent waits while the allowance the pace works out is used up (all CLIs together); the wait counts toward
        # the same MAX_HOLD, and past it the call is refused, never let through over the allowance (M.ORCH-T201: letting it
        # start anyway put 7 subagents on an allowance of 1, and a longer hold can't slow them: the cap stays under the
        # 5-minute prompt-cache TTL subagents use).
        # Agent calls sent in one message run this together, before any SubagentStart has marked one, so the check
        # and the slot it lets through are one step under a lock (M.ORCH-T197: ~20 got past an allowance of 1-2): one write
        # transaction on the orchestrator's database (M.ORCH-T527), or, while that's held or not there, the old .lock file
        # with the slot kept as a file. Every gate counts both the rows and the files, so neither kind is missed.
        # The slot counts until the context gate's SubagentStart turns it into the subagent's mark, or it expires.
        if tool in ("Agent", "Task"):
            # Each Claude login's subagents are its own (M.ORCH-T559): a CLI on its own login counts, slots and waits in its
            # account's folder (SUBAGENT_MARKS), held to that account's allowance.
            SUB = SUBAGENT_MARKS / "subagents"
            SLOTS = SUBAGENT_MARKS / "{{SlotDirName}}"
            LOCK = SUBAGENT_MARKS / "{{SlotDirName}}.lock"
            TX = None  # the deciding transaction, while one is open
            def mark_ns(m):
                # A mark whose subagent stops (or the daemon prunes) while it's counted is gone, not a reason to stop
                # counting: then the allowance didn't hold at all (M.ORCH-T366).
                try:
                    return m.stat().st_mtime_ns
                except OSError:
                    return -1
            def running(s):
                # The daemon's count leaves out marks whose stop never came; only marks newer than its count are added to it.
                marks = list(SUB.iterdir()) if SUB.exists() else []
                if s.get("subagents_running") is None:
                    return len(marks)
                # Newer than the newest mark the count saw, to the file time's own precision (M.ORCH-T320: against the
                # whole-second timestamp, up to a minute old, marks it had counted were counted again); an older daemon
                # writes only the timestamp.
                if s.get("subagents_seen_through_ns") is not None:
                    seen = int(s["subagents_seen_through_ns"])
                    return int(s["subagents_running"]) + sum(1 for m in marks if mark_ns(m) > seen)
                at = datetime.fromisoformat(s["timestamp"].replace("Z", "+00:00")).timestamp()
                return int(s["subagents_running"]) + sum(1 for m in marks if mark_ns(m) / 1e9 > at)
            def held_slots():
                # Slots let through but not started yet, as the CLI each is for: the table's rows and the files a gate kept
                # while the database was held; one whose start never came (the call was refused) is dropped.
                held = []
                for f in (SLOTS.iterdir() if SLOTS.exists() else []):
                    try:
                        if time.time() - f.stat().st_mtime > {{Tunables.SlotLifeSeconds}}:
                            f.unlink()
                        else:
                            held.append(f.name.split("-")[0])
                    except Exception:
                        pass
                cutoff = time.time() - {{Tunables.SlotLifeSeconds}}
                if TX is not None:
                    TX.execute("DELETE FROM subagent_slots WHERE touched_at < ?", (cutoff,))
                    held += [str(r[0]) for r in TX.execute("SELECT cli FROM subagent_slots")]
                elif not PROFILE_DIR:
                    held += [str(r[0]) for r in orch_rows("SELECT cli FROM subagent_slots WHERE touched_at >= ?", (cutoff,), timeout=1, path=local_db()) or []]
                return held
            def slots():
                return len(held_slots())
            # Each CLI's fair share of the allowance (M.ORCH-T495: one repo's /allocate took all 8 places at once while the
            # other CLIs got none). The rule is SubagentShare's: every active CLI (this one, each with subagents running or
            # starting, each with an Agent call waiting here) has allowance / active (at least one), and may go past it only into
            # places no other CLI is waiting for. A waiting call marks its CLI as wanting, so the next place that frees goes to
            # a CLI under its share, never back to the one over it; a CLI that wants nothing more lends what it isn't using.
            ME = str(os.environ.get("MINDATTIC_CLI_PID") or cli_pid() or 0)
            WANTS = SUBAGENT_MARKS / "{{WantDirName}}"
            WANT = WANTS / (ME + "-" + str(os.getpid()))
            def want(on):
                # A row of subagent_wants when the database takes it, else the old file; every gate reads both.
                try:
                    if on:
                        if slot_sql(TX, "INSERT OR REPLACE INTO subagent_wants (cli, gate_pid, touched_at) VALUES (?, ?, ?)", (ME, os.getpid(), time.time())):
                            return
                        WANTS.mkdir(parents=True, exist_ok=True)
                        WANT.write_text("")
                    else:
                        slot_sql(TX, "DELETE FROM subagent_wants WHERE cli = ? AND gate_pid = ?", (ME, os.getpid()))
                        if WANT.exists():
                            WANT.unlink()
                except Exception:
                    pass
            def wanting():
                pids = set()
                for f in (WANTS.iterdir() if WANTS.exists() else []):
                    try:
                        if time.time() - f.stat().st_mtime > {{Tunables.WantLifeSeconds}}:
                            f.unlink()
                        else:
                            pids.add(f.name.split("-")[0])
                    except Exception:
                        pass
                cutoff = time.time() - {{Tunables.WantLifeSeconds}}
                if TX is not None:
                    TX.execute("DELETE FROM subagent_wants WHERE touched_at < ?", (cutoff,))
                    pids.update(str(r[0]) for r in TX.execute("SELECT cli FROM subagent_wants"))
                elif not PROFILE_DIR:
                    pids.update(str(r[0]) for r in orch_rows("SELECT cli FROM subagent_wants WHERE touched_at >= ?", (cutoff,), timeout=1, path=local_db()) or [])
                pids.discard(ME)
                return pids
            def by_cli(s):
                # Running or starting, by CLI: the daemon's count of each (marks newer than it, each naming its CLI, are added)
                # and the slots let through (named for their CLI). Without the daemon's count by CLI, every mark is counted.
                counts = {}
                seen = s.get("subagents_by_cli") if s.get("subagents_running") is not None else None
                if isinstance(seen, dict):
                    for k, v in seen.items():
                        counts[str(k)] = counts.get(str(k), 0) + int(v)
                    if s.get("subagents_seen_through_ns") is not None:
                        after = int(s["subagents_seen_through_ns"])
                        newer = lambda m: mark_ns(m) > after
                    else:
                        after = datetime.fromisoformat(s["timestamp"].replace("Z", "+00:00")).timestamp()
                        newer = lambda m: mark_ns(m) / 1e9 > after
                else:
                    newer = lambda m: True
                for m in (list(SUB.iterdir()) if SUB.exists() else []):
                    try:
                        if newer(m):
                            pid = m.read_text().strip()
                            counts[pid] = counts.get(pid, 0) + 1
                    except Exception:
                        pass
                for pid in held_slots():
                    counts[pid] = counts.get(pid, 0) + 1
                return counts
            def fair_limit(s, allowed, free):
                # (running or starting here, how many this CLI may have, active CLIs, whether it's warming up, whether it's
                # another CLI's turn)
                counts = by_cli(s)
                wants = wanting()
                active = {p for p, n in counts.items() if n > 0 and p} | wants | {ME}
                share = max(1, int(allowed) // max(1, len(active)))
                held = sum(n for p, n in counts.items() if p != ME and p not in wants) + sum(max(counts.get(p, 0), share) for p in wants)
                limit = max(share, int(allowed) - held)
                # Warming up (M.ORCH-T558): a CLI's /allocate has at most one subagent the minute it turned on and one more
                # each minute after, so CLIs opened just after it claim theirs before it fills every place. A CLI without
                # /allocate on (subagents started by hand) has no warm-up.
                TX_SINCE[0] = TX
                try:
                    since = cli_mark_since("allocate")
                finally:
                    TX_SINCE[0] = None
                def warm(p):
                    at = since.get(p)
                    return 1 + int(max(0.0, time.time() - at) // 60) if at is not None else None
                w = warm(ME)
                warming = w is not None and w < limit
                if warming:
                    limit = w
                # A freed place goes to the waiting CLI furthest under its share (its warm-up counted), not whichever asks
                # first: this one waits while the CLIs ahead of it would take every free place.
                def under(p):
                    cap = share if warm(p) is None else min(share, warm(p))
                    return cap - counts.get(p, 0)
                mine_under = under(ME)
                ahead = [p for p in wants if under(p) > 0 and (under(p) > mine_under or (under(p) == mine_under and str(p) < str(ME)))]
                return counts.get(ME, 0), limit, len(active), warming, len(ahead) >= free
            def locked():
                # One pace gate at a time decides; a lock left by a killed gate is broken after a few seconds.
                SUBAGENT_MARKS.mkdir(parents=True, exist_ok=True)
                give_up = time.monotonic() + max(0.05, min(15, MAX_HOLD - (time.monotonic() - start)))  # never past MAX_HOLD
                while time.monotonic() < give_up:
                    try:
                        os.close(os.open(str(LOCK), os.O_CREAT | os.O_EXCL | os.O_WRONLY))
                        return True
                    except FileExistsError:
                        try:
                            if time.time() - LOCK.stat().st_mtime > 10:
                                LOCK.unlink()
                        except Exception:
                            pass
                    except Exception:
                        return False
                    time.sleep(0.05)
                return False
            def unlock():
                try:
                    LOCK.unlink()
                except Exception:
                    pass
            def take_file():
                try:
                    SLOTS.mkdir(parents=True, exist_ok=True)
                    path = SLOTS / (ME + "-" + str(time.time_ns()) + "-" + str(os.getpid()))
                    path.write_text("")
                    return path
                except Exception:
                    return None
            def take():
                if TX is not None:
                    try:
                        return TX.execute("INSERT INTO subagent_slots (cli, gate_pid, taken_ns, touched_at) VALUES (?, ?, ?, ?)",
                                          (ME, os.getpid(), time.time_ns(), time.time())).lastrowid
                    except Exception:
                        pass
                return take_file()
            mine = limit = clis = None
            warming = turn = False
            busy = allowed = 0
            while True:
                slot = None  # referenced in the finally below even on a wait iteration that never takes one (M.ORCH-T2340)
                TX = slot_db()
                has_lock = TX is None and locked()
                # Neither the db nor the lock: counting and taking a slot now would race the other gates (M.ORCH-T197), so
                # this round only waits and tries again, until MAX_HOLD refuses it.
                blind = TX is None and not has_lock
                try:
                    s = status()
                    allowed = subagent_allowance(s)
                    try:
                        busy = running(s) + slots() if allowed is not None else 0
                        go = allowed is None or (not blind and busy < allowed)
                        limit = None
                        warming = turn = False
                        if go:
                            mine, limit, clis, warming, turn = fair_limit(s, allowed, int(allowed) - busy)
                            go = mine < limit and not turn
                    except Exception:
                        go = allowed is None or not blind
                    if go:
                        slot = take()
                        want(False)
                        break
                    want(True)  # waiting: the next place that frees is kept for a CLI under its share
                finally:
                    if TX is not None:
                        tx, TX = TX, None
                        if not slot_done(tx) and isinstance(slot, int):
                            slot = take_file()  # its row didn't go in: the place is kept as a file instead
                    if has_lock:
                        unlock()
                if time.monotonic() - start >= MAX_HOLD:
                    want(False)
                    gate_log("refused", time.monotonic() - start)
                    if limit is not None and warming and mine >= limit:
                        refuse("This CLI's /allocate is warming up (" + str(mine) + " running or starting, at most " + str(limit) +
                               " yet: one more each minute since it turned on, so CLIs opened just after it get theirs too), so this "
                               "subagent wasn't started. Don't start it now: work on in this turn, or end it, and try again in a minute.")
                    if limit is not None and turn and mine < limit:
                        refuse("Another CLI further under its fair share of the subagent allowance is waiting for the free places (" +
                               str(mine) + " running or starting here, " + str(allowed) + " allowed across the " + str(clis) + " CLIs that use "
                               "or want them), so this subagent wasn't started. Don't start it now: work on in this turn, or end it, and "
                               "try again in a minute.")
                    if limit is not None:
                        refuse("This CLI has its fair share of the subagent allowance (" + str(mine) + " running or starting, " + str(limit) +
                               " its share of the " + str(allowed) + " allowed across the " + str(clis) + " CLIs that use or want them), so "
                               "this subagent wasn't started: the free places are kept for the other CLIs. Don't start it now: work on in this "
                               "turn, or end it, and try again after one of this CLI's subagents finishes.")
                    refuse("The subagent allowance is full (" + str(busy) + " running or starting, " + str(allowed) + " allowed across every CLI" +
                           weekly_why() + "), so this subagent wasn't started. Don't start it now: work on in this turn, or end it, and try again after one "
                           "of the running subagents finishes and a slot frees.")
                activity_hold()
                time.sleep(5)
                try:
                    hold_at_stop()
                except BaseException:
                    want(False)
                    raise
        try:
            while True:
                hold_at_stop()
                waited = time.monotonic() - start
                left = min(delay(), MAX_HOLD) - waited
                if left <= 0:
                    break
                touch_slot()  # still held, not abandoned: other gates drop a slot past its life
                if left >= 1:
                    activity_hold()
                time.sleep(min(left, 5))
            hold_at_stop()  # the last word before the call runs
        except BaseException:
            release()  # killed, failed or refused while held: the call doesn't run
            raise
        touch_slot()  # its life starts when the call is let through, not when the slot was taken
        activity_hold(False)
        if time.monotonic() - start >= 1:
            gate_log("held", time.monotonic() - start)
        """.Replace("\r\n", "\n");

    /// <summary>Where the pace gate keeps a slot for each Agent call it let through until its SubagentStart marks it
    /// (in <c>~/.claude/session-context</c>), so calls sent together can't all pass one free place (M.ORCH-T197).</summary>
    public const string SlotDirName = "subagent-slots";

    /// <summary>A memory-guard default, as the hooks' Python reads it (invariant culture, M.ORCH-T1495).</summary>
    private static string MemoryDefault(Func<Settings.OrchestratorSettings, double> line) =>
        line(new Settings.OrchestratorSettings()).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A slot whose SubagentStart hasn't come this long after its call was let through was never used.</summary>
    public const int SlotLifeSeconds = 120;

    /// <summary>Where a held Agent call marks its CLI as wanting a subagent (in <c>~/.claude/session-context</c>, one file per
    /// waiting call, <c>&lt;cli pid&gt;-&lt;gate pid&gt;</c>), so the next place that frees goes to a CLI under its fair share (M.ORCH-T495).</summary>
    public const string WantDirName = "subagent-wants";

    /// <summary>A want mark not refreshed this long is a call that's no longer waiting (its gate was killed); a waiting gate
    /// refreshes its own every 5 seconds.</summary>
    public const int WantLifeSeconds = 20;

    /// <summary>Hours after which a running-subagent mark is a stop that never came, in the hooks as in
    /// <see cref="Sessions.ContextCycler.SubagentMarkLife"/> (M.ORCH-T2907).</summary>
    public const int SubagentMarkLifeHours = 6;

    /// <summary>Where the hooks keep the advisory per-path edit claims (in <c>~/.claude/session-context</c>, shared by every
    /// login on the machine, as the checkouts are): one <c>&lt;hash of the path&gt;.json</c> per claimed file (M.ORCH-T1193).</summary>
    public const string EditClaimDirName = "edit-claims";

    /// <summary>
    /// Python shared by both hooks (needs <c>json</c>, <c>os</c>, <c>re</c>, <c>time</c>, <c>Path</c>, <see cref="WorkspacePython"/>'s
    /// <c>orch_rows</c>/<c>orch_settings</c>/<c>repo_of</c>, <see cref="CliPid"/> and <see cref="ClaudeUsagePython"/>'s
    /// <c>process_started</c>): advisory per-path edit claims (M.ORCH-T1193, the follow-up to M.ORCH-T1178, which only made a
    /// same-file collision loud at commit time). The context gate's PostToolUse records a claim when an agent edits a file in
    /// a repo checkout and releases it when that agent's commit succeeds (git's commit line or the shell's exit code, not just
    /// no "fatal:", M.ORCH-T1649), when the subagent stops, or once its CLI is gone. A second agent editing a held file becomes
    /// a co-holder (M.ORCH-T1649), so the first holder's commit drops only its own hold. A hold
    /// not refreshed by an edit for <see cref="Settings.OrchestratorSettings.EditClaimMinutes"/> lapses (a crashed agent's).
    /// Another agent editing a claimed file is warned who holds it, or, with <see cref="Settings.OrchestratorSettings.EditClaims"/>
    /// "Block", refused by the pace gate's PreToolUse when it's a subagent. A CLI's own main thread is never refused, so the
    /// user's own direct edits can't deadlock on a claim. One small file per claimed path: the check is a single read.
    /// </summary>
    internal static string EditClaimsPython => $$"""
        EDIT_TOOLS = ("Edit", "Write", "MultiEdit", "NotebookEdit")
        EDIT_CLAIMS = Path.home() / ".claude" / "session-context" / "{{EditClaimDirName}}"
        def edit_claim_settings():
            # (mode, seconds a claim lasts): just the two settings' rows, or the settings file when the database can't be read.
            rows = orch_rows("SELECT name, value FROM settings WHERE name IN ('EditClaims', 'EditClaimMinutes')", timeout=1)
            s = {}
            if rows is None:
                s = orch_settings()
            else:
                for name, value in rows:
                    try:
                        s[name] = json.loads(value)
                    except Exception:
                        pass
            mode = str(s.get("EditClaims") or "{{Settings.OrchestratorSettings.DefaultEditClaims}}").strip().lower()
            if mode not in ("off", "warn", "block"):
                mode = "{{Settings.OrchestratorSettings.DefaultEditClaims.ToLowerInvariant()}}"
            try:
                minutes = float(s.get("EditClaimMinutes"))
            except Exception:
                minutes = {{Settings.OrchestratorSettings.DefaultEditClaimMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)}}
            return mode, max(1.0, minutes) * 60
        def edit_claim_path(path, cwd=None):
            # The file as claims name it (absolute, case-folded; Git Bash's /d/... read as D:/...), or None outside a repo checkout.
            try:
                p = re.sub(r"^/([a-zA-Z])(?=/|$)", r"\1:", str(path or "").strip())
                if not p:
                    return None
                if not os.path.isabs(p):
                    if not cwd:
                        return None
                    p = os.path.join(re.sub(r"^/([a-zA-Z])(?=/|$)", r"\1:", str(cwd)), p)
                p = os.path.normcase(os.path.abspath(p))
                return p if repo_of(p) else None
            except Exception:
                return None
        def edit_claim_file(p):
            import hashlib
            return EDIT_CLAIMS / (hashlib.sha1(p.encode("utf-8")).hexdigest()[:32] + ".json")
        def edit_claim_read(f):
            try:
                c = json.loads(f.read_text(encoding="utf-8"))
                return c if isinstance(c, dict) else None
            except Exception:
                return None
        def edit_claim_holders(c):
            # The agents holding claim c (M.ORCH-T1649: a second agent's edit makes it a co-holder); a claim written before
            # co-holders were kept is its own one holder.
            hs = c.get("holders") if isinstance(c, dict) else None
            if isinstance(hs, list):
                return [h for h in hs if isinstance(h, dict)]
            return [c] if isinstance(c, dict) and ("session" in c or "agent" in c) else []
        def edit_claim_mine(h, data):
            return h.get("session") == str(data.get("session_id") or "") and h.get("agent") == str(data.get("agent_id") or "")
        def edit_claim_live(h, now, life):
            # Still standing: edited within its life, and its CLI still running (the same process, not a reused pid).
            try:
                if now - float(h.get("at") or 0) > life:
                    return False
                pid = h.get("cli")
                if pid:
                    started = process_started(pid)
                    if started is None:
                        return False
                    if h.get("cli_started") and abs(started - float(h["cli_started"])) > 2:
                        return False
                return True
            except Exception:
                return False
        def edit_claim_others(p, data, life):
            # The live holders of file p's claim other than this agent (oldest first), or [].
            c = edit_claim_read(edit_claim_file(p))
            if not c:
                return []
            now = time.time()
            return [h for h in edit_claim_holders(c) if not edit_claim_mine(h, data) and edit_claim_live(h, now, life)]
        def edit_claim_holder(h):
            who = str(h.get("who") or "")
            agent = str(h.get("agent") or "")
            text = (who + "'s " if who else "") + ("subagent " + agent[:8] if agent else "main session")
            if h.get("cli"):
                text += " in CLI " + str(h["cli"])
            if h.get("session"):
                text += " (session " + str(h["session"])[:8] + ")"
            try:
                text += ", claimed " + str(max(0, int((time.time() - float(h.get("at") or 0)) // 60))) + " min ago"
            except Exception:
                pass
            return text
        def edit_claim_holders_text(hs):
            return "; ".join(edit_claim_holder(h) for h in hs)
        def edit_claim_write(f, p, hs):
            # Replaces claim file f whole (so a reader never sees half of it), or drops it when no holder is left.
            if not hs:
                f.unlink()
                return
            EDIT_CLAIMS.mkdir(parents=True, exist_ok=True)
            tmp = f.with_name(f.name + "." + str(os.getpid()) + ".tmp")
            tmp.write_text(json.dumps({"path": p, "holders": hs}), encoding="utf-8")
            os.replace(tmp, f)
        def edit_claim_lock(f, wait=1.5, stale=10):
            # Takes claim file f's lock (a file beside it) for one read-modify-write, so two hooks at once can't drop each
            # other's hold; a lock older than stale seconds was left by a killed hook. Returns a release function, or None
            # when it can't be had within wait seconds (the caller goes on unlocked rather than hold up the tool call).
            lock = f.with_name(f.name + ".lock")
            token = str(os.getpid()) + "-" + str(time.time_ns())
            give_up = time.monotonic() + wait
            while True:
                try:
                    EDIT_CLAIMS.mkdir(parents=True, exist_ok=True)
                    fd = os.open(str(lock), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                    os.write(fd, token.encode())
                    os.close(fd)
                    break
                except (FileExistsError, PermissionError):
                    # PermissionError: Windows refuses a create while the last holder's lock is still being deleted.
                    try:
                        if time.time() - lock.stat().st_mtime > stale:
                            # Moved aside first, so a waiter that saw the same stale lock can't delete a fresh one.
                            moved = lock.with_name(lock.name + "." + token + ".stale")
                            os.replace(lock, moved)
                            if time.time() - moved.stat().st_mtime > stale:
                                moved.unlink()
                            else:
                                # A fresh lock was moved by mistake: put it back only if no one took the name meanwhile
                                # (a link fails on an existing file, where a replace would overwrite a third hook's lock).
                                try:
                                    os.link(moved, lock)
                                except Exception:
                                    pass
                                moved.unlink()
                            continue
                    except Exception:
                        pass
                except Exception:
                    return None
                if time.monotonic() > give_up:
                    return None
                time.sleep(0.02)
            def release():
                try:
                    if lock.read_text() == token:
                        lock.unlink()
                except Exception:
                    pass
            return release
        def edit_claim_take(p, data, life):
            # Records (or refreshes) this agent's hold on file p's claim, beside any other live holder: a second agent editing
            # a held file becomes its co-holder (M.ORCH-T1649), so the first holder's commit releases only its own hold and
            # the second's edits stay claimed (and overlap-warned) without waiting for its next edit.
            try:
                pid = os.environ.get("MINDATTIC_CLI_PID") or cli_pid()
                pid = int(pid) if str(pid or "").isdigit() else None
                mine = {"session": str(data.get("session_id") or ""), "agent": str(data.get("agent_id") or ""),
                        "cli": pid, "cli_started": process_started(pid) if pid else None, "at": time.time(),
                        "who": Path(os.environ.get("CLAUDE_CONFIG_DIR") or "").name}
                f = edit_claim_file(p)
                release = edit_claim_lock(f)
                try:
                    now = time.time()
                    kept = [h for h in edit_claim_holders(edit_claim_read(f) or {}) if not edit_claim_mine(h, data) and edit_claim_live(h, now, life)]
                    edit_claim_write(f, p, kept + [mine])
                finally:
                    if release:
                        release()
            except Exception:
                pass
        def edit_claims_release(keep):
            # Lets go of every hold keep(holder, claim) says not to keep, and any hold met on the way that has lapsed; a claim
            # left with no holder is dropped. Never raises.
            try:
                if not EDIT_CLAIMS.is_dir():
                    return
                now = time.time()
                life = None
                for f in EDIT_CLAIMS.glob("*.json"):
                    release = edit_claim_lock(f)
                    c = edit_claim_read(f)
                    try:
                        if c is None:
                            if now - f.stat().st_mtime > 60:
                                f.unlink()  # unreadable for a minute: not one being replaced
                            continue
                        hs = edit_claim_holders(c)
                        kept = [h for h in hs if keep(h, c)]
                        if kept:
                            if life is None:
                                life = edit_claim_settings()[1]
                            kept = [h for h in kept if edit_claim_live(h, now, life)]
                        if len(kept) != len(hs) or "holders" not in c:
                            edit_claim_write(f, str(c.get("path") or ""), kept)
                    except Exception:
                        pass
                    finally:
                        if release:
                            release()
            except Exception:
                pass
        GIT_COMMIT = re.compile(r"(?:^|[;&|(\n])\s*(?:&\s*)?['\"]?git(?:\.exe)?['\"]?(?:\s+(?:-C\s+(?:\"[^\"]*\"|'[^']*'|\S+)|-c\s+\S+|--?[\w-]+(?:=\S+)?))*\s+commit\b")
        def tool_response_text(response):
            # Every piece of text in a tool's response (its stdout, stderr, output, error ...), joined.
            if response is None:
                return ""
            if isinstance(response, str):
                return response
            if isinstance(response, dict):
                return "\n".join(tool_response_text(v) for v in response.values() if isinstance(v, (str, dict, list)))
            if isinstance(response, list):
                return "\n".join(tool_response_text(v) for v in response)
            return ""
        def tool_exit_code(response):
            # The shell call's exit code as its response reports it (an exit-code field, an error/interrupted flag, or the
            # "Exit code N" line a failed call's output carries), or None when it says nothing about one.
            if isinstance(response, dict):
                for k in ("exit_code", "exitCode", "returncode", "returnCode", "return_code", "exit_status", "exitStatus"):
                    v = response.get(k)
                    if isinstance(v, bool):
                        continue
                    if isinstance(v, int):
                        return v
                    if isinstance(v, str) and re.fullmatch(r"\s*-?\d+\s*", v):
                        return int(v)
                if response.get("is_error") is True or response.get("isError") is True or response.get("interrupted") is True:
                    return 1
            m = re.findall(r"(?im)^\s*(?:error:\s*)?exit(?:ed with)?\s+(?:code|status)\s*:?\s*(-?\d+)\b", tool_response_text(response))
            return int(m[-1]) if m else None
        def git_commit_succeeded(response):
            # Whether a shell call that ran git commit made the commit (M.ORCH-T1649): git's own "[branch hash] subject" line says
            # so even when a later command chained after it failed; otherwise the call's exit code; only when the response
            # carries neither, the absence of git's failure lines (fatal:, error:, nothing to commit).
            text = tool_response_text(response)
            if re.search(r"(?m)^\[[^\]\n]*\s[0-9a-f]{7,40}\]\s", text):
                return True
            code = tool_exit_code(response)
            if code is not None:
                return code == 0
            return not re.search(r"(?im)^\s*(?:fatal|error):|nothing (?:added )?to commit|no changes added to commit", text)
        def edit_claims_committed(data, command, cwd):
            # A git commit by this agent releases its holds on the paths it names after " -- "; with none named (or none of
            # them held by it), all of its holds, so a commit never leaves its own claims standing. Co-holders keep theirs.
            m = GIT_COMMIT.search(command)
            if not m:
                return
            tail = re.split(r"&&|\|\||[;\n|]", command[m.end():].split(" -- ", 1)[1], maxsplit=1)[0] if " -- " in command[m.end():] else ""
            named = [t[1:-1] if len(t) > 1 and t[0] == t[-1] and t[0] in "\"'" else t for t in re.findall(r"\"[^\"]*\"|'[^']*'|\S+", tail)]
            named = [os.path.normcase(n.replace("/", os.sep).strip()) for n in named if n and not n.startswith("-")]
            def named_it(c):
                p = str(c.get("path") or "")
                for n in named:
                    full =edit_claim_path(n, cwd)
                    if (full and full == p) or p.endswith(os.sep + re.sub(r"^(?:\.[\\/])+", "", n)):
                        return True
                return False
            claims = [c for c in (edit_claim_read(f) for f in (EDIT_CLAIMS.glob("*.json") if EDIT_CLAIMS.is_dir() else [])) if c]
            mine = [c for c in claims if any(edit_claim_mine(h, data) for h in edit_claim_holders(c))]
            precise = bool(named) and any(named_it(c) for c in mine)
            edit_claims_release(lambda h, c: not (edit_claim_mine(h, data) and (not precise or named_it(c))))
        def edit_claims_after_tool(data):
            # The context gate's PostToolUse: an edit claims its file (a co-holder beside any other agent already holding it,
            # which it's warned about); a git commit that succeeded releases the committing agent's holds. Returns the warning
            # to give the agent, or None. Never raises.
            try:
                tool = str(data.get("tool_name") or "")
                args = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
                if tool in EDIT_TOOLS:
                    p = edit_claim_path(args.get("file_path") or args.get("notebook_path"), data.get("cwd"))
                    if not p:
                        return None
                    mode, life = edit_claim_settings()
                    if mode == "off":
                        return None
                    held = edit_claim_others(p, data, life)
                    edit_claim_take(p, data, life)
                    if not held:
                        return None
                    return ("[Edit claim] " + str(args.get("file_path") or args.get("notebook_path")) + " is also being edited by another agent: " + edit_claim_holders_text(held) + " (M.ORCH-T1193). "
                            "You both have uncommitted changes in it now: re-read it right before you commit. Commit it with a plain "
                            "git commit -- <paths> only once every uncommitted hunk in it is yours (never GIT_INDEX_FILE, read-tree, "
                            "commit-tree or update-ref in the shared checkout); while the other agent's hunks share the file, wait for "
                            "them to commit it or ask them. You now hold it with them, so "
                            "whoever edits it next is warned about you both; each hold lapses when its agent commits it, its subagent "
                            "finishes or its CLI closes, or after " + str(int(life // 60)) + " min without an edit.")
                if tool in ("Bash", "PowerShell"):
                    command = str(args.get("command") or "")
                    if "commit" in command and GIT_COMMIT.search(command) and git_commit_succeeded(data.get("tool_response")):
                        edit_claims_committed(data, command, data.get("cwd"))
            except Exception:
                pass
            return None
        def edit_claim_refusal(data):
            # The pace gate's PreToolUse: with EditClaims "Block", a subagent's edit of a file another live agent holds is
            # refused (the reason), else None. A CLI's main thread is never refused (the user's own edits can't deadlock).
            try:
                if not data.get("agent_id") or data.get("tool_name") not in EDIT_TOOLS:
                    return None
                args = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
                p = edit_claim_path(args.get("file_path") or args.get("notebook_path"), data.get("cwd"))
                if not p or not edit_claim_file(p).exists():
                    return None
                mode, life = edit_claim_settings()
                held = edit_claim_others(p, data, life) if mode == "block" else []
                if not held:
                    return None
                return (str(args.get("file_path") or args.get("notebook_path")) + " is being edited by another agent: " + edit_claim_holders_text(held) + ". EditClaims is set to Block "
                        "(M.ORCH-T1193), so this edit was refused. Work on your other files first and try again later (the claim "
                        "lapses when they commit it, their subagent finishes or their CLI closes, or after " + str(int(life // 60)) +
                        " min without an edit), or end your turn reporting the overlap if you can't go on without this file.")
            except Exception:
                return None
        """;

    /// <summary>The pace gate's event log in <c>~/.claude/session-context</c>: one JSON line per hold or refusal.</summary>
    public const string GateLogName = "pace-gate.jsonl";

    /// <summary>File name of the generated context-gate hook script.</summary>
    public const string ContextScriptName = "context-gate.py";

    /// <summary>The folder in <c>~/.claude/session-context</c> holding one activity record per CLI session,
    /// <c>&lt;session&gt;.json</c>, kept by the context gate on their prompt, tool and end-of-turn hooks (Codex and Gemini,
    /// M.ORCH-T964; Claude, M.ORCH-T961, whose tool calls the pace gate also records before they run). See <see cref="ActivityPython"/>.</summary>
    public const string ActivityDirName = "activity";

    /// <summary>The Codex and Gemini hook events the context gate runs on, with the provider argument it's passed: Codex's and
    /// Gemini's end of turn (Stop, AfterAgent), and for their activity records their prompt (UserPromptSubmit, BeforeAgent) and
    /// finished tool call (PostToolUse, AfterTool) (M.ORCH-T964).</summary>
    internal static readonly string[] CodexContextEvents = ["Stop", "UserPromptSubmit", "PostToolUse"];
    internal static readonly string[] GeminiContextEvents = ["AfterAgent", "BeforeAgent", "AfterTool"];

    /// <summary>
    /// Python shared by both hooks (needs <c>json</c>, <c>os</c>, <c>re</c>, <c>Path</c>, <see cref="WorkspacePython"/>'s
    /// <c>repo_of</c> and <see cref="CliPid"/>): the activity feed's per-session record (docs/spikes/activity-feed.md section 5),
    /// <c>session-context/activity/&lt;session&gt;.json</c>, and the redacting target extractor that fills it. The context gate keeps
    /// it on every provider's prompt, finished-tool and end-of-turn hooks (Codex and Gemini since M.ORCH-T964; Claude since
    /// M.ORCH-T961, with its permission prompts and AskUserQuestion as <c>asking</c>), and the pace gate on each Claude tool call
    /// before it runs (<c>working</c> with that tool, <c>held</c> while the pace or the subagent allowance holds it). Masked by
    /// <see cref="MindAttic.SideBar.Term.SecretShapes"/> (M.ORCH-T963). Any error writes nothing and never fails the hook.
    /// </summary>
    internal static string ActivityPython => $$"""
        # The activity feed (the record of docs/spikes/activity-feed.md section 5): one small record per CLI session,
        # session-context\{{ActivityDirName}}\<session>.json: provider, repo, state (working, idle, asking, held or ended), the last tool
        # with a verb and a short redacted target, the ticket, the CLI's pid, a seq and when. Kept by the context gate on every
        # provider's prompt, tool and end-of-turn hooks (Codex UserPromptSubmit, PostToolUse, Stop and Gemini BeforeAgent, AfterTool,
        # AfterAgent since M.ORCH-T964; Claude's UserPromptSubmit, PostToolUse, Stop, SessionStart, permission prompts and
        # AskUserQuestion since M.ORCH-T961), and by the pace gate on each Claude tool call before it runs (M.ORCH-T961). Never a
        # raw tool input: a file's base name, a pattern, a host, a subagent's description, a shell command's description or else
        # its program name only, with token-shaped strings masked. Cheap (one small read and one replace; no database, no other
        # process) and fail-open: any error writes nothing, and the hook goes on as if it weren't here.
        ACTIVITY = Path.home() / ".claude" / "session-context" / "{{ActivityDirName}}"
        ACTIVITY_EVENTS = {"userpromptsubmit": "start", "beforeagent": "start", "pretooluse": "tool", "posttooluse": "tool",
                           "aftertool": "tool", "stop": "end", "afteragent": "end", "sessionstart": "end", "sessionend": "ended"}
        ACTIVITY_CLI = {"codex": ("codex",), "gemini": ("gemini", "node.exe"), "claude": ("claude.exe",)}
        ACTIVITY_TICKET = r"((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)"
        ACTIVITY_SHELLS = ("bash", "shell", "local_shell", "exec_command", "unified_exec", "run_shell_command", "powershell")
        ACTIVITY_FILES = {"read": "Reading", "read_file": "Reading", "read_many_files": "Reading", "write": "Writing",
                          "write_file": "Writing", "edit": "Editing", "multiedit": "Editing", "replace": "Editing",
                          "notebookedit": "Editing", "list_directory": "Listing", "ls": "Listing"}
        def activity_short(text, limit=80):
            text = re.sub(r"\s+", " ", str(text or "")).strip()
            # A token-shaped run (an API key, a JWT, a value after key=/token=/Bearer, a long hex or base64 string) never leaves,
            # whatever field carried it. The pattern is SecretShapes.ActivityPattern, the same shapes the gateway's broadcast masker
            # and the dashboard's ToolCallText use (M.ORCH-T963); group 1 is a name before a value, kept (token=***).
            text = re.sub({{MindAttic.SideBar.Term.SecretShapes.PythonLiteral(MindAttic.SideBar.Term.SecretShapes.ActivityPattern)}},
                          lambda m: (m.group(1) or "") + "{{MindAttic.SideBar.Term.SecretShapes.ActivityMask}}", text)
            return text if len(text) <= limit else text[:limit - 1].rstrip() + "…"
        def activity_base(path):
            p = str(path or "").strip().strip("\"'").rstrip("/\\")
            return re.split(r"[/\\]", p)[-1] if p else ""
        def activity_command(args):
            cmd = args.get("command", args.get("cmd"))
            return " ".join(str(w) for w in cmd) if isinstance(cmd, list) else str(cmd or "")
        def activity_target(tool, args):
            # (tool, verb, target) for one tool call, Claude's, Codex's and Gemini's tool names all.
            name = str(tool or "")
            low = name.lower()
            args = args if isinstance(args, dict) else {}
            def s(*keys):
                for k in keys:
                    v = args.get(k)
                    if isinstance(v, str) and v.strip():
                        return v
                return ""
            if low.startswith("mcp_"):
                return "mcp", "Using", activity_short(name.split("__")[-1], 40)
            if low in ACTIVITY_SHELLS:
                said = s("description", "justification")
                if said:
                    return name, "", activity_short(said.strip().splitlines()[0])
                cmd = args.get("command", args.get("cmd"))
                words = [str(w) for w in cmd] if isinstance(cmd, list) else str(cmd or "").split()
                # ["bash", "-lc", "<script>"] runs the script: its own first word is the program.
                if len(words) >= 3 and words[1].lower() in ("-lc", "-c", "/c", "-command"):
                    words = words[2].split()
                return name, "Running", activity_short(activity_base(words[0].lstrip("&")) if words else "", 40)
            if low == "apply_patch":
                m = re.search(r"\*\*\* (?:Update|Add|Delete) File: ([^\r\n]+)", s("input", "patch", "command") or activity_command(args))
                return name, "Editing", activity_short(activity_base(m.group(1)) if m else "")
            if low in ACTIVITY_FILES:
                p = s("file_path", "absolute_path", "notebook_path", "path", "dir_path")
                if not p and isinstance(args.get("paths"), list) and args["paths"]:
                    p = str(args["paths"][0])
                return name, ACTIVITY_FILES[low], activity_short(activity_base(p))
            if low in ("grep", "glob", "search_file_content", "grep_search", "file_search"):
                return name, "Finding" if "glob" in low else "Searching for", activity_short(s("pattern", "query"))
            if low in ("web_fetch", "webfetch"):
                # The host only, never a user name or password before it, a path or a query.
                m = re.search(r"https?://(?:[^/\s?#@]*@)?([^/\s:?#@]+)", s("url", "prompt"))
                return name, "Reading", activity_short(m.group(1) if m else "")
            if low in ("google_web_search", "web_search", "websearch"):
                return name, "Searching the web for", activity_short(s("query"))
            # Claude's subagent (its task's description, never its prompt) and skill (its name, never its arguments).
            if low in ("agent", "task"):
                said = s("description", "subagent_type")
                return name, "Starting a subagent:", activity_short(said.strip().splitlines()[0] if said else "")
            if low == "skill":
                skill = s("skill").strip().lstrip("/")
                return name, "Using", activity_short("/" + skill, 40) if skill else name
            # The tool's own name, never blank (M.ORCH-T1825): the dashboard's ToolCallText.Describe already falls back to
            # "Using " + name for the same case, so an unmatched tool stays as descriptive here as there - a bare "Using"
            # with no name attached (the old `""`) read as no activity at all rather than one just not specifically worded yet.
            return name, "Using", name
        def activity_record(provider, data, event, state=None, require=None):
            # One hook event's picture of its session, replacing the last. state overrides the event's own (asking, held, or
            # working for a Stop sent back to work); require writes only over a record already that provider's: the pace gate
            # runs unnamed under every provider's pre-tool hook, and only a session the context gate recorded as Claude's is.
            try:
                kind = ACTIVITY_EVENTS.get(str(event or "").lower())
                sid = str(data.get("session_id") or "")
                if not (kind or state) or not re.fullmatch(r"[A-Za-z0-9_.-]{1,128}", sid):
                    return
                # A compaction starts the session again mid-turn: it isn't a turn ending.
                if str(event or "").lower() == "sessionstart" and str(data.get("source") or "") == "compact":
                    return
                f = ACTIVITY / (sid + ".json")
                try:
                    rec = json.loads(f.read_text(encoding="utf-8"))
                    rec = rec if isinstance(rec, dict) else {}
                except Exception:
                    rec = {}
                who = str(provider or "").lower()
                if require and rec.get("provider") != require:
                    return
                from datetime import datetime as _at, timezone as _utc
                now = _at.now(_utc.utc)
                rec.update(session=sid, provider=who, seq=int(rec.get("seq") or 0) + 1,
                           atUtc=now.strftime("%Y-%m-%dT%H:%M:%S.") + "%03dZ" % (now.microsecond // 1000))
                repo = repo_of(data.get("cwd")) if data.get("cwd") else None
                if repo:
                    rec["repo"] = repo
                if not rec.get("pid"):
                    # A Claude CLI by MINDATTIC_CLI_PID first, as the hooks name it everywhere; else the CLI's own exe this runs under.
                    pid = (os.environ.get("MINDATTIC_CLI_PID") if who == "claude" else None) or cli_pid(ACTIVITY_CLI.get(who, (who,)))
                    if str(pid or "").isdigit() and int(pid) > 0:
                        rec["pid"] = int(pid)
                for k in ("tool", "verb", "target"):
                    rec.pop(k, None)
                if kind == "start":
                    rec["state"] = "working"
                    m = re.search(r"\b" + ACTIVITY_TICKET + r"\b", str(data.get("prompt") or ""))
                    if m:
                        rec["ticket"] = m.group(1)
                elif kind == "tool":
                    args = data.get("tool_input")
                    if isinstance(args, str):
                        try:
                            args = json.loads(args)
                        except Exception:
                            args = {"command": args}
                    args = args if isinstance(args, dict) else {}
                    tool, verb, target = activity_target(data.get("tool_name"), args)
                    rec["state"] = "working"
                    rec.update({k: v for k, v in (("tool", tool), ("verb", verb), ("target", target)) if v})
                    m = re.search(r"\b(?:tickets|workflow)(?:\.exe)?['\"]?\s+ticket\s+working\s+['\"]?" + ACTIVITY_TICKET, activity_command(args))
                    if m:
                        rec["ticket"] = m.group(1)
                elif kind:
                    rec["state"] = "idle" if kind == "end" else "ended"
                if state:
                    rec["state"] = state
                ACTIVITY.mkdir(parents=True, exist_ok=True)
                tmp = f.with_name(f.name + "." + str(os.getpid()) + ".tmp")
                tmp.write_text(json.dumps(rec), encoding="utf-8")
                os.replace(tmp, f)
            except Exception:
                pass
        """.Replace("\r\n", "\n");

    /// <summary>
    /// The context gate: records each session's turn (busy on a prompt, idle on Stop) next to the
    /// context fill the statusline saves, so the orchestrator can cycle a session past <paramref name="percent"/>
    /// once its turn is over (<see cref="Sessions.ContextCycler"/>). With <paramref name="keepGoing"/>, a turn that ends in a CLI that typed
    /// /allocate while its repos still have workable tickets is told to carry on (<see cref="Settings.OrchestratorSettings.KeepGoing"/>).
    /// </summary>
    internal static string ContextScript(int percent, bool keepGoing = true) => $$$"""
        #!/usr/bin/env python3
        # MindAttic.Orchestrator's context gate (written by the orchestrator; edits are overwritten).
        # Records each session's turn state, which the orchestrator reads to save, clear and reload a session
        # whose context is past the cycle point once its turn is over.
        import json, os, re, sys, time
        from datetime import datetime, timezone
        from pathlib import Path

        DIR = Path.home() / ".claude" / "session-context"
        PERCENT = {{{percent}}}
        # Claude Code kills this hook at {{{ContextHookTimeoutSeconds}}}s (M.ORCH-T1005): its slow asks (the ticket database, the workspace scan,
        # `orchestrator next`) all fit inside this, counted from the script's start, with room left to save and answer.
        STARTED = time.monotonic()
        BUDGET = {{{Tunables.StopHookBudgetSeconds}}}

        def time_left():
            return BUDGET - (time.monotonic() - STARTED)

        # What `orchestrator next` is kept, out of the budget, at a Stop (M.ORCH-T1045): its 30s and its start. The cheap first looks
        # (the ticket database, the workspace scan) get only what's left over, so next always gets its slice.
        NEXT_SLICE = 32

        def cheap_left():
            return time_left() - NEXT_SLICE
        KEEP_GOING = {{{(keepGoing ? "True" : "False")}}}
        {{{WorkspacePython}}}
        {{{MarksPython}}}
        {{{StatusInboxPython}}}
        {{{EditClaimsPython}}}
        # Subagents of a CLI billed to an API key, a gateway or a cloud provider: marked apart from "subagents", which is
        # the subscription's allowance and fair-share count.
        SUBAGENTS_ELSEWHERE = "subagents-billed-elsewhere"

        def pacing_off(pid):
            # /pacing off's mark on this CLI (see the /pacing command below): no pace holds until it closes or /pacing on.
            return bool(pid) and (DIR / ("unthrottled-" + str(pid))).exists()

        # Every image you paste is kept and linked to the ticket filed from its prompt (M.ORCH-T1117). Claude Code saves a pasted
        # image only in the session's temp folder, %TEMP%\claude\<cwd with every non-alphanumeric as ->\<session>\images\<N>.png,
        # and the prompt says "[Image #N]" where it was. Each one is copied, once, into the ticket database's data folder (committed
        # with it): attachments\_inbox\<session>\<yyyy-MM-dd>-image-<N>.png, and the agent is told to link it from the ticket.
        IMAGE_MAX_BYTES = 20 * 1024 * 1024
        def save_images(typed, sid, cwd):
            # The line telling the agent where this prompt's images were saved; None when it has none (or none could be saved).
            # Never raises, and gives up past a few seconds: the prompt is never held up or lost over an image.
            try:
                numbers = sorted({int(n) for n in re.findall(r"\[Image #(\d+)\]", typed or "")})
                if not numbers or not re.fullmatch(r"[A-Za-z0-9_.-]+", str(sid or "")):
                    return None
                import shutil, tempfile
                base = Path(os.environ.get("CLAUDE_CODE_TMPDIR") or tempfile.gettempdir()) / "claude"
                own = base / re.sub(r"[^A-Za-z0-9]", "-", str(cwd or "")) / str(sid) / "images"
                folders = [own] if own.is_dir() else [f for f in base.glob("*/" + str(sid) + "/images") if f.is_dir()]
                if not folders:
                    return None
                inbox = Path(os.path.abspath(TICKETS_DB)).parent / "attachments" / "_inbox" / str(sid)
                started, saved = time.monotonic(), []
                for n in numbers:
                    if time.monotonic() - started > 5:
                        break
                    src = next((f for d in folders for f in sorted(d.glob(str(n) + ".*")) if f.is_file()), None)
                    if src is None or src.stat().st_size > IMAGE_MAX_BYTES:
                        continue
                    kept = next(iter(sorted(inbox.glob("*-image-" + str(n) + ".*"))), None) if inbox.is_dir() else None
                    if kept is None:
                        inbox.mkdir(parents=True, exist_ok=True)
                        kept = inbox / (datetime.now().strftime("%Y-%m-%d") + "-image-" + str(n) + (src.suffix or ".png").lower())
                        shutil.copyfile(src, kept)
                    saved.append("[Image #" + str(n) + "] " + kept.as_uri())
                if not saved:
                    return None
                return ("[Images] This prompt's images are saved: " + ", ".join(saved) + ". Link each as a markdown image, e.g. "
                        "![image N](file:///...), in the --description of any ticket you file from this prompt, or with "
                        "tickets ticket note <ID> \"<markdown>\" on the ticket the prompt is about. Move them first into "
                        "attachments\\<ticket-id>\\ beside _inbox (same name) and link them there; if that's awkward, link them where they are.")
            except Exception:
                return None

        def orchestrator_start_lines(pid):
            # What SessionStart tells this CLI about itself, after the "[Billing]" line: add more here as the
            # orchestrator gains more to report at a CLI's start.
            return [
                "[Orchestrator] Pacing is " + ("off" if pacing_off(pid) else "on") + ".",
                allocation_start_line(bool(allocate_repos(pid)), allocation_paused()),
                "[Orchestrator] Crossrepo is " + ("on" if cli_mark("crossrepo", pid) else
                    "as you last typed it (the database didn't answer just now)" if "cli:crossrepo" in _unknown else "off") + ".",
            ] + [l for l in (memory_start_line(),) if l]

        def allocation_start_line(here, paused):
            # This CLI's own /allocate, and apart from it the global pause (orchestrator settings --allocate false) that holds
            # every CLI's (M.ORCH-T1491): "off" alone never said which of the two it was.
            line = "[Orchestrator] Allocation is " + ("on" if here else "off") + " in this CLI"
            if paused:
                return line + (", but" if here else ", and") + " paused globally for every CLI: " + ALLOCATE_RESUME + "."
            return line + "."

        def memory_start_line():
            # The memory guard (M.ORCH-T1498), as the daemon's fresh status has it; nothing said without one.
            try:
                s = orchestrator_status()
            except Exception:
                return None
            if not s:
                return None
            if not isinstance(s.get("memory_lines"), dict):
                return "[Orchestrator] Memory guard is off."
            level = s.get("memory_level") or "ok"
            free = s.get("memory_free_gb")
            return ("[Orchestrator] Memory guard is on" + ("" if level == "ok" else ": RAM is " + level) +
                    (" (" + format(free, "g") + " GB RAM free)" if isinstance(free, (int, float)) else "") + ".")

        # A last sentence with one of these asks you something even without its question mark.
        ASKS = re.compile(r"\b(shall i|should i|do you want|want me to|would you like|ready for me to|ok(?:ay)? to (?:start|continue|proceed|go)|"
                          r"let me know (?:whether|which))\b", re.I)
        # The hunt /allocate offers when `orchestrator next` hands out nothing: an offer, not a question that holds work up.
        HUNT_OFFER = re.compile(r"/bughunt\b|\b(?:run|start|do|want|like)\b[^.?!]*\bbug[\s-]?hunt\b", re.I)
        LISTED = re.compile(r"(?:[-*+]|\(?[0-9a-z]{1,2}[.)])\s", re.I)
        def ends_asking(said):
            # Whether a turn whose last message is said ends by asking you something in plain text (M.ORCH-T5549): its last
            # sentence is a question, or the line above the choices it lists is.
            lines = [l.strip() for l in said.splitlines() if l.strip()] if isinstance(said, str) else []
            if not lines or HUNT_OFFER.search(" ".join(lines[-3:])):
                return False
            def asks(line):
                line = line.rstrip(" *_`\"')]")
                return line.endswith("?") or bool(ASKS.search(re.split(r"(?<=[.!?])\s+", line)[-1]))
            if asks(lines[-1]):
                return True
            listed = bool(LISTED.match(lines[-1]))
            while len(lines) > 1 and LISTED.match(lines[-1]):
                lines.pop()
            return listed and lines[-1].rstrip(" *_`:").endswith("?")

        def workable(repos, sid=None):
            # The open fixes and approved tickets of repos (names or wildcards such as GTFO.*; "*": every repo), in ticket order.
            # None when it couldn't tell (no time left for it, the database locked or unreadable): next is then asked instead.
            try:
                import fnmatch, sqlite3
                # Its four reads share what's left of the Stop hook's budget once next's slice is kept back (M.ORCH-T1005,
                # M.ORCH-T1045), so a locked database can't outlast it or eat into next's time.
                spare = cheap_left() - 1
                if spare < 2:
                    return None
                db = tickets_db(timeout=max(0.5, min(5.0, spare / 4)))
                try:
                    rows = db.execute("SELECT id, type, repo, summary FROM tickets WHERE status = 'open' ORDER BY ordinal").fetchall()
                except sqlite3.OperationalError:  # a database from before tickets had summaries
                    rows = [r + (None,) for r in db.execute("SELECT id, type, repo FROM tickets WHERE status = 'open' ORDER BY ordinal").fetchall()]
                # A ticket waiting on another open one isn't handed out by `orchestrator next`, so it isn't work to push on
                # to either: a 'requires' link (tickets ticket block writes them) or "blocked by X" in its summary, as the
                # scheduler reads them (M.ORCH-T762).
                open_ids = {r[0].upper() for r in rows}
                waits = {}
                try:
                    for f, t in db.execute("SELECT from_id, to_id FROM links WHERE kind = 'requires'").fetchall():
                        waits.setdefault(f.upper(), set()).add(t.upper())
                except Exception:
                    pass
                # Only fixes and tickets the user approved are work; the rest wait for their yes. Approval lives in the database's
                # queue (tickets ticket approve, the Tickets Desktop), as the scheduler reads it (M.ORCH-T384).
                try:
                    approved = {a.upper() for (a,) in db.execute("SELECT ticket_id FROM ticket_queue WHERE approval = 'approved'").fetchall()}
                except Exception:
                    approved = set()
                # An epic (label 'epic') is never work itself, and a ticket requiring one may start once it's approved, not
                # only once it's closed (M.ORCH-T1146), as the scheduler reads them.
                try:
                    epics = {e.upper() for (e,) in db.execute("SELECT ticket_id FROM ticket_labels WHERE label = 'epic'").fetchall()}
                except Exception:
                    epics = set()
                # A ticket released as waiting on the owner (label waiting-on-owner, M.ORCH-T1425) isn't work until the owner clears it.
                try:
                    parked = {e.upper() for (e,) in db.execute("SELECT ticket_id FROM ticket_labels WHERE label = 'waiting-on-owner'").fetchall()}
                except Exception:
                    parked = set()
                # A fix automation filed (label source:auto, M.ORCH-T2349) waits for approval like any other ticket.
                try:
                    auto = {e.upper() for (e,) in db.execute("SELECT ticket_id FROM ticket_labels WHERE label = 'source:auto'").fetchall()}
                except Exception:
                    auto = set()
                db.close()
                settings = orch_settings()
                def blocked(r):
                    on = waits.get(r[0].upper(), set()) | {m.upper() for m in re.findall(r"blocked by ((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)", r[3] or "", re.I)}
                    return any(b != r[0].upper() and b in open_ids and not (b in epics and b in approved) for b in on)
                # A ticket `orchestrator next --claim` already handed to a subagent is being worked: it isn't left (M.ORCH-T188).
                claimed = {t.upper() for t in orch_assignments()}
                # A claim gone stale is back in the queue, and `orchestrator next` hands it out again: it's work. Only the
                # running daemon's list counts (it rewrites it each minute): one left by a daemon that stopped may name a
                # ticket claimed afresh since.
                # What `orchestrator next` itself holds back isn't work to push on to either: /allocate paused, quiet hours,
                # a skipped repo, a ticket another live session or subagent is working, a stale claim whose agent still runs.
                if settings.get("Allocate") is False:
                    return []
                skip = {(x or "").lower() for x in settings.get("AllocateSkip") or []}
                holds = orch_state("{{{Daemon.AllocateHoldsName}}}", {{{(int)Budget.RateLimitStatusWriter.GateStale.TotalSeconds}}})
                if not isinstance(holds, dict):
                    holds = {}
                if holds.get("Quiet"):
                    return []
                held = {(w.get("TicketId") or "").upper() for w in holds.get("Worked") or []
                        if not (w.get("Filed") and w.get("AgentId") is None and sid and w.get("SessionId") == sid)}
                held |= {(i or "").upper() for i in holds.get("LivePilot") or []}
                try:
                    stale = orch_state("{{{Daemon.StaleTicketsName}}}", {{{(int)Budget.RateLimitStatusWriter.GateStale.TotalSeconds}}})
                    if stale is not None:
                        claimed -= {(i or "").upper() for i in stale or []} - held
                except Exception:
                    pass
                claimed |= held
                named = {r.lower() for r in repos}
                return [r[0] for r in rows if any(fnmatch.fnmatchcase((r[2] or "").lower(), n) for n in named) and (r[2] or "").lower() not in skip and
                        (((r[1] or "").lower() == "fix" and r[0].upper() not in auto) or r[0].upper() in approved) and r[0].upper() not in claimed and r[0].upper() not in epics and r[0].upper() not in parked and not blocked(r)]
            except Exception:
                return None

        def others_workable(repos, sid=None):
            # Whether another repo has tickets `orchestrator next` may hand this CLI while its own is dry (M.ORCH-T5655): only with
            # AllocateSwitchRepos on, and for a CLI on one plain repo (a list, a wildcard or * is the user's own choice of repos).
            # None when it couldn't tell: next is then asked.
            if len(repos) != 1 or any(c in repos[0] for c in "*?") or repos[0].lower() == "all" or orch_settings().get("AllocateSwitchRepos") is False:
                return False
            left = workable(["*"], sid)
            return None if left is None else bool(left)

        def story_file_repos(repos):
            # Whether a repo named (or matched by a wildcard) keeps its tickets in its own docs/USER_STORIES.md, not the
            # ticket database: workable() can't see those (only their fixes can be worked: approval lives in the database
            # alone, M.ORCH-T761), so `orchestrator next`, which reads them, is asked instead (M.ORCH-T445). None when it couldn't
            # tell (out of its share of the budget, M.ORCH-T1045): next is then asked anyway.
            try:
                import fnmatch, sqlite3
                if cheap_left() < 1:
                    return None
                try:
                    db = tickets_db(timeout=max(0.5, min(5.0, cheap_left() - 1)))
                    try:
                        held = {(r or "").lower() for (r,) in db.execute("SELECT DISTINCT repo FROM tickets").fetchall()}
                    finally:
                        db.close()
                except Exception:
                    held = set()
                named = {r.lower() for r in repos}
                # The scan stops once its share of the budget is spent (M.ORCH-T1005, M.ORCH-T1045): undecided, next is asked.
                for d in WS.iterdir():
                    if cheap_left() < 0:
                        return None
                    if (d.is_dir() and d.name.lower() not in held and any(fnmatch.fnmatchcase(d.name.lower(), n) for n in named) and
                            (d / "docs" / "USER_STORIES.md").is_file()):
                        return True
                return False
            except Exception:
                return None

        def no_subagent_room(limits, pid):
            # The pace's subagent allowance is used up (all CLIs together), so `orchestrator next` would hand out nothing:
            # pushing a stop back would only loop (M.ORCH-T188). An unthrottled CLI isn't held to it, as `next` isn't.
            try:
                allowed = limits.get("subagent_allowance")
                if allowed is None or (pid and (DIR / ("unthrottled-" + str(pid))).exists()):
                    return False
                # Cooling off (M.ORCH-T1253): a new subagent would be aborted within seconds, and `orchestrator next` hands out nothing.
                if limits.get("cool_off_percent") is not None and orch_settings().get("AgentAbort") is not False:
                    return True
                sub = SUBAGENT_MARKS / "subagents"
                marks = list(sub.iterdir()) if sub.exists() else []
                def mark_ns(m):
                    # Gone while counted (its stop came): not counted, rather than the whole check giving up (M.ORCH-T366).
                    try:
                        return m.stat().st_mtime_ns
                    except OSError:
                        return -1
                if limits.get("subagents_running") is None:
                    running = len(marks)
                elif limits.get("subagents_seen_through_ns") is not None:
                    # Only marks newer than the newest the daemon's count saw (M.ORCH-T320), as the pace gate counts.
                    seen = int(limits["subagents_seen_through_ns"])
                    running = int(limits["subagents_running"]) + sum(1 for m in marks if mark_ns(m) > seen)
                else:
                    at = datetime.fromisoformat(limits["timestamp"].replace("Z", "+00:00")).timestamp()
                    running = int(limits["subagents_running"]) + sum(1 for m in marks if mark_ns(m) / 1e9 > at)
                return running >= int(allowed)
            except Exception:
                return False

        def next_hands_out(repos, pid):
            # What `orchestrator next` itself would hand this CLI now (a dry run: nothing is claimed), so a stop is pushed back
            # only for tickets it will get. The files workable() reads trail it: a ticket another live session filed a moment
            # ago is held by next at once, but by the daemon's holds only after its next tick, and every stop until then was
            # sent back for a ticket next refused (M.ORCH-T385). None when next can't be asked (not installed, no time left):
            # then workable()'s own count stands; [] when it ran and failed or timed out (M.ORCH-T3563). Its timeout is 30s, under the 60s hook timeout (M.ORCH-T901: next took 17s on a busy
            # machine, past the old 6s, so the cheap count always stood and nagged).
            import shutil, subprocess
            exe = os.environ.get("MINDATTIC_ORCHESTRATOR") or shutil.which("orchestrator") or "{{{OrchestratorCliPython}}}"
            try:
                if not Path(exe).exists():
                    return None
                # At most 30s, and never past the hook's budget (M.ORCH-T1005), less the 7s the kill below may take: too little
                # left and the cheap count stands.
                wait = min(30, time_left() - 9)
                if wait < 3:
                    return None
                env = dict(os.environ)
            except Exception:
                return None
            # From here next was asked: whatever goes wrong is no answer, and the cheap count must not stand in for it (M.ORCH-T3563).
            try:
                if pid:
                    env["MINDATTIC_CLI_PID"] = str(pid)  # this CLI, so what it filed itself stays its own (M.ORCH-T328)
                # Popen, not run: past the timeout run() kills only exe itself, and what it started keeps the pipes open, so the
                # hook hung on reading them. The whole tree goes.
                p = subprocess.Popen([exe, "next", "--repos", ",".join(repos)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True,
                                     encoding="utf-8", errors="ignore", env=env, stdin=subprocess.DEVNULL)
                try:
                    out, _ = p.communicate(timeout=wait)
                except subprocess.TimeoutExpired:
                    try:
                        subprocess.run(["taskkill", "/F", "/T", "/PID", str(p.pid)], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                       stderr=subprocess.DEVNULL, timeout=5)
                    except Exception:
                        pass
                    p.kill()
                    try:
                        p.communicate(timeout=2)
                    except Exception:
                        pass
                    return []
                ids = re.findall(r"^=== (\S+) \(", out or "", re.M)
                return ids if p.returncode == 0 and (ids or "Nothing handed out" in (out or "")) else []
            except Exception:
                return []

        def keep_going(repos, ids, sid, why, insisted, provider="Claude"):
            repo = ", ".join(repos)
            # Logs it to keep-going.jsonl (the daemon reports it); the reason to give the agent, or None when it's let stop.
            try:
                DIR.mkdir(parents=True, exist_ok=True)
                with open(DIR / "keep-going.jsonl", "a", encoding="utf-8") as log:
                    log.write(json.dumps({"at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "repo": repo, "session": sid,
                                          "provider": provider, "why": why, "open": len(ids), "action": "let stop" if insisted else "kept going"}) + "\n")
            except Exception:
                pass
            if insisted:
                return None
            return ("Don't stop: /allocate is on in this CLI for " + repo + ", and " + str(len(ids)) + " workable ticket" +
                    ("" if len(ids) == 1 else "s") + " remain (" + ", ".join(ids[:6]) + ("..." if len(ids) > 6 else "") + "). "
                    "Run `orchestrator next --repos \"" + ",".join(repos) + "\" --claim` and hand each ticket it prints to a subagent with the "
                    "prompt it prints, on the model it names (several at once, in one message), then repeat. End your turn only when it hands out nothing, "
                    "or you're blocked on a decision only the user can make, and then say plainly what it is.")

        def subagents_working(pid):
            # How many of this CLI's subagents are still running: their marks (written at SubagentStart with the CLI's pid,
            # deleted at SubagentStop), less one older than a stop that never came (the CLI was killed mid-run). A CLI billed
            # elsewhere marks its subagents in their own folder, out of the subscription's count but counted here.
            n = 0
            try:
                marks = []
                for sub in (SUBAGENT_MARKS / "subagents", SUBAGENT_MARKS / SUBAGENTS_ELSEWHERE):
                    marks += list(sub.iterdir()) if sub.exists() else []
                for m in marks:
                    try:
                        if m.read_text().strip() == str(pid) and time.time() - m.stat().st_mtime < {{{Tunables.SubagentMarkLifeHours * 3600}}}:
                            n += 1
                    except Exception:
                        pass  # gone while counted: its stop came
            except Exception:
                pass
            return n

        def orchestrator_status():
            # rl-status.json while the orchestrator keeps it fresh; {} when it's stale or someone else's. Read as the pace gate
            # reads it, retried while the daemon is replacing it: once, a Stop then saw no status at all (M.ORCH-T363).
            try:
                s = rl_status()
                age = (datetime.now(timezone.utc) - datetime.fromisoformat(s["timestamp"].replace("Z", "+00:00"))).total_seconds()
                fresh = age <= {{{(int)Budget.RateLimitStatusWriter.GateStale.TotalSeconds}}} and not before_switch(s["timestamp"], True)
                return lapsed(s) if s.get("source") in ("MindAttic.SideBar", "MindAttic.Orchestrator") and fresh else {}
            except Exception:
                return {}

        def poke():
            # A turn (or a subagent) just ended, so its reply's tokens are in its transcript: the daemon recounts now
            # instead of on its next tick, so even a reply with no tool calls is in the pace within a second or two. Said on the
            # daemon's inbox at once (M.ORCH-T872); the file stays for a daemon from before it.
            publish_status("poke", {"source": "context-gate"})
            try:
                DIR.mkdir(parents=True, exist_ok=True)
                (DIR / "refresh.now").write_text(datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.%fZ"))
            except Exception:
                pass

        def iso_epoch(text):
            try:
                return datetime.fromisoformat(str(text).replace("Z", "+00:00")).timestamp()
            except Exception:
                return None

        def limit_held(limits, data, now):
            # {"until", "window", "at"} when this turn ended held by a window: at its stop (the orchestrator's, fresh or latched,
            # or Claude's own line); None otherwise. The
            # daemon types a resume into the CLI (or asks you to) once that window has reset (M.ORCH-T256: a CLI that stopped
            # at 94% sat idle past the reset until its author noticed).
            until = window = None
            if limits.get("stop"):
                until, window = iso_epoch(limits.get("stop_until")), limits.get("stop_window")
            if until is None:
                l = latched("orchestrator")
                if l:
                    until, window = float(l["until"]), window or l.get("window")
            if until is None:
                own = claude_stop()
                if own:
                    until, window = own[1], own[2]
            if until is None or until <= time.time():
                return None
            return {"until": until, "window": window or "5-hour", "at": now}

        # Typed at the window's stop, these still go through: they're how you steer the orchestrator itself.
        # /goal goes through at the stop only to clear one: a new goal there would run turn after turn its refused calls can't finish.
        CONTROL = re.compile(r"/(allocate|crossrepo|pacing)\b|/goal\s*(?:(?:clear|off|stop|reset|none|cancel)\s*)?$", re.I)

        def goal_finished(transcript, goal):
            # A /goal ends on its own once its condition holds: the session's last entry is then the stop summary naming it
            # (an unmet goal keeps the turn going, so more follows). The summary lands after this hook's own Stop, so it's
            # checked later: on the next prompt here, and by the orchestrator's cycler (M.ORCH-T109).
            try:
                lines = Path(transcript).read_text(encoding="utf-8", errors="ignore").splitlines()
            except Exception:
                return False
            # Claude Code's own word comes first: it writes a goal_status record each time it judges the goal, and the
            # last one reads met once the condition holds or /goal clear is typed. /goal clear runs inside Claude Code
            # and never reaches this hook as a prompt, so that record is the only sign of it (MAT-T152).
            for line in reversed(lines):
                if '"goal_status"' not in line:
                    continue
                try:
                    a = json.loads(line).get("attachment")
                except Exception:
                    continue
                if isinstance(a, dict) and a.get("type") == "goal_status":
                    if a.get("met"):
                        return True
                    break
            lines = lines[-60:]
            for line in reversed(lines):
                try:
                    m = json.loads(line)
                except Exception:
                    continue
                if m.get("type") in ("assistant", "user", "system"):
                    return m.get("subtype") == "stop_hook_summary" and any(h.get("promptText") == goal for h in m.get("hookInfos") or [])
            return False

        # Hooks fire together (parallel tool calls, a Stop racing a SubagentStop). A read or replace Windows refuses while
        # another hook has the file open is retried: read as empty, the next save would wipe the session's goal and pid.
        # A session's state (M.ORCH-T528): its session_states row in the orchestrator's database, still exported as its
        # <session>.state.json, which the Launcher's ClaudeRestartGate and the orchestrator's session readers read; whichever of
        # the two was written later.
        def load(path):
            value = exported_mark(path.name[:-len(".state.json")], path, table="session_states", key="session_id")
            value = value if isinstance(value, dict) else {}
            AGENT_LOADED[str(path)] = agent_keys(value)
            return value

        def save(path, value):
            write_exported_mark(path.name[:-len(".state.json")], path, value, table="session_states", key="session_id")
            # Only a change the dashboard's badge could show is pushed, not every save (a tool call's bookkeeping).
            if agent_keys(value) != AGENT_LOADED.get(str(path)):
                AGENT_LOADED[str(path)] = agent_keys(value)
                agent_state()

        # The dashboard's per-CLI badge on a push (M.ORCH-T1996): a turn that started or ended, a question asked or answered, a
        # subagent started or stopped, or a badge-relevant .state.json change says "agent-state" on the daemon's inbox, which
        # relays it to every dashboard, so the badge needn't wait for its next read of the session files. Sent once per hook,
        # as it exits (after every write this hook made), best effort: publish_status never blocks and swallows any failure.
        AGENT_KEYS = ("asking", "deciding", "goal", "closed", "limit_stop", "needs_typed", "exempt")
        AGENT_EVENT_STATE = {"UserPromptSubmit": "working", "PreToolUse": "working", "PostToolUse": "working",
                             "SubagentStart": "working", "SubagentStop": "working", "Notification": "asking",
                             "Stop": "idle", "SessionStart": "idle"}
        AGENT_LOADED = {}
        AGENT_PENDING = {}

        def agent_keys(value):
            return tuple(bool(value.get(k)) for k in AGENT_KEYS) if isinstance(value, dict) else None

        def agent_state(subagents=False):
            try:
                if not AGENT_PENDING:
                    import atexit
                    atexit.register(agent_state_send)
                AGENT_PENDING["at"] = time.time()
                if subagents:
                    AGENT_PENDING["subagents"] = True
            except Exception:
                pass

        def agent_state_send():
            try:
                g = globals()
                s, ev, hook = g.get("sid"), str(g.get("event") or ""), g.get("data")
                if not s:
                    return
                hook = hook if isinstance(hook, dict) else {}
                state = AGENT_EVENT_STATE.get(ev, "")
                try:
                    if load(DIR / (str(s) + ".state.json")).get("asking"):
                        state = "asking"
                except Exception:
                    pass
                payload = {"session": str(s), "event": ev, "state": state}
                if hook.get("agent_id"):
                    payload["agent"] = str(hook["agent_id"])
                pid = os.environ.get("MINDATTIC_CLI_PID")
                if AGENT_PENDING.get("subagents"):
                    pid = pid or my_pid()
                    payload["subagents"] = subagents_working(pid)
                if str(pid or "").isdigit():
                    payload["cliPid"] = int(pid)
                publish_status("agent-state", payload)
            except Exception:
                pass

        {{{CliPid}}}

        {{{ClaudeUsagePython}}}

        {{{BillingPython}}}

        {{{ExemptPython}}}

        def my_pid():
            return os.environ.get("MINDATTIC_CLI_PID") or cli_pid()

        def claims_still_held(text, assigned):
            # The claims nudge (AllocateWaker.ClaimsPrompt) without the tickets no longer assigned; "" when none is left.
            try:
                head, sep, rest = text.partition(" min: ")
                body, dot, tail = rest.partition(". Start a subagent")
                if not sep or not dot:
                    return text
                if not assigned:
                    return text  # the list couldn't be read (or is empty): the nudge stands rather than being lost
                def held(c):
                    m = re.match(r"\s*((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)", c, re.I)
                    return m is None or m.group(1).upper() in assigned
                keep = [c for c in body.split("; ") if held(c)]
                if not keep:
                    return ""
                return head + sep + "; ".join(keep) + dot + tail
            except Exception:
                return text

        def take_nudges(paced=True):
            # What the orchestrator wants this CLI to do next (idle claims to start, work to claim, a resume after a limit, tickets
            # handed back after a move: M.ORCH-T864), left as nudge-<pid>-<kind>.txt files. They reach the model as hook context
            # (a prompt, a tool call, or a Stop that sends the turn on), never typed into the input box. Each is taken once; one
            # older than two of the wakers' cooldowns is stale and dropped, and none is delivered while the window's stop holds:
            # held, it's left where it is for a later hook (M.ORCH-T1004: they were deleted unread, so an unpaced CLI's, or one
            # whose CONTROL or exempt prompt ran at the stop, lost its /allocate claims and resume for good). Only a paced CLI is
            # held: one billed elsewhere (an API key) isn't held by the subscription's stop, so its nudges go through (M.ORCH-T1037).
            out = []
            try:
                pid = my_pid()
                if not pid or not str(pid).isdigit():
                    return out
                files = sorted(CLI_MARKS_DIR.glob("nudge-" + str(pid) + "-*.txt"))
                for cf in CLI_MARKS_DIR.glob("nudge-" + str(pid) + "-*.claimed"):
                    # A claim an earlier call made and then couldn't unlink (or was killed before it could):
                    # swept once stale rather than left to pile up forever (M.ORCH-T2346).
                    try:
                        if time.time() - cf.stat().st_mtime >= 20 * 60:
                            cf.unlink()
                    except Exception:
                        pass
                if not files:
                    return out
                held = False
                if paced:
                    s = orchestrator_status()
                    held = bool(s.get("stop")) or orchestrator_stop(s) is not None or claude_stop() is not None
                for nf in files:
                    try:
                        stale = time.time() - nf.stat().st_mtime >= 20 * 60
                    except Exception:
                        continue  # gone while listed: another hook took it
                    if held and not stale:
                        continue
                    # Claimed by rename, under a name unique to this claim, before it's read: a read that succeeds
                    # but a delete that then fails (Windows file in use) leaves only the orphaned claim, never the
                    # original name, so a later hook can't re-read and re-deliver it (M.ORCH-T2346). A fixed claim
                    # name would instead block a later nudge of the same kind once it reused that name; the sweep
                    # above drops the orphan once it's stale.
                    import uuid
                    claimed = nf.with_name(nf.name + "." + uuid.uuid4().hex + ".claimed")
                    try:
                        nf.rename(claimed)
                    except Exception:
                        continue  # already claimed (or taken) by another hook
                    try:
                        if not stale:
                            text = claimed.read_text(encoding="utf-8", errors="replace").strip()
                            # A nudge to start subagents says nothing while the pace has no room for one (M.ORCH-T1253), and a claims
                            # nudge drops each ticket the orchestrator no longer has assigned (it was released or closed since it was
                            # written: `orchestrator release` says "isn't assigned"), and all of it when none is left.
                            if text and ("-claims" in nf.name or "-work" in nf.name):
                                if no_subagent_room(orchestrator_status(), pid):
                                    text = ""
                                elif "-claims" in nf.name:
                                    text = claims_still_held(text, set(t.upper() for t in orch_assignments()))
                            if text:
                                out.append(text)
                    except Exception:
                        continue  # claimed but unreadable for now: dropped rather than risking a collision giving it back; the sweep takes the orphan once stale
                    try:
                        claimed.unlink()
                    except Exception:
                        pass  # orphaned under its own unique claim name, so this alone can't cause a second delivery
            except Exception:
                pass
            return out

        {{{ActivityPython}}}

        try:
            # UTF-8 as Claude Code writes it, not the ANSI code page Python reads a pipe in on Windows (M.ORCH-T392).
            data = json.loads(sys.stdin.buffer.read().decode("utf-8", errors="replace"))
        except Exception:
            sys.exit(0)
        if not isinstance(data, dict):
            sys.exit(0)
        sid, event = data.get("session_id"), data.get("hook_event_name")
        # Codex (its UserPromptSubmit, PostToolUse and Stop hooks) and Gemini (BeforeAgent, AfterTool, AfterAgent) run this too,
        # named on the command line: they get only their activity record (M.ORCH-T964). Nothing else here applies to them (their
        # sessions aren't Claude's to cycle, and only a Claude CLI that typed /allocate is kept going).
        provider = sys.argv[1].capitalize() if len(sys.argv) > 1 else "Claude"
        if provider != "Claude":
            activity_record(provider, data, event)
            sys.exit(0)  # /allocate runs in a Claude CLI; a Codex or Gemini CLI is never pushed onto tickets
        # A turn started or ended, or a subagent did: the badge changes, so it is pushed as this hook exits (M.ORCH-T1996).
        if sid and (event in ("UserPromptSubmit", "SessionStart", "SubagentStart", "SubagentStop") or (event == "Stop" and not data.get("agent_id"))):
            agent_state(subagents=event in ("SubagentStart", "SubagentStop"))
        # Claude's activity record (M.ORCH-T961), in the same format: working on a prompt and on a finished tool call (a subagent's
        # too: its session is its parent's), idle at a turn's end and at a session's start, asking on a permission prompt or an
        # AskUserQuestion (the reason never kept). The pace gate adds each tool call before it runs, and held while it waits.
        # A prompt answered unsent, or a Stop sent back to work, is put right where that's decided below. Never fails the hook.
        if event in ("UserPromptSubmit", "PostToolUse", "SessionStart") or (event == "Stop" and not data.get("agent_id")):
            activity_record("claude", data, event)
        elif event == "PreToolUse" or (event == "Notification" and (str(data.get("notification_type") or "") in ("permission_prompt", "elicitation_dialog")
                or (not data.get("notification_type") and "permission" in str(data.get("message") or "").lower()))):
            activity_record("claude", data, event, state="asking")
        # Disk self-cleanup (M.ORCH-T1449): one free-space read at most once a minute; under the --disk-cleanup-gb line it
        # starts `orchestrator disk-cleanup --quiet` detached, which deletes agent-made temp only (one run at a time).
        def disk_check():
            try:
                stamp = SESSION_MARKS / "disk-check.stamp"
                now = time.time()
                try:
                    if now - stamp.stat().st_mtime < 60:
                        return
                except Exception:
                    pass
                try:
                    stamp.parent.mkdir(parents=True, exist_ok=True)
                    stamp.write_text(str(now))
                except Exception:
                    pass
                import shutil, tempfile, subprocess
                line = float(orch_settings().get("DiskCleanupGb", 30) or 0)
                if line <= 0 or shutil.disk_usage(tempfile.gettempdir()).free / 1073741824 >= line:
                    return
                subprocess.Popen(["orchestrator", "disk-cleanup", "--quiet"], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                    stderr=subprocess.DEVNULL, creationflags=0x00000008 | 0x00000200 | 0x08000000)
            except Exception:
                pass
        disk_check()
        # Chat carry (M.ORCH-T5506): a ChatHost chat (MINDATTIC_CHAT_ID) ends its claude.exe when it parks and its next turn
        # runs a new one (M.ORCH-T5503), so marks kept per CLI process (/pacing off's unthrottled-<pid>, /allocate,
        # /allocate off, /crossrepo) would reset at each park. The chat's marks are saved under its chat id as a prompt and a turn
        # end leave this hook, and a new claude.exe for the chat takes them back at its first hook. Never fails the hook.
        CHAT_CARRY_KINDS = ("allocate", "noallocate", "crossrepo", "foreman", "switch")
        def chat_carry_path():
            # The chat's saved marks (chat-carry-<chat id>.json beside the marks), or None outside a ChatHost chat.
            chat = re.sub(r"[^A-Za-z0-9-]", "", os.environ.get("MINDATTIC_CHAT_ID") or "")
            return (DIR / ("chat-carry-" + chat + ".json")) if chat else None
        def chat_marks_of(pid):
            # This CLI's carried marks: {"unthrottled": its /pacing off text or None, and each CHAT_CARRY_KINDS kind's value or None}.
            marks = {}
            try:
                f = DIR / ("unthrottled-" + str(pid))
                marks["unthrottled"] = f.read_text(encoding="utf-8", errors="replace") if f.exists() else None
            except Exception:
                marks["unthrottled"] = None
            for kind in CHAT_CARRY_KINDS:
                try:
                    marks[kind] = cli_mark(kind, pid)
                except Exception:
                    marks[kind] = None
            return marks
        def chat_carry_save():
            # Saves this CLI's marks under its chat, with its pid, so the chat's next claude.exe can take them back.
            try:
                path, pid = chat_carry_path(), my_pid()
                if path is None or not pid:
                    return
                DIR.mkdir(parents=True, exist_ok=True)
                tmp = path.with_suffix(".tmp")
                tmp.write_text(json.dumps({"pid": int(pid), "at": time.time(), "marks": chat_marks_of(pid)}), encoding="utf-8")
                os.replace(tmp, path)
            except Exception:
                pass
        def chat_carry_restore():
            # In a claude.exe new to its chat: puts each mark the chat had on it, unless it set its own; then saves under the new pid.
            try:
                path, pid = chat_carry_path(), my_pid()
                if path is None or not pid or not path.exists():
                    return
                saved = json.loads(path.read_text(encoding="utf-8"))
                if int(saved.get("pid") or 0) == int(pid):
                    return
                marks, own = saved.get("marks") or {}, chat_marks_of(pid)
                if marks.get("unthrottled") is not None and own.get("unthrottled") is None:
                    DIR.mkdir(parents=True, exist_ok=True)
                    (DIR / ("unthrottled-" + str(pid))).write_text(str(marks["unthrottled"]))
                for kind in CHAT_CARRY_KINDS:
                    if marks.get(kind) is not None and own.get(kind) is None:
                        set_cli_mark(kind, pid, marks[kind])
                chat_carry_save()
            except Exception:
                pass
        if event in ("SessionStart", "UserPromptSubmit"):
            chat_carry_restore()
        # Every new CLI starts /pacing off (M.ORCH-T5772) unless settings --new-clis-paced true. Once per process, noted in
        # pacing-default-<pid>, so a /pacing on typed later outlives a /clear or a compaction, which start a session again.
        NEW_CLIS_PACED = {{{(Tunables.NewClisPaced ? "True" : "False")}}}
        if event == "SessionStart" and not NEW_CLIS_PACED:
            try:
                pid = my_pid()
                noted = DIR / ("pacing-default-" + str(pid)) if pid else None
                if noted is not None and not noted.exists():
                    DIR.mkdir(parents=True, exist_ok=True)
                    at = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
                    noted.write_text(at)
                    (DIR / ("unthrottled-" + str(pid))).write_text(at)
            except Exception:
                pass
        if event == "UserPromptSubmit" or (event == "Stop" and not data.get("agent_id")):
            import atexit
            atexit.register(chat_carry_save)
        # A subagent hand-over (M.ORCH-T5333): `orchestrator split --forward-from` names subagents still running in this CLI when
        # their repo went to a new CLI (this CLI's forward mark, agent id -> the new CLI's session). The harness can't reparent
        # them, so when one stops its hand-back report (its SubagentHandback message, else its last words) is saved beside the
        # marks and the new CLI is sent a line naming it with `orchestrator clis send-keys` (typed in when idle, else queued),
        # and the agent leaves the mark. Never fails the hook.
        def handback_text():
            said = data.get("last_assistant_message")
            if isinstance(said, str) and said.strip():
                return said.strip()
            path = data.get("agent_transcript_path")
            if not path or not os.path.isfile(path):
                return ""
            try:
                with open(path, encoding="utf-8", errors="replace") as fh:
                    lines = fh.readlines()[-200:]
            except Exception:
                return ""
            for line in reversed(lines):
                try:
                    entry = json.loads(line)
                except Exception:
                    continue
                message = entry.get("message") if isinstance(entry, dict) else None
                if not isinstance(message, dict) or message.get("role") != "assistant":
                    continue
                content = message.get("content")
                if isinstance(content, str) and content.strip():
                    return content.strip()
                if not isinstance(content, list):
                    continue
                for block in content:
                    if (isinstance(block, dict) and block.get("type") == "tool_use" and block.get("name") == "SubagentHandback"
                            and isinstance(block.get("input"), dict) and str(block["input"].get("message") or "").strip()):
                        return str(block["input"]["message"]).strip()
                text = "\n".join(str(b.get("text") or "") for b in content if isinstance(b, dict) and b.get("type") == "text").strip()
                if text:
                    return text
            return ""
        def forward_handback(agent, name):
            try:
                pid = my_pid()
                raw = cli_mark("forward", pid)
                if not raw:
                    return
                forwards = json.loads(raw)
                forwards = {str(a): str(v) for a, v in forwards.items() if a and v} if isinstance(forwards, dict) else {}
                key = next((a for a in forwards if a == agent or re.sub(r"[^A-Za-z0-9_.-]", "_", a) == name), None)
                if key is None:
                    return
                target = forwards.pop(key)
                set_cli_mark("forward", pid, json.dumps(forwards) if forwards else None)
                report = handback_text() or "(the subagent stopped without a report)"
                saved = CLI_MARKS_DIR / "handbacks" / (name + ".md")
                saved.parent.mkdir(parents=True, exist_ok=True)
                kind = str(data.get("agent_type") or "subagent")
                saved.write_text("# Hand-back from " + kind + " " + agent + " (CLI " + str(pid) + ", forwarded by orchestrator split)\n\n"
                                 + report + "\n", encoding="utf-8")
                gist = re.sub(r"\s+", " ", report)[:200]
                typed = ("Hand-back from subagent " + agent + " (" + kind + "), which was still running in CLI " + str(pid) + " when its "
                         "work was split off to this CLI (orchestrator split --forward-from). Its full report is in " + str(saved)
                         + "; read it and carry on from it. It begins: " + gist)
                import shutil, subprocess
                exe = os.environ.get("MINDATTIC_ORCHESTRATOR") or shutil.which("orchestrator") or "{{{OrchestratorCliPython}}}"
                wait = min(20, time_left() - 5)
                if Path(exe).exists() and wait >= 3:
                    r = subprocess.run([exe, "clis", "send-keys", target, typed], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL,
                                       stderr=subprocess.DEVNULL, timeout=wait)
                    if r.returncode == 0:
                        return
                # Not sent: the report stays in its file, and the line saying so is kept beside it for whoever looks.
                saved.with_suffix(".unsent").write_text(target + "\n" + typed + "\n", encoding="utf-8")
            except Exception:
                pass
        # Every running subagent has a mark, so the pace gate can hold new ones past the allowance.
        if event in ("SubagentStart", "SubagentStop"):
            if event == "SubagentStop":
                poke()
            if data.get("agent_id"):
                name = re.sub(r"[^A-Za-z0-9_.-]", "_", str(data["agent_id"]))
                mark = SUBAGENT_MARKS / "subagents" / name
                elsewhere = SUBAGENT_MARKS / SUBAGENTS_ELSEWHERE / name
                if event == "SubagentStart":
                    # A CLI billed to an API key, a gateway or a cloud provider takes no slot and spends none of the
                    # subscription's windows: its subagents mustn't fill the subscription's allowance either, so they're
                    # marked apart, where only subagents_working counts them.
                    if session_auth(data.get("cwd")) != "{{{Sessions.ContextCycler.SubscriptionAuth}}}":
                        elsewhere.parent.mkdir(parents=True, exist_ok=True)
                        elsewhere.write_text(str(my_pid() or ""))
                        sys.exit(0)
                    mark.parent.mkdir(parents=True, exist_ok=True)
                    # The CLI as the pace gate names it (MINDATTIC_CLI_PID first), or its own subagents count as another CLI's.
                    mark.write_text(str(my_pid() or ""))
                    # The mark now counts it, so the slot the pace gate kept for its call is let go: this CLI's oldest. Never
                    # another CLI's: a subagent that took no slot (a CLI with /pacing off, an exempt turn) would free a place
                    # still held for that CLI's pending call; a slot left over expires.
                    release_oldest_slot(my_pid() or 0, SUBAGENT_MARKS)
                else:
                    for m in (mark, elsewhere):
                        if m.exists():
                            m.unlink()
                if event == "SubagentStop":
                    # A finished subagent's edit claims go with it (M.ORCH-T1193).
                    edit_claims_release(lambda h, c: h.get("agent") != str(data["agent_id"]))
                    forward_handback(str(data["agent_id"]), name)
            sys.exit(0)
        # A background shell (M.ORCH-T1528): a Bash or PowerShell call run in the background goes on after the turn ends, so it is marked
        # (its task id, this CLI, when) and the dashboard counts the CLI busy while that CLI has a shell started about then still running.
        # A shell stopped by hand loses its mark here; one that ended on its own is pruned by the dashboard. Never fails the hook.
        if event == "PostToolUse":
            try:
                tool = str(data.get("tool_name") or "")
                tool_input = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
                background = DIR / "{{{Sessions.BackgroundJobs.DirName}}}"
                if tool in ("Bash", "PowerShell") and tool_input.get("run_in_background") in (True, "true"):
                    response = data.get("tool_response")
                    task = next((response.get(k) for k in ("backgroundTaskId", "background_task_id", "task_id", "shell_id")
                                 if isinstance(response, dict) and response.get(k)), None)
                    if not task:
                        import uuid
                        task = "bg-" + uuid.uuid4().hex
                    pid = my_pid()
                    background.mkdir(parents=True, exist_ok=True)
                    (background / re.sub(r"[^A-Za-z0-9_.-]", "_", str(task))).write_text(json.dumps({
                        "cli": int(pid) if str(pid or "").isdigit() else None, "session_id": sid,
                        "at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
                        "what": str(tool_input.get("description") or tool_input.get("command") or "")[:300]}))
                elif tool in ("KillShell", "KillBash", "TaskStop"):
                    task = tool_input.get("shell_id") or tool_input.get("task_id") or tool_input.get("bash_id")
                    mark = background / re.sub(r"[^A-Za-z0-9_.-]", "_", str(task or ""))
                    if task and mark.is_file():
                        mark.unlink()
            except Exception:
                pass
        # A push (M.ORCH-T3354): a shell call that ran git push and moved a branch (git's own "To <url>" line and a ref line for a
        # fast-forward, forced update or new branch; rejected and up-to-date refs move nothing) is said on the daemon's inbox with
        # the folder, the login and the command, and the daemon makes each branch it moved a RepoPushedEvent from this node, its
        # after sha read from the remote-tracking ref. A push run in the background has no output yet, so it isn't seen here. Never
        # fails the hook.
        if event == "PostToolUse":
            try:
                tool = str(data.get("tool_name") or "")
                tool_input = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
                command = str(tool_input.get("command") or "")
                if (tool in ("Bash", "PowerShell") and "push" in command and tool_input.get("run_in_background") not in (True, "true")
                        and re.search(r"\bgit(?:\.exe)?\b(?:\s+-C\s+(?:\"[^\"]*\"|'[^']*'|\S+)|\s+-c\s+\S+|\s+--?[\w-]+(?:=\S+)?)*\s+push\b", command)):
                    pushed = [l.rstrip() for l in tool_response_text(data.get("tool_response")).splitlines()
                              if re.match(r"^To\s+\S+\s*$", l) or re.match(r"^\s?[ +*]\s+(?:[0-9a-f]{4,64}\.{2,3}[0-9a-f]{4,64}|\[new branch\])\s+\S+\s+->\s+\S+", l)]
                    if any(not l.startswith("To") for l in pushed):
                        config = claude_config() or {}
                        oauth = config.get("oauthAccount") if isinstance(config.get("oauthAccount"), dict) else {}
                        login = str(oauth.get("emailAddress") or "") or (PROFILE_DIR.name if PROFILE_DIR else "")
                        publish_status("{{{Mesh.RepoPushDetector.Kind}}}", {"cwd": str(data.get("cwd") or ""), "login": login,
                                                                         "command": command[:4000], "lines": pushed[:200]})
            except Exception:
                pass
        # Advisory edit claims (M.ORCH-T1193): an edit claims its file, a commit releases the committer's claims, and an edit of a
        # file another live agent holds is told so (said with this tool call's other context, a subagent's included).
        claim_note = edit_claims_after_tool(data) if event == "PostToolUse" else None
        if event == "Stop":
            poke()
        # Blocked on you (M.ORCH-T790): a permission prompt (a subagent's holds its parent's turn too) or an AskUserQuestion is
        # the CLI genuinely waiting on your answer, not just idle; the dashboard flags its person's tab until the mark goes
        # (its next tool result, prompt or stop, or a transcript line written since).
        if sid and (event == "Notification" or (event == "PreToolUse" and data.get("tool_name") == "AskUserQuestion")):
            kind = str(data.get("notification_type") or "")
            if event == "PreToolUse" or kind in ("permission_prompt", "elicitation_dialog") or (not kind and "permission" in str(data.get("message") or "").lower()):
                try:
                    DIR.mkdir(parents=True, exist_ok=True)
                    state_file = DIR / (sid + ".state.json")
                    state = load(state_file)
                    # An AskUserQuestion's own notification comes seconds after its questions are up (M.ORCH-T5573): while they are
                    # still unanswered (no transcript line since) and it names no other tool, their mark and text stay, so the
                    # question keeps the id a sidebar was shown.
                    same = False
                    if event == "Notification" and kind != "elicitation_dialog" and state.get("asking_questions") and state.get("asking"):
                        message = str(data.get("message") or "")
                        if "AskUserQuestion" in message or " to use " not in message:
                            try:
                                marked = datetime.strptime(state["asking"], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc).timestamp()
                                same = not state.get("transcript") or os.path.getmtime(state["transcript"]) <= marked + 5
                            except Exception:
                                pass
                    if not same:
                        state["asking"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
                        # What it asks (M.ORCH-T3495), from the hook's own data only: the notification's message, or the question's
                        # first text; one line, token shapes masked, at most 200 characters. The board shows it after "Waiting on you".
                        state.pop("asking_text", None)
                        state.pop("asking_questions", None)
                        try:
                            if event == "Notification":
                                asked = data.get("message")
                            else:
                                questions = (data.get("tool_input") or {}).get("questions") or []
                                asked = questions[0].get("question") if questions and isinstance(questions[0], dict) else None
                                # Every question it shows, to tell them on its screen (M.ORCH-T5573).
                                shown = [activity_short(q.get("question"), 500) for q in questions if isinstance(q, dict) and isinstance(q.get("question"), str)]
                                if shown:
                                    state["asking_questions"] = shown
                                # Several take an answer each (M.ORCH-T5574), so the person is shown them all.
                                if len(shown) > 1:
                                    asked = str(len(shown)) + " questions: " + " | ".join(shown)
                            asked = activity_short(asked, 200) if isinstance(asked, str) else ""
                            if asked:
                                state["asking_text"] = asked
                        except Exception:
                            pass
                    state.pop("deciding", None)  # the turn is going on, so no Stop hook is deciding it (M.ORCH-T1048)
                    if data.get("transcript_path") and not state.get("transcript") and not data.get("agent_id"):
                        state["transcript"] = data["transcript_path"]
                    save(state_file, state)
                except Exception:
                    pass
            sys.exit(0)
        # A tool that ran (a subagent's too) is the prompt answered: the CLI is going again.
        if sid and event == "PostToolUse" and data.get("agent_id"):
            try:
                state_file = DIR / (sid + ".state.json")
                state = load(state_file)
                asked = state.pop("asking", None)
                state.pop("asking_text", None)
                state.pop("asking_questions", None)
                if asked is not None:
                    save(state_file, state)
            except Exception:
                pass
        # The work-unit budget checkpoint (M.ORCH-T1907): a subagent working a ticket ("Work on ticket <ID>" or "Your ticket: <ID>"
        # in its prompt) counts its own fresh tokens (input + cache creation + output, cache reads not, each response once at the
        # most its lines say) from its transcript, read on from where the last call stopped. Past the UnitTokenBudget setting it
        # is told once to land what's done and split the rest; past twice that, once more to stop. Any error says nothing.
        # Parallel tool calls run their hooks at once, so one agent's mark is read, counted and written under a lock file.
        def budget_note():
            try:
                agent = re.sub(r"[^A-Za-z0-9_.-]", "_", str(data.get("agent_id") or ""))
                main = str(data.get("transcript_path") or "")
                if not (sid and agent and event == "PostToolUse"):
                    return None
                path = data.get("agent_transcript_path")
                if not path and main:
                    path = main if Path(main).name.startswith("agent-") else str(Path(main).with_suffix("") / "subagents" / ("agent-" + agent + ".jsonl"))
                if not path or not os.path.isfile(path):
                    return None
                mark = DIR / "budget" / (re.sub(r"[^A-Za-z0-9_.-]", "_", sid) + "." + agent + ".json")
                mark.parent.mkdir(parents=True, exist_ok=True)
                lock = mark.with_suffix(".lock")
                give_up = time.monotonic() + 5
                token = str(os.getpid()) + "-" + str(time.time_ns())
                while True:
                    try:
                        fd = os.open(str(lock), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                        os.write(fd, token.encode())
                        os.close(fd)
                        break
                    except FileExistsError:
                        try:
                            if time.time() - lock.stat().st_mtime > 10:
                                # Moved aside first, so a waiter that saw the same stale lock can't delete a fresh one.
                                stale = lock.with_name(lock.name + "." + token + ".stale")
                                os.replace(lock, stale)
                                if time.time() - stale.stat().st_mtime > 10:
                                    stale.unlink()
                                else:
                                    os.replace(stale, lock)
                                continue
                        except Exception:
                            pass
                        if time.monotonic() > give_up:
                            return None
                        time.sleep(0.03)
                try:
                    return budget_count(mark, path)
                finally:
                    try:
                        if lock.read_text() == token:
                            lock.unlink()
                    except Exception:
                        pass
            except Exception:
                return None
        def budget_count(mark, path):
            try:
                def save_mark(value):
                    tmp = mark.with_name(mark.name + "." + str(os.getpid()) + ".tmp")
                    tmp.write_text(json.dumps(value), encoding="utf-8")
                    os.replace(tmp, mark)
                try:
                    st = json.loads(mark.read_text(encoding="utf-8"))
                except Exception:
                    st = {}
                if st.get("none"):
                    return None  # no ticket in its prompt: not a unit of work
                off, fresh, ids = int(st.get("off") or 0), int(st.get("fresh") or 0), dict(st.get("ids") or {})
                ticket = st.get("ticket")
                with open(path, "rb") as f:
                    f.seek(off)
                    chunk = f.read()
                end = chunk.rfind(b"\n") + 1
                for raw in chunk[:end].splitlines():
                    if not ticket and b'"user"' in raw:
                        m = re.search(r"(?:Work on ticket|[Yy]our ticket:?)\s+((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)", raw.decode("utf-8", "ignore"))
                        if m:
                            ticket = m.group(1)
                        elif off == 0:
                            save_mark({"none": True})
                            return None
                    if b'"usage"' not in raw:
                        continue
                    try:
                        msg = json.loads(raw).get("message") or {}
                        u = msg.get("usage") or {}
                        used = [int(u.get(k) or 0) for k in ("input_tokens", "cache_creation_input_tokens", "output_tokens")]
                    except Exception:
                        continue
                    mid = str(msg.get("id") or "")
                    had = ids.get(mid) or [0, 0, 0]
                    fresh += sum(max(0, a - b) for a, b in zip(used, had))
                    if mid:
                        ids[mid] = [max(a, b) for a, b in zip(used, had)]
                off += end
                if len(ids) > 20:
                    ids = dict(list(ids.items())[-20:])
                budget = st.get("budget")
                if not budget or time.time() - float(st.get("budget_at") or 0) > 300:
                    try:
                        budget = int(orch_settings().get("UnitTokenBudget") or {{{Settings.OrchestratorSettings.DefaultUnitTokenBudget}}})
                    except Exception:
                        budget = {{{Settings.OrchestratorSettings.DefaultUnitTokenBudget}}}
                    budget = max({{{Settings.OrchestratorSettings.MinUnitTokenBudget}}}, min({{{Settings.OrchestratorSettings.MaxUnitTokenBudget}}}, budget))
                    st["budget_at"] = time.time()
                warned = list(st.get("warned") or [])
                note = None
                if ticket and fresh >= 2 * budget and 2 not in warned:
                    warned += [1, 2]
                    note = ("Twice the work-unit budget: stop now. Commit and land what builds, split the rest, and end. "
                            "(" + format(fresh, ",") + " of " + format(budget, ",") + " tokens, " + ticket + ", M.ORCH-T1907)")
                elif ticket and fresh >= budget and 1 not in warned:
                    warned.append(1)
                    note = ("Work-unit budget reached (" + format(fresh, ",") + " of " + format(budget, ",") + " tokens, M.ORCH-T1907): "
                            "finish only the step you're on, build, commit and land what is complete now, then file what's left with "
                            "`tickets ticket split " + ticket + " --task \"...\"` (or close the ticket if it's all done) and stop.")
                st.update({"off": off, "fresh": fresh, "ids": ids, "ticket": ticket, "budget": budget, "warned": warned})
                save_mark(st)
                return note
            except Exception:
                return None
        if not sid or data.get("agent_id"):
            budget_said = budget_note() if data.get("agent_id") else None
            said_now = " ".join(n for n in (claim_note, budget_said) if n)
            if said_now:
                print(json.dumps({"hookSpecificOutput": {"hookEventName": "PostToolUse", "additionalContext": said_now}}))
            sys.exit(0)  # subagents finish inside their parent's turn
        if event == "SessionStart":
            # Every CLI is told at its start what it bills (M.ORCH-T434), as Prose checks its hub first; recorded in the session's
            # state for the daemon and the dashboard. Nothing here may hold up or fail the start: on any error it says nothing.
            try:
                auth, line, warn = billing_check(data.get("cwd"))
            except Exception:
                sys.exit(0)
            try:
                DIR.mkdir(parents=True, exist_ok=True)
                state_file = DIR / (sid + ".state.json")
                state = load(state_file)
                config = claude_config()
                state.update(pid=state.get("pid") or cli_pid(), cwd=state.get("cwd") or data.get("cwd"))
                if config is not None:  # unreadable: keep the recorded auth, line and account rather than record a guess (M.ORCH-T2347)
                    state.update(auth=auth, config_dir=str(PROFILE_DIR or ""), billing=line, billing_warn=warn,
                                 billing_account=config_account(config) or "")
                save(state_file, state)
            except Exception:
                pass
            try:
                full = "\n" + "\n".join([line] + orchestrator_start_lines(my_pid()))
            except Exception:
                full = "\n" + line
            print(json.dumps({"systemMessage": full, "hookSpecificOutput": {"hookEventName": "SessionStart", "additionalContext": full}}))
            sys.exit(0)
        # Recorded in the session's state, so the daemon leaves a CLI billed elsewhere out of the subscription's budget; and
        # nothing the subscription's windows decide holds it here.
        auth = session_auth(data.get("cwd"))
        paced = auth == "{{{Sessions.ContextCycler.SubscriptionAuth}}}"
        if event == "UserPromptSubmit" and paced:
            # At the window's stop a typed message is answered at once by this, not by the model: nothing is spent, so
            # the limit is never passed even by your own prompts. The orchestrator's control commands still go through.
            limits = orchestrator_status()
            if orchestrator_stop(limits) and not limits.get("stop"):
                # Latched from before the daemon stalled (M.ORCH-T196): with its window and reset, so a weekly stop says so.
                l = latched("orchestrator") or {}
                limits = dict(limits, stop=True, stop_window=limits.get("stop_window") or l.get("window"),
                              reset_time=limits.get("reset_time") or l.get("reset_time"))
            own = None if limits.get("stop") else claude_stop()
            if own:
                limits = dict(limits, stop=True, percent_used=own[0], reset_time=reset_text(own[1]), stop_window=own[2])
            # So do the exempt commands (M.ORCH-T198): their turns skip every Orchestrator gate.
            if limits.get("stop") and not CONTROL.match((data.get("prompt") or "").strip()) and not exempt_prompt(data.get("prompt")):
                log_gate_event(datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"), "prompt-answered", 0, None, limits.get("percent_used"), account_tag())
                activity_record("claude", data, "Stop")  # answered unsent: the turn never ran (M.ORCH-T961)
                if limits.get("stop_window") in ("locked", "borrowed"):
                    # Not a window (M.ORCH-T4945): its usage may be 0%, so say the lock and what lifts it, not a reset.
                    print(json.dumps({"decision": "block", "reason": "Not sent, so no tokens were spent: " + str(limits.get("stop_note") or "this login is stopped.").split(" End your turn now")[0] +
                        " /allocate, /pacing and /goal clear still go through."}))
                    sys.exit(0)
                print(json.dumps({"decision": "block", "reason": "Not sent, so no tokens were spent: the " + str(limits.get("stop_window") or "5-hour") + " window is at its target "
                    "(MindAttic.Orchestrator never lets it pass the limit). Typing works again when it resets at " +
                    str(limits.get("reset_time") or "the end of the window") + ". /allocate, /pacing and /goal clear still go through."}))
                sys.exit(0)
        # The API key person's CLI once its credit is spent (M.ORCH-T955): its typed message is answered unsent the same way, as
        # its every tool call is refused by the pace gate; nothing is billed for it.
        credit_spent = None if paced or event not in ("UserPromptSubmit", "Stop") else api_credit_stop()
        if event == "UserPromptSubmit" and credit_spent and not CONTROL.match((data.get("prompt") or "").strip()) and not exempt_prompt(data.get("prompt")):
            activity_record("claude", data, "Stop")  # answered unsent: the turn never ran (M.ORCH-T961)
            print(json.dumps({"decision": "block", "reason": "Not sent, so nothing was billed: the API key's starting credit is spent (" +
                api_money(credit_spent[0]) + " spent of " + api_money(credit_spent[1]) + "). Typing works again once a new credit is set "
                "(orchestrator billing credit <usd>). /allocate, /pacing and /goal clear still go through."}))
            sys.exit(0)
        DIR.mkdir(parents=True, exist_ok=True)
        state_file = DIR / (sid + ".state.json")
        state = load(state_file)
        now = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        if event == "Stop":
            state.pop("exempt", None)  # an exempt command's turn ends here, and with it the exemption (M.ORCH-T198)
            # A turn that ends isn't holding on a prompt any more; one that ends because a /crossrepo or /allocate it needed was
            # refused as the model's to start (the pace gate's needs_typed) is waiting on you to type it (M.ORCH-T790).
            state.pop("asking", None)
            state.pop("asking_text", None)
            state.pop("asking_questions", None)
            needs_typed = state.pop("needs_typed", None)
            state.pop("ended_asking", None)
            asked = ends_asking(data.get("last_assistant_message"))
            # The orchestrator keeps development going without you: a turn that ends asking whether to go on, or that
            # closed a ticket and stopped, while its repo still has open tickets is told to carry on. One that stops
            # again straight after without doing anything is let go (something there really needs you). Each is logged
            # to keep-going.jsonl, which the daemon reports.
            insisted = state.get("nudged") and not state.get("worked")
            why = None
            limits = orchestrator_status()
            # At the window's target nothing more may run, so a stop is never pushed back to work: the orchestrator's stop,
            # latched or fresh, or Claude's own percent at the line with the daemon down, as a typed prompt is held to.
            # The API key person's spent credit is its stop too (M.ORCH-T955): every tool call is refused, so it's never sent on.
            stopped = (paced and (bool(limits.get("stop")) or orchestrator_stop(limits) is not None or claude_stop() is not None)) or bool(credit_spent)
            # /allocate off winds this CLI down (M.ORCH-T572): once none of its subagents is still working (they've landed and
            # closed), a turn that ends without its quicksave is told to make it, once.
            if winding_down(my_pid()) and not stopped and not state.get("quicksave_told") and subagents_working(my_pid()) == 0:
                state["quicksave_told"] = True
                save(state_file, state)
                activity_record("claude", data, event, state="working")  # sent back to work (M.ORCH-T961)
                print(json.dumps({"decision": "block", "reason": wind_down_told(repo_of(data.get("cwd") or "") or Path(str(data.get("cwd") or ".")).name)}))
                sys.exit(0)
            # Saved as still busy, deciding since now, before anything slow is asked (M.ORCH-T1036): saved idle here (M.ORCH-T1005),
            # an /allocate CLI about to be sent on read idle for up to the whole budget, so a deploy's busy gate could pass and cut it
            # or a restart gate restart it mid-handoff. It is saved idle below only when the turn really ends; a hook killed at its
            # timeout leaves this mark, which the busy gate takes as the turn ended once that timeout has passed.
            try:
                deciding = dict(state)
                deciding.update(state="busy", deciding=now, pid=cli_pid(), cwd=data.get("cwd"), auth=auth, config_dir=str(PROFILE_DIR or ""))
                save(state_file, deciding)
            except Exception:
                pass
            # Only a CLI that typed /allocate is kept going, on its own repos, while they have workable tickets.
            repos = allocate_repos(my_pid())
            # One the Foreman turned on (its foreman mark) that ends on a question to you is let stop there (M.ORCH-T5549).
            let_ask = asked and bool(repos) and cli_mark("foreman", my_pid()) is not None
            if repos and KEEP_GOING and not stopped and not state.get("goal") and not let_ask:
                why = "allocate"
            eligible = bool(why) and not no_subagent_room(limits, my_pid())
            ids = []
            if eligible:
                # Only what next would hand out: the count is the cheap first look, next has the last word. A repo on its own
                # USER_STORIES.md has tickets the count can't see, so next is asked for it even when the count is empty, and so it
                # is when a look couldn't tell. When next can't be read (not installed, failed, unparsed) the cheap count stands, as
                # before; the nagging of M.ORCH-T901 was next timing out at 6s on a busy machine (17s there), fixed by its 30s
                # timeout. The looks run inside what's left once next's slice is kept back (M.ORCH-T1045), so next always gets it.
                try:
                    cheap = workable(repos, sid)
                    ask = cheap is None or bool(cheap)
                    if not ask:
                        found = story_file_repos(repos)
                        ask = found is None or bool(found)
                    if not ask:
                        ask = others_workable(repos, sid) is not False
                    ids = list(cheap or [])
                    if ask:
                        handed = next_hands_out(repos, my_pid())
                        if handed is not None:
                            ids = handed
                except Exception:
                    pass
            reason = keep_going(repos, ids, sid, why, insisted) if ids else None
            # A turn ending with a nudge waiting is sent on with it, as a prompt queued in its box used to run (M.ORCH-T864).
            nudges = [] if stopped or let_ask or time_left() < 2 else take_nudges(paced)
            if nudges:
                reason = ((reason + " ") if reason else "") + " ".join(nudges)
            if reason:
                state.update(nudged=True, worked=False)
                state.pop("closed", None)
                state.pop("deciding", None)
                save(state_file, state)
                activity_record("claude", data, event, state="working")  # sent back to work (M.ORCH-T961)
                print(json.dumps({"decision": "block", "reason": reason}))
                sys.exit(0)
            for k in ("nudged", "worked", "closed", "deciding"):
                state.pop(k, None)
            state.update(state="idle", at=now, pid=cli_pid(), cwd=data.get("cwd"), auth=auth, config_dir=str(PROFILE_DIR or ""))
            if needs_typed:
                state["asking"] = now
            if asked:
                state["ended_asking"] = now
            # Held by a window (its stop): the daemon wakes it once that window
            # resets. Any other end of a turn isn't waiting on anything.
            held = limit_held(limits, data, now) if paced and stopped else None
            if held:
                state["limit_stop"] = held
            else:
                state.pop("limit_stop", None)
            if stopped and state.get("goal"):
                # /goal's own Stop hook sends the turn back while its condition isn't met, and at the stop every tool call is
                # refused, so it never is: each round would spend a turn past the line. continue:false outranks its block.
                save(state_file, state)
                if credit_spent:
                    print(json.dumps({"continue": False, "stopReason": "The API key's starting credit is spent, so /goal can't go on before a new "
                        "one is set (orchestrator billing credit <usd>); the goal stays set (/goal clear drops it)."}))
                    sys.exit(0)
                # The stop's own window: a weekly wall says so, as the refusal of a typed prompt does.
                own = None if limits.get("stop_window") else claude_stop()
                window = limits.get("stop_window") or (latched("orchestrator") or {}).get("window") or (own[2] if own else None) or "5-hour"
                if window in ("locked", "borrowed"):
                    # A lock or a borrowed sign-in (M.ORCH-T4945): no reset lifts it.
                    print(json.dumps({"continue": False, "stopReason": ("This login is locked" if window == "locked" else "This login is signed in as another member") +
                        ", so /goal can't go on until that's lifted; the goal stays set (/goal clear drops it)."}))
                    sys.exit(0)
                print(json.dumps({"continue": False, "stopReason": "The " + str(window) + " window is at its target, so /goal can't go on before it "
                    "resets; the goal stays set (/goal clear drops it)."}))
                sys.exit(0)
        elif event == "UserPromptSubmit":
            # A new prompt (yours, or the daemon's resume after the reset) is the CLI going on: it's no longer waiting on a window.
            # And whatever it was holding on for you is answered (M.ORCH-T790).
            for k in ("nudged", "worked", "closed", "limit_stop", "quicksave_told", "asking", "asking_text", "asking_questions", "ended_asking", "needs_typed", "deciding"):
                state.pop(k, None)
            if state.get("goal") and goal_finished(state.get("transcript"), state["goal"]):
                state.pop("goal", None)
            if data.get("transcript_path"):
                state["transcript"] = data["transcript_path"]
            # The session id beside the transcript: a crashed CLI is found by it and resumed with `claude --resume <id>` (M.ORCH-T843).
            if sid:
                state["session_id"] = str(sid)
            # The CLI's process id from its first prompt on: `orchestrator next` finds the calling CLI's own session by it, and
            # a CLI whose every stop is pushed back (an /allocate run) never reaches the Stop that used to record it.
            state.update(state="busy", at=now, warned=False, cwd=data.get("cwd"), pid=cli_pid(), auth=auth, config_dir=str(PROFILE_DIR or ""))
            # A turn typed as an exempt command (/deploy, /run, ...) skips every pace gate until it stops (M.ORCH-T198).
            exempt = exempt_prompt(data.get("prompt"))
            if exempt:
                state["exempt"] = exempt
            else:
                state.pop("exempt", None)
            typed = (data.get("prompt") or "").strip()
            prompt = typed.lower()
            # Whether this prompt asks for cross-repo work or /allocate: the pace gate lets the model start either through the
            # Skill tool only then, never on its own (M.ORCH-T435). Each prompt replaces the last one's note.
            asked = asked_for(typed)
            if asked:
                state["asked"] = asked
            else:
                state.pop("asked", None)
            # /allocate (set_allocate): THIS CLI works those repos' tickets through its own subagents until /allocate off here.
            # /allocate replaced /autopilot and its alias /work (M.ORCH-T560).
            command = "/allocate" if re.match(r"/allocate\b", prompt) else None
            if command:
                why = set_allocate(my_pid(), typed[len(command):].strip(), data.get("cwd") or "")
                if why:
                    activity_record("claude", data, "Stop")  # answered unsent (M.ORCH-T961)
                    print(json.dumps({"decision": "block", "reason": why}))
                    sys.exit(0)
            # /goal <condition> runs turn after turn until its condition holds; cycling would end it, so the session is
            # marked and left to Claude's own compaction until /goal clear (M.ORCH-T93).
            if re.match(r"/goal\b", prompt):
                args = typed[len("/goal"):].strip()
                # Claude Code clears a goal on any of these; a bare /goal only shows its status, and leaves it running.
                # Only the word alone: "/goal clear all lint warnings" sets a new goal in Claude Code, as it does here.
                if re.fullmatch(r"(clear|off|stop|reset|none|cancel)", args, re.I):
                    state.pop("goal", None)
                elif args:
                    state["goal"] = args
            # /crossrepo <A,B|all> lets this CLI work other repos too (the explicit exception to M.ORCH-T95); /crossrepo off ends it.
            if prompt.startswith("/crossrepo"):
                set_crossrepo(my_pid(), typed[len("/crossrepo"):].strip())
            # /rename <name> typed here names this CLI (M.ORCH-T5404): its mark tells SideBar that the title Claude Code sets next is
            # the owner's name, not its conversation topic, so the CLI's node takes it at once (CliTitles.OwnerRenamed).
            if re.match(r"/rename\s+\S", prompt):
                try:
                    marks = Path.home() / ".claude" / "session-context" / "{{{CliRenamesName}}}"
                    marks.mkdir(parents=True, exist_ok=True)
                    (marks / (str(my_pid() or os.getpid()) + ".json")).write_text(json.dumps({"name": typed[len("/rename"):].strip()}), encoding="utf-8")
                except Exception:
                    pass
            # A repo `orchestrator split` handed from this CLI to a new one (its split mark, repo -> session: M.ORCH-T5332): work on
            # it belongs to that CLI. A typed message (not a command or a notification) that names one such repo is sent there with
            # `orchestrator clis send-keys` (typed in when it's idle, else queued) and not worked here; one that can't be sent, or
            # names several, is worked here with a note. Every other prompt is told which repos went where.
            split_note = None
            try:
                splits = json.loads(cli_mark("split", my_pid()) or "{}")
                splits = {str(r): str(v) for r, v in splits.items() if r and v} if isinstance(splits, dict) else {}
            except Exception:
                splits = {}
            if splits:
                gone = ", ".join(r + " -> session " + v for r, v in sorted(splits.items()))
                split_note = ("Split off from this CLI to their own (orchestrator split): " + gone + ". Work on those repos belongs to "
                              "that CLI, not this one: hand anything for it over with orchestrator clis send-keys <session> \"...\".")
                named = [(r, v) for r, v in splits.items() if re.search(r"(?<![\w.])" + re.escape(r) + r"(?!\w|\.\w)", typed, re.I)]
                if typed and not typed.startswith(("/", "<")) and len(named) == 1:
                    repo, target = named[0]
                    import shutil, subprocess
                    exe = os.environ.get("MINDATTIC_ORCHESTRATOR") or shutil.which("orchestrator") or "{{{OrchestratorCliPython}}}"
                    sent, why = False, "orchestrator isn't installed"
                    try:
                        wait = min(20, time_left() - 9)
                        if Path(exe).exists() and wait >= 3:
                            r = subprocess.run([exe, "clis", "send-keys", target, typed], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                               stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="ignore", timeout=wait)
                            sent = r.returncode == 0
                            why = (r.stdout or "").strip().splitlines()[-1] if (r.stdout or "").strip() else "exit " + str(r.returncode)
                        elif Path(exe).exists():
                            why = "no time left in the hook"
                    except Exception as e:
                        why = str(e) or type(e).__name__
                    if sent:
                        activity_record("claude", data, "Stop")  # answered unsent (M.ORCH-T961)
                        print(json.dumps({"decision": "block", "reason": "This message names " + repo + ", which was split off to its own "
                            "CLI (session " + target + ", orchestrator split), so it was sent there instead of worked here."}))
                        sys.exit(0)
                    split_note = ("This message names " + repo + ", split off to session " + target + " (orchestrator split), but it "
                                  "couldn't be sent there (" + why + "), so it's here. " + split_note)
            # /pacing off runs THIS CLI (its process, so subagents and /clear included) without pace holds until it closes or
            # /pacing on; a new CLI starts off (M.ORCH-T5772, --new-clis-paced). A bare /pacing says which, answered here unsent (M.ORCH-T483).
            # The stop at the window's target and the weekly stop hold either way.
            if re.match(r"/pacing\b", prompt):
                pid = my_pid()
                arg = prompt[len("/pacing"):].strip()
                mark = DIR / ("unthrottled-" + str(pid)) if pid else None
                if mark is not None and arg == "off":
                    mark.write_text(now)
                elif mark is not None and arg == "on":
                    if mark.exists():
                        mark.unlink()
                else:
                    if mark is None:
                        why = "Pacing: this CLI's process couldn't be found, so its pacing can't be read or changed."
                    elif mark.exists():
                        why = ("Pacing is off in this CLI: no pace holds, the week's pace line and wind-down included, until it closes or you type "
                               "/pacing on. The stops at this login's cutoffs still apply.")
                    else:
                        why = ("Pacing is on in this CLI: its tool calls are held to the pace, the week's pace line and wind-down "
                               "included. /pacing off lifts the holds until it closes.")
                    if arg:
                        why = "/pacing takes on or off; nothing changed. " + why
                    activity_record("claude", data, "Stop")  # answered unsent (M.ORCH-T961)
                    print(json.dumps({"decision": "block", "reason": why}))
                    sys.exit(0)
            # Each turn starts knowing how many subagents the pace allows right now, and whether the window is at its stop.
            s = orchestrator_status()
            notes = [n for n in (s.get("subagent_note"), s.get("stop_note")) if n]
            # Short of RAM, said paced or not (M.ORCH-T1498); paced, the subagent note already is it.
            if s.get("memory_note") and s.get("memory_note") not in notes:
                notes.append(s.get("memory_note"))
            if CROSSREPO_NOTE[0]:
                notes.append(CROSSREPO_NOTE[0])
            if ALLOCATE_NOTE[0]:
                notes.append(ALLOCATE_NOTE[0])
            if split_note:
                notes.append(split_note)
            notes.extend(take_nudges(paced))
            # Safety net for the ticket-per-request rule (MAT-T58, M.ORCH-T843): a genuinely typed prompt (not a slash command, not
            # a system or task notification, which Claude Code delivers as <tag>...) in a MindAttic repo says to file its ticket first.
            try:
                if typed and not typed.startswith(("/", "<")) and repo_of(data.get("cwd") or "") and not re.search(r"[A-Z][A-Za-z.]*-T\d+", typed):
                    notes.append("If this is a new task with no ticket yet, file its ticket first (tickets ticket new) before any work.")
            except Exception:
                pass
            # The images pasted into it, kept for good and to be linked from its ticket (M.ORCH-T1117).
            images = save_images(typed, sid, data.get("cwd"))
            if images:
                notes.append(images)
            out ={"hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": " ".join(notes)}} if notes else {}
            # A typed /allocate on while allocation is paused globally (M.ORCH-T1491): told to you as well, not only to the model.
            if command and ALLOCATE_NOTE[0] and ALLOCATE_RESUME in ALLOCATE_NOTE[0]:
                out["systemMessage"] = "[Orchestrator] /allocate is recorded here, but allocation is paused globally: " + ALLOCATE_RESUME + "."
            # A CLI that started before its SessionStart hook was registered is checked on its first prompt instead, and told
            # only when it's billing the key rather than the claude.ai login (M.ORCH-T434).
            # After a /login to another account the line from its start names the old one: the first prompt since says the new
            # line, once (M.ORCH-T486). A state from before the account was recorded beside the line just records it.
            signed = None
            try:
                config = claude_config()
                signed = None if config is None else (config_account(config) or "")  # None: unreadable, unknown
            except Exception:
                pass
            if "billing" not in state:
                try:
                    _, line, warn = billing_check(data.get("cwd"))
                    state.update(billing=line, billing_warn=warn, billing_account=signed)
                    if warn:
                        out["systemMessage"] = ((out["systemMessage"] + " ") if out.get("systemMessage") else "") + line
                        told = out.setdefault("hookSpecificOutput", {"hookEventName": "UserPromptSubmit", "additionalContext": ""})
                        told["additionalContext"] = (told["additionalContext"] + " " + line).strip()
                except Exception:
                    pass
            elif signed is not None and state.get("billing_account") is None:
                state["billing_account"] = signed
            elif signed is not None and state.get("billing_account") != signed:
                try:
                    auth, line, warn = billing_check(data.get("cwd"))
                    was = state.get("billing")
                    state.update(auth=auth, config_dir=str(PROFILE_DIR or ""), billing=line, billing_warn=warn, billing_account=signed)
                    if line != was:
                        out["systemMessage"] = ((out["systemMessage"] + " ") if out.get("systemMessage") else "") + line
                        told = out.setdefault("hookSpecificOutput", {"hookEventName": "UserPromptSubmit", "additionalContext": ""})
                        told["additionalContext"] = (told["additionalContext"] + " " + line).strip()
                except Exception:
                    pass
            # A dead or stalled daemon is said to you, on every prompt, until it's back (M.ORCH-T167): nothing is paced
            # meanwhile except Claude's own 99% stop.
            down = daemon_down()
            if down is not None:
                out["systemMessage"] = ((out["systemMessage"] + " ") if out.get("systemMessage") else "") + ("MindAttic.Orchestrator hasn't updated the pace for " + str(int(down // 60)) + " min: its daemon "
                    "is stopped or stalled, so agents aren't being paced, the week's pace included (only Claude's own stops still hold: " +
                    ("" if not has_five_hour_window() or ("no_five_hour_window" in globals() and no_five_hour_window()) else"the 5-hour one at " + str(int(five_hour_stop_percent())) + "% and ") +
                    "the weekly one at " + str(int(week_stop_percent())) + "%). "
                    "Start it (or, when it is running, restart it): {{{DaemonExePython}}}")
            if out:
                print(json.dumps(out))
        elif event == "PostToolUse":
            # Its tool ran, so whatever it asked you was answered (M.ORCH-T790).
            touched = state.pop("asking", None) is not None
            state.pop("asking_text", None)
            state.pop("asking_questions", None)
            # A tool ran, so the turn went on: a deciding mark left by a Stop hook cut off at its timeout goes (M.ORCH-T1048).
            if state.pop("deciding", None) is not None:
                touched = True
            # The quicksave /allocate off winds down to: this CLI is wound down (M.ORCH-T572).
            try:
                if QUICKSAVE.search(str((data.get("tool_input") or {}).get("command") or "")):
                    wound_down(my_pid())
            except Exception:
                pass
            # Running `orchestrator next` only asks for work: when it hands out nothing, stopping again is insisting (M.ORCH-T188).
            asked = re.search(r"\borchestrator(?:\.exe)?['\"]?\s+next\b", str((data.get("tool_input") or {}).get("command") or ""))
            if state.get("nudged") and not state.get("worked") and not asked:
                state["worked"] = touched = True  # it carried on after being told to
            # A ticket closed this turn: stopping right after it, with more open, is a stop keep-going catches.
            closed = re.search(r"\b(?:tickets|workflow)(?:\.exe)?['\"]?\s+ticket\s+close\s+['\"]?((?:[A-Z]\.)?[A-Z][A-Z0-9]*-T\d+)",
                               str((data.get("tool_input") or {}).get("command") or ""))
            if closed and closed.group(1) not in state.get("closed", []):
                state["closed"] = state.get("closed", []) + [closed.group(1)]
                touched = True
            if touched:
                try:
                    save(state_file, state)
                except Exception:
                    pass
            # A busy turn (an /allocate run never submits a prompt) takes its nudges here, as the old typed prompt waited in its box.
            said = ([claim_note] if claim_note else []) + take_nudges(paced)
            # No context warning any more: nothing quicksaves, clears or reloads a session for it (2026-10-16), so a turn
            # is never told to stop for its context; Claude's own compaction handles a full one.
            if not said:
                sys.exit(0)
            print(json.dumps({"hookSpecificOutput": {"hookEventName": "PostToolUse", "additionalContext": " ".join(said)}}))
        else:
            sys.exit(0)
        # Every Claude CLI runs this hook, so its last save never raises (M.ORCH-T1048).
        try:
            save(state_file, state)
        except Exception:
            pass
        """.Replace("\r\n", "\n");

    /// <summary>The version-controlled copies of context-gate.py, relative to the workspace root: MindAttic.Agency's
    /// <c>shared/hooks</c> (what Codex, Kimi and agy are wired to, through the mirror) and the mindattic-agent-standard
    /// mirror Agency's sync-workspace-copy.ps1 keeps byte-identical to it.</summary>
    private static readonly string[] SharedContextGateDirs = [@"MindAttic.Agency\shared\hooks", @"mindattic-agent-standard\shared\hooks"];

    /// <summary>The one source of context-gate.py is <see cref="ContextScript"/> here (M.ORCH-T1605): Claude runs what
    /// <see cref="Ensure"/> generates from it, and the shared copies are exports of it, made on purpose by
    /// <c>orchestrator workspace export-context-gate</c> and committed in their own repos. Nothing writes them on its own
    /// (M.ORCH-T1529 rewrote them on every hook install, leaving uncommitted edits in two other repos). The export always
    /// uses the default context percent and keep-going, never this machine's settings, so it's the same file wherever it's
    /// made. Returns each copy's path and whether it differed (written, or with <paramref name="check"/> only compared);
    /// a copy whose folder is missing is left out. Throws on an I/O error, so the caller says so.</summary>
    public static List<(string Path, bool Differed)> ExportSharedContextGate(string workspaceRoot, bool check = false)
    {
        var mine = Tunables;
        string body;
        try
        {
            Tunables = new();
            body = ContextScript(DefaultContextPercent, keepGoing: true);
        }
        finally { Tunables = mine; }
        var result = new List<(string, bool)>();
        foreach (var rel in SharedContextGateDirs)
        {
            var dir = Path.Combine(workspaceRoot, rel);
            if (!Directory.Exists(dir)) continue;
            var path = Path.Combine(dir, ContextScriptName);
            var differs = !File.Exists(path) || File.ReadAllText(path) != body;
            if (differs && !check) WriteReplacing(path, body);
            result.Add((path, differs));
        }
        return result;
    }

    /// <summary>The shared pre-turn pull hook's file name (MindAttic.Agency's <c>shared/hooks</c>, MAT-T572).</summary>
    public const string PreTurnPullName = "pre-turn-pull.py";

    /// <summary>Its hook timeout: the script bounds each of its two git network steps (fetch, then merge) to 20 seconds by
    /// default and always exits 0, so this only stops a hung interpreter; 60s still cut it off on a RAM-pegged machine (M.ORCH-T5473).</summary>
    public const int PreTurnPullTimeoutSeconds = 300;

    /// <summary>The workspace's <see cref="PreTurnPullName"/> (<see cref="AgentStandard"/>, M.ORCH-T3358), or null when neither copy
    /// is there (it isn't registered then).</summary>
    public static string? PreTurnPullScript(string? workspaceRoot)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot)) return null;
        var path = AgentStandard.PathOf(workspaceRoot, Path.Combine("shared", "hooks", PreTurnPullName));
        return File.Exists(path) ? path : null;
    }

    /// <summary>The context percent <see cref="Ensure"/> and the shared export use when none is given.</summary>
    public const int DefaultContextPercent = 80;

    /// <summary>Writes the scripts and registers their hooks when anything is missing or out of date.
    /// Returns what it did, or null when everything was already in place. Throws <see cref="IOException"/> when
    /// <c>settings.json</c> can't be read (it's left alone), so a caller tries again rather than taking the hooks as in place.
    /// <paramref name="transcriptKeepDays"/> above 0 is written as the login's exact <c>cleanupPeriodDays</c>; 0 leaves the
    /// login's own value alone (M.ORCH-T1681). The workspace's shared pre-turn pull hook is registered on UserPromptSubmit too
    /// when <paramref name="workspaceRoot"/> (by default this machine's, for the real <c>~/.claude</c> only) holds it
    /// (M.ORCH-T3358); every per-CLI login's settings.json is derived from this one (<see cref="Sessions.AccountDirs.RefreshSettings"/>).</summary>
    public static string? Ensure(string? claudeDir = null, int contextPercent = DefaultContextPercent, bool keepGoing = true, int transcriptKeepDays = TranscriptKeepDays, string? workspaceRoot = null)
    {
        var dir = claudeDir ?? ClaudeDir;
        Directory.CreateDirectory(dir);
        var did = new List<string>();

        var script = Path.Combine(dir, ScriptName);
        var contextScript = Path.Combine(dir, ContextScriptName);
        Directory.CreateDirectory(Path.Combine(dir, "commands"));
        foreach (var (path, body) in new[]
        {
            // Each body before its stub, so a hook starting in between never imports a missing module.
            (Path.Combine(dir, ModuleName), Script), (script, Stub(ModuleName)),
            (Path.Combine(dir, ContextModuleName), ContextScript(contextPercent, keepGoing)), (contextScript, Stub(ContextModuleName)),
            (Path.Combine(dir, "commands", "pacing.md"), PacingCommand),
            (Path.Combine(dir, "commands", "allocate.md"), AllocateCommand),
            (Path.Combine(dir, "commands", "crossrepo.md"), CrossRepoCommand),
            (Path.Combine(dir, "commands", "org.md"), OrgCommand),
            (Path.Combine(dir, "commands", "organization.md"), OrganizationCommand),
        })
        {
            if (File.Exists(path) && File.ReadAllText(path) == body) continue;
            WriteReplacing(path, body);
            did.Add("wrote " + Path.GetFileName(path));
        }
        did.AddRange(DeleteRetiredCommands(Path.Combine(dir, "commands")));
        if (claudeDir is null && Settings.OrchestratorServer.Configured() is not null && MachineSetup.EnsurePyodbc() is { } pyodbc) did.Add(pyodbc);
        // The version-controlled copies in other repos are never written from here (M.ORCH-T1605): see ExportSharedContextGate.

        var settingsPath = Path.Combine(dir, "settings.json");
        JsonObject? root;
        try { root = File.Exists(settingsPath) ? JsonNode.Parse(File.ReadAllText(settingsPath), documentOptions: StrictKeys) as JsonObject : new JsonObject(); }
        catch (JsonException) { root = null; }
        // Unreadable (mid-rewrite by Claude Code, or broken): someone else's file is left alone, but it's said, not
        // reported as done, so the daemon tries again next tick instead of never registering the hooks (M.ORCH-T376).
        if (root is null)
            throw new IOException($"{settingsPath} isn't a JSON object it can read, so the pace and context gate hooks aren't registered; it's left as it is"
                + (did.Count > 0 ? $" ({string.Join(", ", did)})" : ""));
        bool changed;
        try
        {
            changed = AddHook(root, "PreToolUse", ScriptName, Command(script), HookTimeoutSeconds);
            foreach (var hookEvent in new[] { "PostToolUse", "Stop", "UserPromptSubmit", "SubagentStart", "SubagentStop", "SessionStart", "Notification" })
                changed |= AddHook(root, hookEvent, ContextScriptName, Command(contextScript), ContextHookTimeoutSeconds);
            // A CLI blocked on you (M.ORCH-T790): its permission prompts (Notification, above) and its AskUserQuestion, matched to
            // that one tool so no other tool call starts a second hook process.
            changed |= AddHook(root, "PreToolUse", ContextScriptName, Command(contextScript), ContextHookTimeoutSeconds, AskUserQuestionTool);
            // The shared pre-turn pull (MAT-T572): a stale checkout fast-forwards before the turn starts, so a vanilla claude.exe
            // works on the latest code too. Run from the workspace's own copy, never copied here (M.ORCH-T3358). Only the real
            // ~/.claude defaults to this machine's workspace; a folder given (a test's) gets it only with a workspace given too.
            if (PreTurnPullScript(workspaceRoot ?? (claudeDir is null ? Term.SetupConfig.Current.Workspace : null)) is { } pull)
                changed |= AddHook(root, "UserPromptSubmit", PreTurnPullName, Command(pull), PreTurnPullTimeoutSeconds);
        }
        catch (InvalidDataException e) { throw new IOException($"{settingsPath}: {e.Message}", e); }
        // Claude's own usage reaches the orchestrator only through a statusline redraw; an idle tab redraws on this
        // timer too, so the real percent stays fresh while any tab is open (M.ORCH-T125).
        // Claude Code deletes session transcripts (and their subagents') after cleanupPeriodDays, 30 by default: a crashed
        // CLI is resumed from its transcript, so a longer keep is set (M.ORCH-T843). It's the TranscriptKeepDays setting, written
        // exactly so lowering it really trims the transcripts; 0 leaves the login's own value alone (M.ORCH-T1681).
        if (transcriptKeepDays > 0
            && (root["cleanupPeriodDays"] is not JsonValue keep || !keep.TryGetValue<int>(out var keepDays) || keepDays != transcriptKeepDays))
        {
            root["cleanupPeriodDays"] = transcriptKeepDays;
            changed = true;
        }
        if (root["statusLine"] is JsonObject statusLine && statusLine["refreshInterval"] is null)
        {
            statusLine["refreshInterval"] = Tunables.StatusLineRefreshSeconds;
            changed = true;
        }
        if (changed)
        {
            WriteReplacing(settingsPath, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            did.Add("registered the pace and context gate hooks");
        }
        return did.Count > 0 ? string.Join(", ", did) : null;
    }

    /// <summary>The default days Claude Code keeps session transcripts, written as <c>cleanupPeriodDays</c>; the live value is
    /// <see cref="Settings.OrchestratorSettings.TranscriptKeepDays"/> (M.ORCH-T1681).</summary>
    public const int TranscriptKeepDays = 365;

    /// <summary>Codex CLI's per-user config folder (<c>~/.codex</c>).</summary>
    public static string CodexDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    /// <summary>Gemini CLI's per-user config folder (<c>~/.gemini</c>).</summary>
    public static string GeminiDir { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini");
    /// <summary>Path of the Kimi CLI's <c>config.toml</c>.</summary>
    public static string KimiConfigPath { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".kimi-code", "config.toml");

    /// <summary>
    /// Wires the same <c>pace-gate.py</c> into Codex's, Gemini's and Kimi's own pre-tool-call hook, so the
    /// pacer's hold slows their tool calls too, not just Claude's: Codex's <c>PreToolUse</c> in
    /// <c>~/.codex/hooks.json</c>, Gemini's <c>BeforeTool</c> in <c>~/.gemini/settings.json</c>, Kimi's
    /// <c>PreToolUse</c> in <c>~/.kimi-code/config.toml</c>. The script's own CLI-walk and /pacing off check
    /// only ever match a <c>claude.exe</c> parent, so under Gemini and Kimi it just falls through to the plain
    /// wait on <c>pace_delay_seconds</c>, same as it gives Claude. Codex's runs with <c>codex</c> as its argument and is held
    /// on Codex's own limits instead (<see cref="Budget.ProviderLimitsState"/>, M.ORCH-T5624). Codex still shows its own one-time "hooks
    /// need review" prompt in its TUI before a freshly added hook runs the first time; nothing types through
    /// that for you, since a mis-keyed approval there is worse than leaving it for a click. Returns null
    /// until <see cref="Ensure"/> has written <paramref name="claudeDir"/>'s <c>pace-gate.py</c>.
    /// </summary>
    public static string? EnsureOtherProviders(string? claudeDir = null, string? codexDir = null, string? geminiDir = null, string? kimiConfigPath = null)
    {
        var script = Path.Combine(claudeDir ?? ClaudeDir, ScriptName);
        if (!File.Exists(script)) return null;
        var command = Command(script);
        var did = new List<string>();

        var codexHooks = Path.Combine(codexDir ?? CodexDir, "hooks.json");
        var geminiSettings = Path.Combine(geminiDir ?? GeminiDir, "settings.json");
        if (MergeJsonHook(codexHooks, "PreToolUse", ScriptName, command + " codex", HookTimeoutSeconds) is { } c) did.Add("Codex: " + c);
        if (MergeJsonHook(geminiSettings, "BeforeTool", ScriptName, command, HookTimeoutSeconds * 1000) is { } g) did.Add("Gemini: " + g);
        if (AppendKimiHook(kimiConfigPath ?? KimiConfigPath, command, HookTimeoutSeconds)) did.Add("Kimi: wired PreToolUse into config.toml");
        // Codex's Stop and Gemini's AfterAgent run the context gate too, but it leaves them be: only a Claude CLI that typed
        // /allocate is kept going. With their prompt and finished-tool hooks they keep only an activity record per session
        // (M.ORCH-T964), each a quick write that never fails the CLI. Kimi has no end-of-turn hook at all.
        var contextScript = Path.Combine(claudeDir ?? ClaudeDir, ContextScriptName);
        if (File.Exists(contextScript))
        {
            foreach (var hookEvent in CodexContextEvents)
                if (MergeJsonHook(codexHooks, hookEvent, ContextScriptName, Command(contextScript) + " codex", 10) is { } cs) did.Add("Codex: " + cs);
            foreach (var hookEvent in GeminiContextEvents)
                if (MergeJsonHook(geminiSettings, hookEvent, ContextScriptName, Command(contextScript) + " gemini", 10_000) is { } ga) did.Add("Gemini: " + ga);
        }

        return did.Count > 0 ? string.Join(", ", did) : null;
    }

    /// <summary>Adds <paramref name="hookEvent"/> to the JSON hook file at <paramref name="path"/> (created fresh if
    /// missing), reusing <see cref="AddHook"/>'s idempotent merge; null when already wired in or the file is
    /// someone else's unreadable JSON. A file with comments is edited in place so they survive, or, when that can't be
    /// done reliably (including an odd "hooks" shape <see cref="AddHook"/> won't touch, M.ORCH-T2298), left alone
    /// with a note saying how to add the hook by hand (M.ORCH-T442).</summary>
    private static string? MergeJsonHook(string path, string hookEvent, string scriptName, string command, int timeout)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var text = File.Exists(path) ? File.ReadAllText(path) : null;
        JsonObject? root;
        try { root = text is not null ? JsonNode.Parse(text, documentOptions: CommentedStrictKeys) as JsonObject : new JsonObject(); }
        catch (JsonException) { return null; }
        if (root is null) return null;
        try { if (!AddHook(root, hookEvent, scriptName, command, timeout)) return null; }
        catch (InvalidDataException e)
        {
            return text is not null && CommentedHookSplice.HasComments(text)
                ? CommentedHookSplice.ByHand(Path.GetFileName(path), hookEvent, scriptName, command, timeout)
                : $"{Path.GetFileName(path)}: {e.Message}";
        }
        if (text is not null && CommentedHookSplice.HasComments(text))
        {
            if (CommentedHookSplice.Splice(text, root, hookEvent, scriptName, command, timeout) is not { } spliced)
                return CommentedHookSplice.ByHand(Path.GetFileName(path), hookEvent, scriptName, command, timeout);
            WriteReplacing(path, spliced);
            return $"wired {hookEvent} into {Path.GetFileName(path)}, keeping its comments";
        }
        WriteReplacing(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return $"wired {hookEvent} into {Path.GetFileName(path)}";
    }

    /// <summary>A repeated key (a hand edit; JavaScript keeps the last one) is a JsonException at parse, which the readers catch:
    /// by default JsonNode only throws an ArgumentException on first access, which escaped every daemon tick (M.ORCH-T427).</summary>
    private static readonly JsonDocumentOptions StrictKeys = new() { AllowDuplicateProperties = false };

    /// <summary>Gemini CLI reads its settings.json with comments stripped: one with a // comment was taken as unreadable and
    /// skipped without a word, so Gemini's tool calls ran ungated (M.ORCH-T428). Its comments are kept: see <see cref="CommentedHookSplice"/>.</summary>
    private static readonly JsonDocumentOptions CommentedStrictKeys = new() { AllowDuplicateProperties = false, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Puts <paramref name="text"/> in place whole: a hook started mid-write would run half a script (a SyntaxError
    /// Claude Code shrugs off, so that call goes ungated), and the temp file is this writer's own, so the dashboard and the
    /// daemon registering at once can't move or overwrite each other's.</summary>
    private static void WriteReplacing(string path, string text)
    {
        var temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    /// <summary>Appends a <c>[[hooks]]</c> table to Kimi's <c>config.toml</c> (a plain text append: Kimi's own
    /// config has no JSON equivalent and no library here parses TOML); false when <paramref name="command"/>
    /// is already in the file.</summary>
    private static bool AppendKimiHook(string path, string command, int timeoutSeconds)
    {
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        // A TOML literal string ('...') can't hold an apostrophe (a profile like C:\Users\O'Brien): then it's a basic string,
        // and an entry an earlier version wrote broken that way is mended in place (M.ORCH-T326).
        var value = TomlString(command);
        var broken = $"command = '{command}'";
        if (command.Contains('\'') && existing.Contains(broken, StringComparison.Ordinal))
        {
            WriteReplacing(path, existing.Replace(broken, "command = " + value, StringComparison.Ordinal));
            return true;
        }
        if (existing.Contains(command, StringComparison.Ordinal) || existing.Contains(value, StringComparison.Ordinal)) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var block = $"[[hooks]]\nevent = \"PreToolUse\"\ncommand = {value}\ntimeout = {timeoutSeconds}\n";
        WriteReplacing(path, (existing.Length > 0 ? existing.TrimEnd('\r', '\n') + "\n\n" : "") + block);
        return true;
    }

    /// <summary><paramref name="text"/> as a TOML string: literal ('...') unless it holds an apostrophe, else basic ("...")
    /// with its backslashes and double quotes escaped.</summary>
    internal static string TomlString(string text) =>
        !text.Contains('\'') ? $"'{text}'" : "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    internal static string Command(string script) => $"python \"{script.Replace('\\', '/')}\"";

    /// <summary>Adds a <paramref name="hookEvent"/> entry unless one already runs <paramref name="scriptName"/>; true when it changed <paramref name="root"/>.</summary>
    /// <summary>The tool a CLI asks you a question with: while it waits on your answer it's blocked on you (M.ORCH-T790).</summary>
    public const string AskUserQuestionTool = "AskUserQuestion";

    internal static bool AddHook(JsonObject root, string hookEvent, string scriptName, string command, int timeout, string matcher = "")
    {
        // Someone else's hooks of a shape it doesn't know are left as they are and said, never replaced (M.ORCH-T2298).
        if (root["hooks"] is { } h && h is not JsonObject)
            throw new InvalidDataException($"its \"hooks\" isn't a JSON object, so {scriptName} isn't registered; it's left as it is");
        var hooks = root["hooks"] as JsonObject ?? (JsonObject)(root["hooks"] = new JsonObject());
        if (hooks[hookEvent] is { } e && e is not JsonArray)
            throw new InvalidDataException($"its \"hooks.{hookEvent}\" isn't a JSON array, so {scriptName} isn't registered; it's left as it is");
        var entries = hooks[hookEvent] as JsonArray ?? (JsonArray)(hooks[hookEvent] = new JsonArray());
        foreach (var hook in entries.OfType<JsonObject>().SelectMany(m => (m["hooks"] as JsonArray ?? []).OfType<JsonObject>()))
        {
            if (hook["command"] is JsonValue cv && cv.TryGetValue<string>(out var c) && c.Contains(scriptName, StringComparison.OrdinalIgnoreCase))
            {
                if (c == command && hook["timeout"] is JsonValue tv && tv.TryGetValue<int>(out var t) && t == timeout) return false;
                hook["command"] = command;
                hook["timeout"] = timeout;
                return true;
            }
        }
        entries.Add(new JsonObject
        {
            ["matcher"] = matcher,
            ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = command, ["timeout"] = timeout }),
        });
        return true;
    }
}
