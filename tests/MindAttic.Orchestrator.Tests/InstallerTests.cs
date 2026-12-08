using MindAttic.Orchestrator.Settings;
using MindAttic.Orchestrator.Setup;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

public sealed class InstallerTests
{
    private int _taskEnds;
    private readonly List<string> _daemonStarts = [];

    // M.ORCH-T2007: Install() ends the real legacy task and can start a real daemon; neither may happen from a test run.
    [SetUp]
    public void StubMachineWideSideEffects()
    {
        _taskEnds = 0;
        _daemonStarts.Clear();
        Installer.EndLegacyTask = () => _taskEnds++;
        Installer.StartDaemonHook = _daemonStarts.Add;
        LegacyExeMigration.Find = () => ([], []);
    }

    [TearDown]
    public void RestoreMachineWideSideEffects()
    {
        Installer.EndLegacyTask = Installer.DefaultEndLegacyTask;
        Installer.StartDaemonHook = Installer.DefaultStartDaemon;
        LegacyExeMigration.Find = LegacyExeMigration.DefaultFind;
    }

    [Test]
    public void The_daemon_is_started_from_the_exe_with_the_daemon_arg_and_no_window()
    {
        // M.ORCH-T475: Scheduler's Orchestrator.Daemon job starts it at logon; the exe only starts one itself after an upgrade.
        var psi = Installer.DaemonStartInfo(@"C:\Apps\Mind & Attic\MindAttic.Orchestrator.Wpf.exe");
        Assert.That(psi.FileName, Is.EqualTo(@"C:\Apps\Mind & Attic\MindAttic.Orchestrator.Wpf.exe"));
        Assert.That(psi.ArgumentList, Is.EqualTo(new[] { Installer.DaemonArg }));
        Assert.That(psi.WorkingDirectory, Is.EqualTo(@"C:\Apps\Mind & Attic"));
        Assert.That(psi.CreateNoWindow, Is.True);
    }

    [Test]
    public void The_shortcuts_open_the_redeploying_launcher_when_a_checkout_wrote_one_and_the_exe_otherwise()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"orch-shortcut-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var exe = Path.Combine(dir, Installer.ExeName);
            Assert.That(Installer.ShortcutTarget(exe), Is.EqualTo(exe), "a drag-and-drop install has no launcher");
            File.WriteAllText(Path.Combine(dir, Installer.LauncherName), "@echo off");
            Assert.That(Installer.ShortcutTarget(exe), Is.EqualTo(Path.Combine(dir, Installer.LauncherName)));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void The_installed_gateway_is_the_newest_version_folder_and_a_plain_Gateway_folder_is_not_one()
    {
        // M.ORCH-T967: GatewaySupervisor resolves the exe like TermHostInstalls does.
        var dir = Path.Combine(Path.GetTempPath(), $"orch-gw-{Guid.NewGuid():N}");
        try
        {
            var root = MindAttic.Orchestrator.Term.GatewayInstalls.Root(dir);
            foreach (var v in new[] { "1.0.0-20261001000000", "1.0.1-20261020000000", "1.0.1-20261025000000" })
            {
                Directory.CreateDirectory(Path.Combine(root, v));
                File.WriteAllText(Path.Combine(root, v, MindAttic.Orchestrator.Term.GatewayInstalls.ExeName), "");
            }
            Directory.CreateDirectory(Path.Combine(root, "9.9.9-20269999999999"));   // no exe: not an install
            Assert.That(MindAttic.Orchestrator.Term.GatewayInstalls.ResolveExe(dir),
                Is.EqualTo(Path.Combine(root, "1.0.1-20261025000000", MindAttic.Orchestrator.Term.GatewayInstalls.ExeName)));
            Assert.That(MindAttic.Orchestrator.Term.TermHostInstalls.ResolveExe(dir), Is.Null, "a Gateway folder is never a TermHost");
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (IOException) { } }
    }

    [Test]
    public void No_logon_task_is_registered_any_more()
    {
        // M.ORCH-T475: the task (and its XML) is gone; only its name is kept, to end and delete one an older install left.
        Assert.That(typeof(Installer).GetMethod("TaskXml"), Is.Null);
        Assert.That(Installer.LegacyTaskName, Is.EqualTo(@"\MindAttic\Orchestrator\Orchestrator daemon"));
    }

