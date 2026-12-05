using MindAttic.Orchestrator.Settings;
using MindAttic.Vault.Settings;
using NUnit.Framework;

namespace MindAttic.Orchestrator.Tests;

/// <summary>Settings reads are cached by what they were read from (M.ORCH-T2973): the synced row's <c>written_at</c>, the Vault
/// file's time and length, and Vault Global. A write through the store, a write by another process, a Vault edit and a settings
/// change said on the app bus each take effect on the very next load. Each test has its own scratch database
/// (<see cref="OrchestratorDbPerTestAttribute"/>) and Vault folder.</summary>
public sealed class SettingsCacheTests
{
    private string dir = "";
    private string storeDir = "";
    private JsonSettingsStore<OrchestratorVaultSettings> vault = null!;

    [SetUp]
    public void SetUp()
    {
        dir = Path.Combine(Path.GetTempPath(), "orch-settings-cache-" + Guid.NewGuid().ToString("N"));
        storeDir = Path.Combine(dir, "store");
        vault = new JsonSettingsStore<OrchestratorVaultSettings>(Path.Combine(dir, "vault", OrchestratorVaultSettings.AppId));
        JsonStore.ForgetSettings();
    }

    [TearDown]
    public void TearDown()
    {
        JsonStore.ForgetSettings();
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private JsonStore Store() => new(storeDir, vault: vault);

    /// <summary>Changes the settings row behind the store's back, as no writer does: the stamp is left as it was.</summary>
    private static void PokeRow(JsonStore store, string name, string json, bool stamp) => store.Db.Write((connection, tx) =>
    {
        Sql.Run(connection, tx, "UPDATE settings SET value = @value WHERE name = @name;", ("@name", name), ("@value", json));
        if (stamp)
            Sql.Run(connection, tx, "UPDATE state SET written_at = written_at + 1 WHERE name = @name;", ("@name", JsonStore.VaultSyncedName));
    }, dump: false);

    private JsonStore Saved(int warnPercent)
    {
        var store = Store();
        store.SaveSettings(store.LoadSettings() with { WarnPercent = warnPercent });
        Assert.That(store.LoadSettings().WarnPercent, Is.EqualTo(warnPercent));
        return store;
    }

    [Test]
    public void A_second_load_comes_from_the_cache_while_nothing_it_was_read_from_changed()
    {
        var store = Saved(70);
        PokeRow(store, nameof(OrchestratorSettings.WarnPercent), "85", stamp: false);
        Assert.That(Store().LoadSettings().WarnPercent, Is.EqualTo(70), "unchanged stamp: the cached read");
        JsonStore.ForgetSettings();
        Assert.That(Store().LoadSettings().WarnPercent, Is.EqualTo(85), "forgotten: read afresh");
    }

    [Test]
    public void A_write_by_another_process_is_read_on_the_next_load()
    {
        var store = Saved(70);
        PokeRow(store, nameof(OrchestratorSettings.WarnPercent), "85", stamp: true);
        Assert.That(Store().LoadSettings().WarnPercent, Is.EqualTo(85));
    }

    [Test]
    public void A_write_through_the_store_is_read_on_the_next_load()
    {
        var store = Saved(70);
        store.UpdateSettings(s => s with { WarnPercent = 75 });
        Assert.That(Store().LoadSettings().WarnPercent, Is.EqualTo(75));
        Store().SaveSettings(store.LoadSettings() with { WarnPercent = 80 });
        Assert.That(store.LoadSettings().WarnPercent, Is.EqualTo(80));
    }

    [Test]
    public void A_vault_edit_is_read_on_the_next_load()
    {
        var store = Saved(70);
        var values = vault.Load() ?? new OrchestratorVaultSettings();
        values.WarnPercent = 100;
        vault.Save(values);
        Assert.That(store.LoadSettings().WarnPercent, Is.EqualTo(100));
    }

    [Test]
    public void Each_load_gets_its_own_copy()
    {
        var store = Saved(70);
        store.LoadSettings().Reservations["changed-by-a-caller"] = 1;
        Assert.That(store.LoadSettings().Reservations, Does.Not.ContainKey("changed-by-a-caller"));
    }

    [Test]
    public void TryLoadSettings_reads_the_cached_settings_as_read()
    {
        var store = Saved(70);
        Assert.That(store.TryLoadSettings(out var s), Is.True);
        Assert.That(s.WarnPercent, Is.EqualTo(70));
        Assert.That(store.LoadSettingsToChange().WarnPercent, Is.EqualTo(70));
    }
}
