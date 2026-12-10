using System.Runtime.InteropServices;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3936: the OS check and the seam registry.</summary>
[NonParallelizable]
public class PlatformTests
{
    private interface ISeam { string Name { get; } }

    private sealed record Impl(string Name) : ISeam;

    [SetUp]
    public void SetUp() => Platform.Reset();

    [TearDown]
    public void TearDown() => Platform.Reset();

    [TestCase(true, false, OsKind.Windows)]
    [TestCase(false, true, OsKind.MacOs)]
    [TestCase(false, false, OsKind.Linux)]
    public void Detect_names_the_os(bool windows, bool macOs, OsKind expected) =>
        Assert.That(Os.Detect(windows, macOs), Is.EqualTo(expected));

    [Test]
    public void Current_matches_the_runtime() =>
        Assert.That(Os.Current, Is.EqualTo(OperatingSystem.IsWindows() ? OsKind.Windows : OperatingSystem.IsMacOS() ? OsKind.MacOs : OsKind.Linux));

    [TestCase(OsKind.Windows, Architecture.X64, "win-x64")]
    [TestCase(OsKind.MacOs, Architecture.Arm64, "osx-arm64")]
    [TestCase(OsKind.Linux, Architecture.X64, "linux-x64")]
    [TestCase(OsKind.Linux, Architecture.Arm64, "linux-arm64")]
    public void RuntimeId_names_the_build(OsKind os, Architecture cpu, string expected) =>
        Assert.That(Os.RuntimeId(os, cpu), Is.EqualTo(expected));

    [Test]
    public void Get_builds_this_os_implementation_once()
    {
        var built = 0;
        Platform.Register<ISeam>(Os.Current, () => { built++; return new Impl("here"); });
        Platform.Register<ISeam>(Os.Current == OsKind.Linux ? OsKind.Windows : OsKind.Linux, () => new Impl("elsewhere"));

        Assert.That(Platform.Get<ISeam>().Name, Is.EqualTo("here"));
        Assert.That(Platform.Get<ISeam>(), Is.SameAs(Platform.Get<ISeam>()));
        Assert.That(built, Is.EqualTo(1));
    }

    [Test]
    public void For_builds_another_os_implementation()
    {
        Platform.Register<ISeam>(OsKind.MacOs, () => new Impl("mac"));
        Assert.That(Platform.For<ISeam>(OsKind.MacOs).Name, Is.EqualTo("mac"));
    }

    [Test]
    public void A_missing_implementation_names_the_seam_and_os()
    {
        var ex = Assert.Throws<PlatformNotSupportedException>(() => Platform.For<ISeam>(OsKind.Linux));
        Assert.That(ex!.Message, Does.Contain("ISeam").And.Contain("Linux"));
        Assert.That(Platform.Supports<ISeam>(OsKind.Linux), Is.False);
    }

    [Test]
    public void RegisterAll_covers_every_os()
    {
        Platform.RegisterAll<ISeam>(() => new Impl("any"));
        foreach (var os in Enum.GetValues<OsKind>())
            Assert.That(Platform.Supports<ISeam>(os), Is.True);
    }
}