    [TestCase(@"D:\Projects\MindAttic\MindAttic.Orchestrator\src\MindAttic.Orchestrator.Wpf\bin\Debug\net10.0-windows\MindAttic.Orchestrator.Wpf.exe", true)]
    [TestCase(@"Z:\x\src\MindAttic.Orchestrator.Wpf\obj\Release\net10.0-windows\win-x64\MindAttic.Orchestrator.Wpf.exe", true)]
    [TestCase(@"Z:\Projects\MindAttic.worktrees\MindAttic.Orchestrator\M.ORCH-T200\artifacts\MindAttic.Orchestrator.Wpf.exe", true)]
    [TestCase(@"Z:\Temp\claude\scratchpad\orch-test\MindAttic.Orchestrator.Wpf.exe", true)]
    [TestCase(@"C:\Users\me\Downloads\MindAttic.Orchestrator.Wpf.exe", false)]
    [TestCase(@"R:\Apps\MindAttic.Orchestrator\MindAttic.Orchestrator.Wpf.exe", false)]
    [TestCase(@"Z:\x\src\MindAttic.Orchestrator.Wpf\bin\Debug\net10.0-windows\MindAttic.Orchestrator.Desktop.exe", true)]
    [TestCase(@"R:\Apps\MindAttic.Orchestrator\MindAttic.Orchestrator.Desktop.exe", false)]
    public void Dev_builds_never_install_themselves(string exe, bool dev) =>
        Assert.That(Installer.IsDevBuild(exe, @"Z:\Temp\"), Is.EqualTo(dev));

    [Test]
    public void A_copy_inside_a_git_checkout_or_worktree_is_a_dev_build()
    {
        // M.ORCH-T225: a test build run from a worktree folder self-installed over C:\Apps.
        var root = Path.Combine(Path.GetTempPath(), "orch-dev-" + Guid.NewGuid().ToString("N"));
        try
        {
            var checkout = Path.Combine(root, "Repo");
            var worktree = Path.Combine(root, "Worktree");
            Directory.CreateDirectory(Path.Combine(checkout, ".git"));
            Directory.CreateDirectory(Path.Combine(worktree, "artifacts"));
            File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: elsewhere");
            var notTemp = Path.Combine(root, "not-temp");
            Assert.That(Installer.IsDevBuild(Path.Combine(checkout, "artifacts", Installer.ExeName), notTemp), Is.True, "a checkout's .git folder");
            Assert.That(Installer.IsDevBuild(Path.Combine(worktree, "artifacts", Installer.ExeName), notTemp), Is.True, "a worktree's .git file");
            Assert.That(Installer.IsDevBuild(Path.Combine(root, "Downloads", Installer.ExeName), notTemp), Is.False, "no repo above it: a download");
            Assert.That(Installer.IsDevBuild(Path.Combine(root, "Downloads", Installer.ExeName), root), Is.True, "under the temp folder: a scratch copy");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void A_newer_installed_exe_is_never_replaced_by_an_older_copy()
    {
        var root = Path.Combine(Path.GetTempPath(), "orch-newer-" + Guid.NewGuid().ToString("N"));
        try
        {
            var installer = new Installer(Path.Combine(root, "Apps"));
            var copy = Path.Combine(root, "Downloads", Installer.ExeName);
            Directory.CreateDirectory(installer.InstallDir);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllText(installer.InstalledExe, "installed");
            File.WriteAllText(copy, "copy");
            Assert.That(installer.WhyNotReplace(installer.InstalledExe), Is.Null, "the installed copy itself");

            File.SetLastWriteTimeUtc(installer.InstalledExe, DateTime.UtcNow);
            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddHours(-1));
            Assert.That(installer.WhyNotReplace(copy), Does.Contain("newer"));
            Assert.Throws<IOException>(() => installer.Install(copy));
            Assert.That(File.ReadAllText(installer.InstalledExe), Is.EqualTo("installed"), "the newer install is untouched");

            File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddHours(1));
            Assert.That(installer.WhyNotReplace(copy), Is.Null, "a newer copy upgrades");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void The_old_named_copy_forwards_to_the_new_name_beside_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "orch-forward-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var legacy = Path.Combine(dir, Installer.LegacyExeName);
            var current = Path.Combine(dir, Installer.ExeName);
            File.WriteAllText(legacy, "");
            Assert.That(Installer.ForwardTarget(legacy), Is.Null, "no new-named exe beside it: it runs as itself");
            File.WriteAllText(current, "");
            Assert.That(Installer.ForwardTarget(legacy), Is.EqualTo(current));
            Assert.That(Installer.ForwardTarget(legacy.ToUpperInvariant()), Is.Not.Null, "the name is matched without case");
            Assert.That(Installer.ForwardTarget(current), Is.Null, "the new name never forwards");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void The_headless_daemon_exe_is_installed_beside_the_dashboard_exe()
    {
        // M.ORCH-T1943: InstalledDaemonExe is where every --daemon launch hands off to.
        var installer = new Installer(@"R:\Apps\MindAttic.Orchestrator");
        Assert.That(Installer.DaemonExeName, Is.EqualTo("MindAttic.Orchestrator.Daemon.exe"));
        Assert.That(installer.InstalledDaemonExe, Is.EqualTo(@"R:\Apps\MindAttic.Orchestrator\MindAttic.Orchestrator.Daemon.exe"));
        Assert.That(Path.GetDirectoryName(installer.InstalledDaemonExe), Is.EqualTo(Path.GetDirectoryName(installer.InstalledExe)));
    }

    [Test]
    public void A_daemon_launch_forwards_to_the_headless_exe_beside_it_only_when_it_is_there()
    {
        // M.ORCH-T1943: the dashboard exe and its old-named copy hand --daemon to the daemon exe; without one they run it themselves.
        var dir = Path.Combine(Path.GetTempPath(), "orch-daemon-forward-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var desktop = Path.Combine(dir, Installer.ExeName);
            var legacy = Path.Combine(dir, Installer.LegacyExeName);
            var daemon = Path.Combine(dir, Installer.DaemonExeName);
            File.WriteAllText(desktop, "");
            File.WriteAllText(legacy, "");
            Assert.That(Installer.DaemonForwardTarget(desktop), Is.Null, "an install from before the daemon exe: it runs the daemon itself");

            File.WriteAllText(daemon, "");
            Assert.That(Installer.DaemonForwardTarget(desktop), Is.EqualTo(daemon));
            Assert.That(Installer.DaemonForwardTarget(legacy), Is.EqualTo(daemon), "the old-named copy forwards too");
            Assert.That(Installer.DaemonForwardTarget(daemon), Is.Null, "the daemon exe never forwards to itself");
            Assert.That(Installer.DaemonForwardTarget(daemon.ToUpperInvariant()), Is.Null, "itself, matched without case");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void The_daemon_is_started_from_the_headless_exe_when_it_is_installed()
    {
        // M.ORCH-T1943: DaemonStartInfo starts the daemon exe straight away rather than a dashboard exe that would only forward.
        var dir = Path.Combine(Path.GetTempPath(), "orch-daemon-start-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var desktop = Path.Combine(dir, Installer.ExeName);
            var daemon = Path.Combine(dir, Installer.DaemonExeName);
            File.WriteAllText(desktop, "");
            Assert.That(Installer.DaemonStartInfo(desktop).FileName, Is.EqualTo(desktop), "no daemon exe: the dashboard exe runs it");

            File.WriteAllText(daemon, "");
            var psi = Installer.DaemonStartInfo(desktop);
            Assert.That(psi.FileName, Is.EqualTo(daemon));
            Assert.That(psi.ArgumentList, Is.EqualTo(new[] { Installer.DaemonArg }), "jobs.json's --daemon is passed through");
            Assert.That(psi.WorkingDirectory, Is.EqualTo(dir));
            Assert.That(psi.CreateNoWindow, Is.True);
            Assert.That(Installer.DaemonStartInfo(daemon).FileName, Is.EqualTo(daemon), "started as itself");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void An_install_copies_the_daemon_exe_in_beside_and_leaves_the_installed_one_when_there_is_none_to_copy()
    {
        // M.ORCH-T1944: run.ps1 publishes the daemon exe beside the dashboard exe; a lone drag-and-drop exe has none.
        var root = Path.Combine(Path.GetTempPath(), "orch-daemon-install-" + Guid.NewGuid().ToString("N"));
        try
        {
            var installer = new Installer(Path.Combine(root, "Apps"));
            var publish = Path.Combine(root, "publish");
            var lone = Path.Combine(root, "Downloads");
            Directory.CreateDirectory(publish);
            Directory.CreateDirectory(lone);
            File.WriteAllText(Path.Combine(publish, Installer.ExeName), "desktop v2");
            File.WriteAllText(Path.Combine(publish, Installer.DaemonExeName), "daemon v2");

            installer.Install(Path.Combine(publish, Installer.ExeName), force: true);
            Assert.That(_taskEnds, Is.GreaterThan(0), "the install asked to end the legacy task through the seam, not Windows");
            Assert.That(_daemonStarts, Is.Empty, "a clean install starts no daemon itself");
            Assert.That(File.ReadAllText(installer.InstalledExe), Is.EqualTo("desktop v2"));
            Assert.That(File.ReadAllText(installer.InstalledDaemonExe), Is.EqualTo("daemon v2"), "copied in beside the dashboard exe");
            Assert.That(Installer.DaemonForwardTarget(installer.InstalledExe), Is.EqualTo(installer.InstalledDaemonExe));

            File.WriteAllText(Path.Combine(lone, Installer.ExeName), "desktop v3");
            installer.Install(Path.Combine(lone, Installer.ExeName), force: true);
            Assert.That(File.ReadAllText(installer.InstalledExe), Is.EqualTo("desktop v3"));
            Assert.That(File.ReadAllText(installer.InstalledDaemonExe), Is.EqualTo("daemon v2"), "no daemon exe beside the installer: the installed one is left");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void A_locked_installed_daemon_exe_is_moved_aside_for_the_new_one()
    {
        // M.ORCH-T1944: a running exe can't be overwritten but can be renamed, so a copy it still locks moves it aside first.
        var root = Path.Combine(Path.GetTempPath(), "orch-daemon-locked-" + Guid.NewGuid().ToString("N"));
        try
        {
            var installer = new Installer(Path.Combine(root, "Apps"));
            var publish = Path.Combine(root, "publish");
            Directory.CreateDirectory(installer.InstallDir);
            Directory.CreateDirectory(publish);
            File.WriteAllText(installer.InstalledDaemonExe, "daemon v1");
            File.WriteAllText(Path.Combine(publish, Installer.ExeName), "desktop v2");
            File.WriteAllText(Path.Combine(publish, Installer.DaemonExeName), "daemon v2");

            // Held as a running image holds it: readable and renameable, never writable.
            using (new FileStream(installer.InstalledDaemonExe, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                installer.Install(Path.Combine(publish, Installer.ExeName), force: true);

            Assert.That(File.ReadAllText(installer.InstalledDaemonExe), Is.EqualTo("daemon v2"), "the new build took the name");
            var aside = Directory.GetFiles(installer.InstallDir, Installer.DaemonExeName + ".*.old");
            Assert.That(aside.Select(File.ReadAllText), Is.All.EqualTo("daemon v1"), "only the old build was moved aside");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void An_install_removes_the_old_wpf_exe_files_once_the_new_exe_is_in_and_leaves_the_TermHost_folder()
    {
        // M.ORCH-T3636: an install over a MindAttic.Orchestrator.Desktop.exe install moves it to the Wpf name.
        var root = Path.Combine(Path.GetTempPath(), "orch-legacy-wpf-" + Guid.NewGuid().ToString("N"));
        try
        {
            var installer = new Installer(Path.Combine(root, "Apps"));
            var publish = Path.Combine(root, "publish");
            var termHost = Path.Combine(installer.InstallDir, "TermHost", "1.0.0");
            Directory.CreateDirectory(termHost);
            Directory.CreateDirectory(publish);
            File.WriteAllText(Path.Combine(termHost, "MindAttic.Orchestrator.TermHost.exe"), "termhost");
            foreach (var name in LegacyExeMigration.OldFileNames) File.WriteAllText(Path.Combine(installer.InstallDir, name), "old");
            File.WriteAllText(Path.Combine(publish, Installer.ExeName), "wpf v2");

            installer.Install(Path.Combine(publish, Installer.ExeName), force: true);

            Assert.That(File.ReadAllText(installer.InstalledExe), Is.EqualTo("wpf v2"));
            Assert.That(LegacyExeMigration.OldFileNames.Where(n => File.Exists(Path.Combine(installer.InstallDir, n))), Is.Empty);
            Assert.That(File.Exists(Path.Combine(termHost, "MindAttic.Orchestrator.TermHost.exe")), Is.True, "a TermHost is never touched");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void The_installed_exe_is_the_wpf_name() =>
        // M.ORCH-T3635: the WPF dashboard was MindAttic.Orchestrator.Desktop.exe before.
        Assert.That(Installer.ExeName, Is.EqualTo("MindAttic.Orchestrator.Wpf.exe"));

    [Test]
    public void A_shortcut_with_no_icon_set_is_not_the_same_path_and_does_not_throw()
    {
        // WScript reports an unset IconLocation as ",0": its path part is empty (every shortcut made before M.ORCH-T190).
        var exe = @"R:\Apps\MindAttic.Orchestrator\MindAttic.Orchestrator.Wpf.exe";
        Assert.That(Installer.SamePath(",0".Split(',')[0], exe), Is.False);
        Assert.That(Installer.SamePath("", ""), Is.False);
        Assert.That(Installer.SamePath(exe.ToUpperInvariant(), exe), Is.True);
    }

    [Test]
    public void Installs_to_the_house_folder_unless_a_copy_already_lives_elsewhere()
    {
        var root = Path.Combine(Path.GetTempPath(), "orch-install-" + Guid.NewGuid().ToString("N"));
        var preferred = Path.Combine(root, "Apps");
        var fallback = Path.Combine(root, "Programs");
        try
        {
            Assert.That(Installer.ChooseInstallDir(preferred, fallback), Is.EqualTo(preferred));

            Directory.Delete(preferred);
            Directory.CreateDirectory(fallback);
            File.WriteAllText(Path.Combine(fallback, Installer.ExeName), "");
            Assert.That(Installer.ChooseInstallDir(preferred, fallback), Is.EqualTo(fallback), "an existing install stays where it is");

            // An install still holding only the pre-M.ORCH-T844 name stays where it is too, to be upgraded in place.
            File.Delete(Path.Combine(fallback, Installer.ExeName));
            File.WriteAllText(Path.Combine(fallback, Installer.LegacyExeName), "");
            Assert.That(Installer.ChooseInstallDir(preferred, fallback), Is.EqualTo(fallback), "a legacy-named install stays where it is");
            File.WriteAllText(Path.Combine(fallback, Installer.ExeName), "");

            var installer = new Installer(fallback);
            Assert.That(installer.IsInstalled(Path.Combine(fallback, Installer.ExeName.ToUpperInvariant())), Is.True);
            Assert.That(installer.IsInstalled(@"C:\Users\me\Downloads\" + Installer.ExeName), Is.False);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public void The_workspace_picked_on_first_run_is_the_one_everything_uses()
    {
        var dir = Path.Combine(Path.GetTempPath(), "orch-ws-" + Guid.NewGuid().ToString("N"));
        var store = new JsonStore(dir);
        try
        {
            Assert.That(OrchestratorOptions.Load(store).WorkspaceRoot, Is.EqualTo(MindAttic.Tickets.Workspace.DefaultRoot));
            store.SaveSettings(new OrchestratorSettings { WorkspaceRoot = @"E:\Code" });
            Assert.That(OrchestratorOptions.Load(store).WorkspaceRoot, Is.EqualTo(@"E:\Code"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Test]
    public void An_unreadable_settings_file_names_no_workspace_to_switch_to()
    {
        // M.ORCH-T513: the daemon took an unreadable settings.json's defaults as the workspace, and ran a tick against another one.
        var dir = Path.Combine(Path.GetTempPath(), "orch-ws-" + Guid.NewGuid().ToString("N"));
        var store = new JsonStore(dir);
        try
        {
            Assert.That(OrchestratorOptions.TryLoad(store, out var none), Is.True, "no file yet: the default is the choice");
            Assert.That(none.WorkspaceRoot, Is.EqualTo(MindAttic.Tickets.Workspace.DefaultRoot));
            store.SaveSettings(new OrchestratorSettings { WorkspaceRoot = @"E:\Code" });
            Assert.That((OrchestratorOptions.TryLoad(store, out var picked), picked.WorkspaceRoot), Is.EqualTo((true, @"E:\Code")));
            // Settings that can't be read: a garbled row, as a hand-edited settings.json's typo once was.
            using (var connection = store.Db.Open())
            using (var command = connection.CreateCommand())
            {
                command.CommandText = "UPDATE settings SET value = '\"E:\\\\Code\", oops' WHERE name = 'WorkspaceRoot';";
                command.ExecuteNonQuery();
            }
            Assert.That(OrchestratorOptions.TryLoad(store, out _), Is.False);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }
}
