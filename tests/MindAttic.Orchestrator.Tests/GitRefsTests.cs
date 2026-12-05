using MindAttic.Orchestrator.Scheduling;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>M.ORCH-T2970: main-line refs read from the ref files, over repos built with real git.</summary>
[TestFixture]
public class GitRefsTests
{
    private string dir = "";
    private string origin = "", repo = "";

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-gitrefs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        origin = Path.Combine(dir, "origin.git");
        repo = Path.Combine(dir, "repo");
        Git(dir, "init", "-q", "--bare", "-b", "main", origin);
        Git(dir, "clone", "-q", origin, repo);
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
        Git(repo, "add", ".");
        Git(repo, "-c", "user.email=t@t", "-c", "user.name=t", "commit", "-qm", "init");
        Git(repo, "push", "-q", "origin", "HEAD:main");
        Git(repo, "remote", "set-head", "origin", "main");
    }

    [TearDown]
    public void TearDown()
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
    }

    [Test]
    public void A_loose_ref_is_read_from_its_file()
    {
        Assert.That(File.Exists(Path.Combine(repo, ".git", "refs", "remotes", "origin", "main")), "precondition: loose");
        Assert.That(GitRefs.TryResolve(repo, "refs/remotes/origin/main", out var sha), Is.True);
        Assert.That(sha, Is.EqualTo(RevParse(repo, "refs/remotes/origin/main")));
    }

    [Test]
    public void A_packed_ref_is_read_from_packed_refs()
    {
        Git(repo, "pack-refs", "--all");
        Assert.That(File.Exists(Path.Combine(repo, ".git", "refs", "remotes", "origin", "main")), Is.False, "precondition: packed");
        Assert.That(GitRefs.TryResolve(repo, "refs/remotes/origin/main", out var remote), Is.True);
        Assert.That(remote, Is.EqualTo(RevParse(repo, "refs/remotes/origin/main")));
        Assert.That(GitRefs.TryResolve(repo, "refs/heads/main", out var local), Is.True);
        Assert.That(local, Is.EqualTo(RevParse(repo, "refs/heads/main")));
    }

    [Test]
    public void A_symbolic_HEAD_is_followed()
    {
        Assert.That(GitRefs.TryResolve(repo, "HEAD", out var sha), Is.True);
        Assert.That(sha, Is.EqualTo(RevParse(repo, "HEAD")));
        Assert.That(GitRefs.TryMainline(repo, out var mainline), Is.True);
        Assert.That(mainline, Is.EqualTo("main"));
        Assert.That(Dispatcher.Mainline(repo), Is.EqualTo("main"));
    }

    [Test]
    public void A_worktree_reads_through_its_gitdir_file_to_the_common_dir()
    {
        var tree = Path.Combine(dir, "tree");
        Git(repo, "worktree", "add", "-q", "--detach", tree);
        Git(repo, "pack-refs", "--all");
        Assert.That(File.ReadAllText(Path.Combine(tree, ".git")), Does.StartWith("gitdir:"), "precondition: .git is a file");
        Assert.That(GitRefs.TryResolve(tree, "refs/remotes/origin/main", out var remote), Is.True);
        Assert.That(remote, Is.EqualTo(RevParse(repo, "refs/remotes/origin/main")));
        Assert.That(GitRefs.TryResolve(tree, "HEAD", out var head), Is.True);
        Assert.That(head, Is.EqualTo(RevParse(tree, "HEAD")));
        Assert.That(GitRefs.TryMainline(tree, out var mainline), Is.True);
        Assert.That(mainline, Is.EqualTo("main"));
    }

    [Test]
    public void A_missing_ref_is_decided_as_missing_and_a_folder_without_git_is_left_to_git()
    {
        Assert.That(GitRefs.TryResolve(repo, "refs/remotes/origin/nope", out var sha), Is.True);
        Assert.That(sha, Is.Null);
        Assert.That(GitRefs.TryResolve(dir, "refs/remotes/origin/main", out _), Is.False);
        Assert.That(GitRefs.TryMainline(dir, out _), Is.False);
    }

    [Test]
    public void A_renamed_default_branch_is_followed_past_the_cache()
    {
        Assert.That(GitRefs.TryMainline(repo, out var before), Is.True);
        Assert.That(before, Is.EqualTo("main"));
        Git(repo, "push", "-q", "origin", "HEAD:trunk");
        Git(repo, "fetch", "-q", "origin");
        Git(repo, "remote", "set-head", "origin", "trunk");
        File.SetLastWriteTimeUtc(Path.Combine(repo, ".git", "refs", "remotes", "origin", "HEAD"), DateTime.UtcNow.AddMinutes(1));
        Assert.That(GitRefs.TryMainline(repo, out var after), Is.True);
        Assert.That(after, Is.EqualTo("trunk"));
    }

    private static string RevParse(string where, string refName)
    {
        var (code, output) = Dispatcher.Git(where, "rev-parse", "--verify", refName);
        Assert.That(code, Is.EqualTo(0), output);
        return output.Trim();
    }

    private static void Git(string where, params string[] args)
    {
        var (code, output) = Dispatcher.Git(where, args);
        Assert.That(code, Is.EqualTo(0), $"git {string.Join(' ', args)}: {output}");
    }
}
