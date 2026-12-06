using System.Text;
using MindAttic.Orchestrator.Term;
using MindAttic.Vault.Credentials;

namespace MindAttic.Orchestrator.Gateway;

/// <summary>The GitHub push webhook's secret (M.ORCH-T3360) from the Vault: token bucket <see cref="GitHubPushWebhook.VaultBucket"/>,
/// entry <see cref="GitHubPushWebhook.VaultEntry"/>, which the owner stores (M.ORCH-T3361). Never logged; a store that can't be read
/// is no secret, so the receiver stays off.</summary>
internal static class GitHubWebhookSecretReader
{
    /// <summary>How long a read is reused, so an unsigned flood doesn't read the Vault per request and a stored secret is seen soon.</summary>
    public static readonly TimeSpan Reuse = TimeSpan.FromMinutes(1);

    /// <summary>The secret as UTF-8 bytes; null when none is stored or it can't be read.</summary>
    public static byte[]? Read(Func<string?>? read = null)
    {
        try
        {
            var value = (read ?? (() => TokenStore.ForBucket(GitHubPushWebhook.VaultBucket).Get(GitHubPushWebhook.VaultEntry)))()?.Trim();
            return string.IsNullOrEmpty(value) ? null : Encoding.UTF8.GetBytes(value);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>A reader that reads again only once <see cref="Reuse"/> has passed since the last read.</summary>
    public static Func<byte[]?> Cached(Func<string?>? read = null, Func<DateTime>? clock = null)
    {
        var gate = new Lock();
        var now = clock ?? (() => DateTime.UtcNow);
        byte[]? secret = null;
        var readAt = DateTime.MinValue;
        return () =>
        {
            lock (gate)
            {
                var at = now();
                if (at - readAt >= Reuse || at < readAt)
                {
                    secret = Read(read);
                    readAt = at;
                }
                return secret;
            }
        };
    }
}
