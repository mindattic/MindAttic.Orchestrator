namespace MindAttic.Orchestrator.Mesh.Transport;

/// <summary>The client devices a <see cref="RosterBody"/> carries (M.ORCH-T3912): adding, finding and revoking them, each change
/// a new roster version an issuer signs. Deny by default: a device the roster doesn't list, or lists as revoked, is refused.</summary>
public static class ClientRoster
{
    public static IReadOnlyList<ClientDevice> Devices(this RosterBody roster) => roster.Clients ?? [];

    public static ClientDevice? Device(this RosterBody roster, string id) => roster.Devices().FirstOrDefault(d => d.Id == id);

    /// <summary>Whether device <paramref name="id"/> may sign in: listed and not revoked.</summary>
    public static bool Accepts(this RosterBody? roster, string id) => roster?.Device(id) is { IsRevoked: false };

    /// <summary>The next version with <paramref name="device"/> added; null with why when its id is already a device or a member.</summary>
    public static (RosterBody? Roster, string? Problem) WithDevice(this RosterBody roster, ClientDevice device)
    {
        if (roster.Device(device.Id) is { } held) return (null, held.IsRevoked ? $"device {device.Id[..8]} was revoked; pair a new key" : $"device {device.Id[..8]} is already paired");
        if (roster.Member(device.Id) is not null) return (null, "that key is a mesh member's");
        return (roster with { Version = roster.Version + 1, Clients = [.. roster.Devices(), device] }, null);
    }

    /// <summary>The next version with device <paramref name="id"/> revoked by <paramref name="by"/>; it stays listed. Null with why
    /// when it isn't listed or is already revoked.</summary>
    public static (RosterBody? Roster, string? Problem) RevokeDevice(this RosterBody roster, string id, string reason, string by, DateTimeOffset now)
    {
        if (roster.Device(id) is not { } device) return (null, $"the roster lists no device {id}");
        if (device.IsRevoked) return (null, $"device {id[..8]} is already revoked");
        var revoked = device with { RevokedAt = now, RevokedBy = by, RevokeReason = reason };
        return (roster with { Version = roster.Version + 1, Clients = [.. roster.Devices().Select(d => d.Id == id ? revoked : d)] }, null);
    }

    /// <summary>The devices <paramref name="text"/> names: an id prefix of at least 8 characters, or a device name.</summary>
    public static IReadOnlyList<ClientDevice> FindDevices(this RosterBody roster, string text)
    {
        if (text.Length >= 8 && roster.Devices().Where(d => d.Id.StartsWith(text, StringComparison.Ordinal)).ToList() is { Count: > 0 } byId) return byId;
        return roster.Devices().Where(d => string.Equals(d.Name, text, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
