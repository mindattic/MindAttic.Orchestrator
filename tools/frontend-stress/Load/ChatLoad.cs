using System.Diagnostics;
using System.Globalization;
using System.Net.WebSockets;
using System.Text.Json.Nodes;
using MindAttic.Orchestrator.FrontendStress.Drive;

namespace MindAttic.Orchestrator.FrontendStress.Load;

/// <summary>The fake chats of one load (M.ORCH-T4777): a ChatHost started with --fake keeps its lock, chathost.json, token
/// and chats in the stress folder (M.ORCH-T4775), so load opens stress-chat-N chats on it and leaves a chat driver sending
/// them turns, and load --stop closes them and drains that ChatHost. The real ChatHost is never reached: chatHostFile must be
/// in a stress folder, and a ChatHost listing a chat not marked fake is refused.</summary>
public static class ChatLoad
{
    public const string HostName = "ChatHost";
    public const string TitlePrefix = CliLoad.TabPrefix + "chat-";

    public static string Title(int index) => TitlePrefix + index.ToString(CultureInfo.InvariantCulture);

    public static async Task<int> StartAsync(StressOptions options, TextWriter output)
    {
        var file = options.ChatHostFilePath();
        var timeout = TimeSpan.FromSeconds(options.DriveTimeoutSeconds);
        var pid = LivePid(file);
        if (pid is null)
        {
            var exe = options.ChatHostExePath();
            if (!File.Exists(exe)) throw new IOException($"{exe} is not there");
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--fake");
            start.Environment["MINDATTIC_CHATHOST_FAKE_DELTA_MS"] = options.FakeChatDeltaMs.ToString(CultureInfo.InvariantCulture);
            start.Environment["MINDATTIC_CHATHOST_FAKE_CHUNK"] = options.FakeChatChunkChars.ToString(CultureInfo.InvariantCulture);
            using var started = Process.Start(start) ?? throw new IOException($"{exe} did not start");
            pid = started.Id;
            output.WriteLine($"load: started a fake ChatHost, pid {pid}");
        }
        if (!await DiscoveredAsync(file, pid.Value, timeout))
            throw new IOException($"{file} did not name the fake ChatHost's pid {pid} in {timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} seconds");

        await using var host = await UiHostClient.ConnectAsync(file, timeout, HostName);
        var listed = await ListAsync(host);
        if (listed.Any(c => !c.Fake)) throw new IOException($"the ChatHost of {file} lists chats not marked fake; it is not a fake ChatHost");
        var open = listed.Count(c => c.Title.StartsWith(CliLoad.TabPrefix, StringComparison.Ordinal));
        if (open > 0)
        {
            output.WriteLine($"load: {open} fake {CliLoad.TabPrefix} chats are already open; load --stop closes them");
            return 1;
        }

        var created = new List<string>();
        for (var i = 1; i <= options.Chats; i++)
        {
            var answer = await host.CallAsync("chat.create", new { login = "", cwd = AppContext.BaseDirectory, title = Title(i) });
            if (answer?["chatId"]?.GetValue<string>() is { } chatId) created.Add(chatId);
            else output.WriteLine($"load: {Title(i)} was not created");
        }

        listed = await ListAsync(host);
        var fake = created.Count(id => listed.Any(c => c.Id == id && c.Fake));
        if (fake < created.Count) output.WriteLine($"load: {created.Count - fake} created chats are not listed as fake");
        if (fake > 0) StartDriver(options);
        output.WriteLine($"load: {fake} of {options.Chats} fake chats open{(fake > 0 ? ", the chat driver sending them turns" : "")}");
        return fake == options.Chats ? 0 : 1;
    }

