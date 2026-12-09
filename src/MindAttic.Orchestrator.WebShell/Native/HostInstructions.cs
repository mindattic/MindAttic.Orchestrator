using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace MindAttic.Orchestrator.WebShell.Native;

/// <summary>
/// Carries out the HostInstruction a cmd.* hands back (carry_out), with the checks the Tauri app's native.rs and Electron
/// main make before anything is opened or started: a file is a whole path, and a ticket kind starts only Tickets Desktop by
/// its whole path.
/// </summary>
internal static class HostInstructions
{
    /// <summary>The program a ticket instruction may start; nothing else is started.</summary>
    private const string TicketsDesktopExe = "MindAttic.Tickets.Desktop.exe";

    internal const string NotAnInstruction = "Not a host instruction.";
    internal const string NoTicketsLaunch = "Tickets Desktop's location didn't come with the instruction.";

    internal abstract record HostAction
    {
        public sealed record Open(string Path) : HostAction;
        public sealed record Reveal(string Path) : HostAction;
        public sealed record Start(string Program, IReadOnlyList<string> Arguments) : HostAction;
    }

    /// <summary>Carries out <paramref name="raw"/>; answers why it couldn't, or null once done.</summary>
    public static string? CarryOut(JsonElement? raw, string platform)
    {
        var action = ActionOf(raw, platform, out var refusal);
        return action is null ? refusal : Perform(action);
    }

    /// <summary>What <paramref name="raw"/> asks for, or null with why it isn't carried out.</summary>
    internal static HostAction? ActionOf(JsonElement? raw, string platform, out string refusal)
    {
        refusal = NotAnInstruction;
        if (raw is not { ValueKind: JsonValueKind.Object } instruction) return null;
        var kind = TextOf(instruction, "kind");
        var target = TextOf(instruction, "target");
        if (kind is null || target is null) return null;
        switch (kind)
        {
            case "openFile":
            case "revealFile":
                if (!WholePath.Is(target))
                {
                    refusal = $"Not a whole path: {target}";
                    return null;
                }
                return kind == "revealFile" ? new HostAction.Reveal(target) : new HostAction.Open(target);
            case "openTicket":
            case "openTicketsApp":
            case "openRoadmap":
                refusal = NoTicketsLaunch;
                return instruction.TryGetProperty("launch", out var launch) ? LaunchOf(launch) : null;
            default:
                refusal = $"The {platform} app can't carry out {kind} yet.";
                return null;
        }
    }

    /// <summary>Tickets Desktop's whole path and its arguments from an instruction's <c>launch</c>, or null for anything else.</summary>
    private static HostAction.Start? LaunchOf(JsonElement launch)
    {
        if (launch.ValueKind != JsonValueKind.Object) return null;
        var program = TextOf(launch, "program");
        if (program is null || !WholePath.Is(program)
            || !string.Equals(Path.GetFileName(program.Replace('/', '\\')), TicketsDesktopExe, StringComparison.OrdinalIgnoreCase))
            return null;
        if (!launch.TryGetProperty("arguments", out var arguments) || arguments.ValueKind != JsonValueKind.Array) return null;
        var args = new List<string>();
        foreach (var argument in arguments.EnumerateArray())
        {
            if (argument.ValueKind != JsonValueKind.String) return null;
            args.Add(argument.GetString()!);
        }
        return new HostAction.Start(program, args);
    }

    private static string? TextOf(JsonElement value, string name) =>
        value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;

    private static string? Perform(HostAction action)
    {
        switch (action)
        {
            case HostAction.Open open:
                return Started(new ProcessStartInfo(open.Path) { UseShellExecute = true });
            case HostAction.Reveal reveal:
                var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
                explorer.ArgumentList.Add($"/select,{reveal.Path}");
                return Started(explorer);
            case HostAction.Start start:
                if (!File.Exists(start.Program)) return $"Tickets Desktop not found at {start.Program} (run MindAttic.Tickets/run.ps1).";
                var tickets = new ProcessStartInfo(start.Program) { UseShellExecute = false };
                foreach (var argument in start.Arguments) tickets.ArgumentList.Add(argument);
                return Started(tickets);
            default:
                return NotAnInstruction;
        }
    }

    /// <summary>Starts <paramref name="info"/> with nothing attached to it; null once started, else why not.</summary>
    internal static string? Started(ProcessStartInfo info)
    {
        try
        {
            Process.Start(info)?.Dispose();
            return null;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            return $"Windows couldn't start {info.FileName} ({e.Message}).";
        }
    }
}

/// <summary>A whole drive or UNC path of at most 1024 UTF-16 units with no control characters, as native.rs takes it.</summary>
internal static class WholePath
{
    public static bool Is(string path) => path.Length <= 1024 && IsAbsolute(path) && !path.Any(c => c < ' ');

    private static bool IsSeparator(char c) => c is '\\' or '/';

    private static bool IsAbsolute(string path)
    {
        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && IsSeparator(path[2])) return true;
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        var share = path[2..];
        var split = share.IndexOfAny(['\\', '/']);
        if (split <= 0) return false;
        var rest = share[(split + 1)..];
        return rest.Length > 0 && !IsSeparator(rest[0]);
    }
}
