using System.Collections.Concurrent;

namespace MindAttic.Orchestrator.Platform;

/// <summary>
/// The registry that hands out each seam's implementation for this OS (M.ORCH-T3936; docs/electron/cross-platform.md, section
/// Plan). A seam registers one factory per <see cref="OsKind"/> it supports, usually from its own static constructor or a
/// module initializer; <see cref="Get{T}"/> builds the one for <see cref="Os.Current"/> once and keeps it. A seam with no
/// implementation for this OS throws <see cref="PlatformNotSupportedException"/> naming the seam and the OS, so a missing port
/// is a clear error, not a silent Windows call.
/// </summary>
public static class Platform
{
    private static readonly ConcurrentDictionary<(Type Seam, OsKind Os), Func<object>> Factories = new();
    private static readonly ConcurrentDictionary<Type, Lazy<object>> Built = new();

    /// <summary>Registers <paramref name="factory"/> as <typeparamref name="T"/>'s implementation on <paramref name="os"/>. A later
    /// registration for the same seam and OS replaces the earlier one, until the seam is first built.</summary>
    public static void Register<T>(OsKind os, Func<T> factory) where T : class =>
        Factories[(typeof(T), os)] = () => factory();

    /// <summary>Registers one factory for every OS (a seam whose implementation is portable).</summary>
    public static void RegisterAll<T>(Func<T> factory) where T : class
    {
        foreach (var os in Enum.GetValues<OsKind>()) Register(os, factory);
    }

    /// <summary>Whether <typeparamref name="T"/> has an implementation on <paramref name="os"/> (this OS when null).</summary>
    public static bool Supports<T>(OsKind? os = null) where T : class => Factories.ContainsKey((typeof(T), os ?? Os.Current));

    /// <summary><typeparamref name="T"/>'s implementation for this OS, built once.</summary>
    public static T Get<T>() where T : class => (T)Built.GetOrAdd(typeof(T), seam => new Lazy<object>(() => Create(seam, Os.Current))).Value;

    /// <summary><typeparamref name="T"/>'s implementation for <paramref name="os"/>, built fresh each call (tests, and code that
    /// plans for another OS, such as the mesh deploy staging a Linux node's files).</summary>
    public static T For<T>(OsKind os) where T : class => (T)Create(typeof(T), os);

    private static object Create(Type seam, OsKind os) =>
        Factories.TryGetValue((seam, os), out var factory)
            ? factory()
            : throw new PlatformNotSupportedException($"{seam.Name} has no implementation on {os}.");

    /// <summary>Forgets every built implementation and registration (tests only).</summary>
    internal static void Reset()
    {
        Factories.Clear();
        Built.Clear();
    }
}