    public static async Task<int> StopAsync(StressOptions options, TextWriter output)
    {
        var file = options.ChatHostFilePath();
        var timeout = TimeSpan.FromSeconds(options.DriveTimeoutSeconds);
        var lockFile = LockFile(file);
        if (LivePid(file) is null)
        {
            output.WriteLine("load: no fake ChatHost is running");
            return 0;
        }

        JsonNode? drained;
        await using (var host = await UiHostClient.ConnectAsync(file, timeout, HostName))
        {
            var listed = await ListAsync(host);
            if (listed.Any(c => !c.Fake)) throw new IOException($"the ChatHost of {file} lists chats not marked fake; it is not drained");
            foreach (var chat in listed) await host.CallAsync("chat.close", new { chatId = chat.Id });
            drained = await host.CallAsync("chathost.drain", new { timeoutMs = (int)(timeout.TotalMilliseconds / 2) });
            output.WriteLine($"load: closed {listed.Count} fake chats");
        }
        if (drained?["drained"]?.GetValue<bool>() != true)
        {
            output.WriteLine($"load: the fake ChatHost is still busy: {drained?["turnsRunning"]} turns running, {drained?["heldMessages"]} messages held");
            return 1;
        }

        var until = DateTime.UtcNow + timeout;
        while (LivePid(file) is not null && DateTime.UtcNow < until) await Task.Delay(200);
        var gone = LivePid(file) is null;
        output.WriteLine(gone ? "load: the fake ChatHost drained and stopped" : $"load: the fake ChatHost drained but {lockFile} is still held");
        return gone ? 0 : 1;
    }

    /// <summary>The harness's fake chats the ChatHost lists, open ones only.</summary>
    internal static async Task<List<(string Id, string Title, string State, bool Fake)>> ListAsync(UiHostClient host)
    {
        var found = new List<(string, string, string, bool)>();
        foreach (var chat in await host.CallAsync("chat.list", new { }) as JsonArray ?? [])
            if (chat?["chatId"]?.GetValue<string>() is { } id)
                found.Add((id, chat["title"]?.GetValue<string>() ?? "", chat["state"]?.GetValue<string>() ?? "",
                    chat["fake"] is JsonValue fake && fake.TryGetValue<bool>(out var isFake) && isFake));
        return found;
    }

    static string LockFile(string discoveryFile) => Path.Combine(Path.GetDirectoryName(discoveryFile)!, "chathost.lock");

    /// <summary>The pid in the stress folder's chathost.lock while that process lives, else null.</summary>
    static int? LivePid(string discoveryFile)
    {
        try
        {
            if (!int.TryParse(File.ReadAllText(LockFile(discoveryFile)).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) return null;
            using var process = Process.GetProcessById(pid);
            return process.HasExited ? null : pid;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    static async Task<bool> DiscoveredAsync(string file, int pid, TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            try
            {
                if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?["pid"]?.GetValue<int>() == pid) return true;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException) { }
            await Task.Delay(200);
        }
        return false;
    }

    /// <summary>Starts this program's chat-driver verb on its own, with no window, and the chat settings this load runs with.</summary>
    static void StartDriver(StressOptions options)
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "frontend-stress.exe");
        var start = File.Exists(exe) ? new ProcessStartInfo(exe) : new ProcessStartInfo("dotnet");
        if (!File.Exists(exe)) start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "frontend-stress.dll"));
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.ArgumentList.Add(ChatDriver.VerbName);
        if (options.SettingsPath is not null) { start.ArgumentList.Add("--settings"); start.ArgumentList.Add(options.SettingsPath); }
        start.ArgumentList.Add("--chat-host-file");
        start.ArgumentList.Add(options.ChatHostFile);
        start.ArgumentList.Add("--chat-turns-per-minute");
        start.ArgumentList.Add(options.ChatTurnsPerMinute.ToString(CultureInfo.InvariantCulture));
        start.ArgumentList.Add("--drive-timeout-seconds");
        start.ArgumentList.Add(options.DriveTimeoutSeconds.ToString(CultureInfo.InvariantCulture));
        using var _ = Process.Start(start) ?? throw new IOException("the chat driver did not start");
    }

    /// <summary>True for the end of a ChatHost's socket: its close or a broken connection.</summary>
    internal static bool IsGone(Exception e) => e is IOException or WebSocketException or ObjectDisposedException;
}
