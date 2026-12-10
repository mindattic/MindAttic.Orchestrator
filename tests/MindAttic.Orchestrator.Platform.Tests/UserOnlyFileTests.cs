using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using MindAttic.Orchestrator.Platform.Files;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Platform.Tests;

/// <summary>M.ORCH-T3952: files only this account may read, on every OS.</summary>
public class UserOnlyFileTests
{
    private string dir = "";

    [SetUp]
    public void SetUp() => dir = Path.Combine(Path.GetTempPath(), "mindattic-useronly-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
    }

    [Test]
    public void WriteAllBytes_writes_and_leaves_no_temp_file()
    {
        var file = Path.Combine(dir, "key");
        UserOnlyFile.WriteAllBytes(file, [1, 2, 3]);
        UserOnlyFile.WriteAllBytes(file, [4, 5]);
        Assert.That(File.ReadAllBytes(file), Is.EqualTo(new byte[] { 4, 5 }));
        Assert.That(File.Exists(file + ".tmp"), Is.False);
    }

    [Test]
    [Platform("Win")]
    [SupportedOSPlatform("windows")]
    public void On_Windows_only_this_user_is_in_the_acl()
    {
        var file = Path.Combine(dir, "key");
        UserOnlyFile.WriteAllBytes(file, [1]);
        var security = new FileInfo(file).GetAccessControl();
        Assert.That(security.AreAccessRulesProtected, Is.True);
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        using var me = WindowsIdentity.GetCurrent();
        Assert.That(rules.Select(r => r.IdentityReference), Is.EqualTo(new[] { me.User }));
        Assert.That(rules[0].FileSystemRights & FileSystemRights.FullControl, Is.EqualTo(FileSystemRights.FullControl));
    }

    [Test]
    [Platform("Linux,MacOsX")]
    [UnsupportedOSPlatform("windows")]
    public void On_Unix_the_file_is_0600_and_the_folder_0700()
    {
        UserOnlyFile.CreateDirectory(dir);
        var file = Path.Combine(dir, "key");
        UserOnlyFile.WriteAllBytes(file, [1]);
        Assert.That(File.GetUnixFileMode(file), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite));
        Assert.That(File.GetUnixFileMode(dir), Is.EqualTo(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute));
    }

    [Test]
    public void Create_refuses_an_existing_file()
    {
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "key");
        File.WriteAllBytes(file, [1]);
        Assert.Throws<IOException>(() => UserOnlyFile.Create(file).Dispose());
    }
}
