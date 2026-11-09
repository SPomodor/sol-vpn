using System.Security.Cryptography;
using System.Text;
using Sol.Core.Settings;
using Sol.Infrastructure.Settings;

namespace Sol.Foundation.Tests;

public sealed class PreferencesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Sol.Foundation.Tests", Guid.NewGuid().ToString("N"));
    private ProtectedPreferencesStore Store => new(_directory);
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RetiredMergePreferenceLoadsWithoutChangingExistingFile(bool merge)
    {
        var saved = Store.Save(new() { SelectedSubscriptionId = "kept-source", TelegramPort = 2443 }, Guid.Empty);
        var path = Path.Combine(_directory, "preferences.dat");
        var entropy = "SOL.preferences.v1"u8.ToArray();
        var plaintext = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
        var json = System.Text.Json.Nodes.JsonNode.Parse(plaintext)!;
        json["Snapshot"]!["Value"]!["MergeSubscriptions"] = merge;
        CryptographicOperations.ZeroMemory(plaintext);
        var legacy = ProtectedData.Protect(Encoding.UTF8.GetBytes(json.ToJsonString()), entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(path, legacy);
        var loaded = Store.Load();
        Assert.Equal(saved, loaded);Assert.Equal(legacy, File.ReadAllBytes(path));
        Assert.False(loaded.Value.LegacyMergeSubscriptions);
        Store.Save(loaded.Value, loaded.Revision);
        plaintext = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
        try { Assert.DoesNotContain("MergeSubscriptions", Encoding.UTF8.GetString(plaintext)); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    [Fact]
    public void StartupDefaultsAreOnButExplicitOptOutSurvivesReload()
    {
        var initial = Store.Load();
        Assert.True(initial.Value.StartInterfaceInTray);Assert.True(initial.Value.RestoreVpnAfterRestart);
        Assert.False(initial.Value.VpnWasConnected);
        Assert.True(initial.Value.RestoreTelegramAfterRestart);Assert.True(initial.Value.RestoreZapretAfterRestart);
        Assert.False(initial.Value.TelegramWasRunning);Assert.False(initial.Value.ZapretWasRunning);Assert.False(initial.Value.SuspendTelegramRules);
        Store.Save(initial.Value with { StartInterfaceInTray = false, RestoreVpnAfterRestart = false }, initial.Revision);
        Assert.False(Store.Load().Value.StartInterfaceInTray);Assert.False(Store.Load().Value.RestoreVpnAfterRestart);
    }

    [Fact]
    public void SettingsSurviveNewStoreInstanceWithoutPlaintextSecrets()
    {
        var first = Store.Load();
        var value = new UserPreferences { ControllerSecret = "private-api-token-123", PingTimeoutMs = 7000, PingMode = ServerPingMode.Mihomo, SelectedSubscriptionId = "source-remembered", RestoreVpnAfterRestart = true, VpnWasConnected = true };
        var saved = Store.Save(value, first.Revision);
        var loaded = Store.Load();
        Assert.Equal(saved, loaded);
        Assert.NotEqual(Guid.Empty, loaded.Revision);
        Assert.DoesNotContain(value.ControllerSecret, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_directory, "preferences.dat"))));
        Assert.DoesNotContain(value.ControllerSecret, value.ToString());
        Assert.DoesNotContain(value.ControllerSecret, saved.ToString());
    }

    [Fact]
    public void StaleWriterCannotReplaceCommittedSettings()
    {
        var stale = Store.Load();
        var latest = Store.Save(new() { PingTimeoutMs = 6000 }, stale.Revision);
        Assert.Throws<PreferencesConflictException>(() => Store.Save(new() { PingTimeoutMs = 8000 }, stale.Revision));
        Assert.Equal(latest, Store.Load());
    }

    [Fact]
    public void FailedValidationPreservesCurrentFile()
    {
        var saved = Store.Save(new(), Guid.Empty);
        var before = File.ReadAllBytes(Path.Combine(_directory, "preferences.dat"));
        Assert.Throws<ArgumentException>(() => Store.Save(new() { ControllerPort = 0 }, saved.Revision));
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(_directory, "preferences.dat")));
    }

    [Fact]
    public void BackupContainsPreviousCommittedSettings()
    {
        var first = Store.Save(new() { PingTimeoutMs = 6000 }, Guid.Empty);
        Store.Save(first.Value with { PingTimeoutMs = 8000 }, first.Revision);
        var path = Path.Combine(_directory, "preferences.dat");
        File.Copy(path + ".bak", path, overwrite: true);
        Assert.Equal(first, Store.Load());
    }

    [Fact]
    public void CorruptionIsNotSilentlyResetOrOverwritten()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "preferences.dat");
        byte[] corrupt = [1, 2, 3, 4];
        File.WriteAllBytes(path, corrupt);
        Assert.Throws<CryptographicException>(() => Store.Load());
        Assert.Throws<CryptographicException>(() => Store.Save(new(), Guid.Empty));
        Assert.Equal(corrupt, File.ReadAllBytes(path));
    }

    [Fact]
    public void MissingPrimaryWithBackupRequiresExplicitRecovery()
    {
        var first = Store.Save(new(), Guid.Empty);
        Store.Save(new(), first.Revision);
        File.Delete(Path.Combine(_directory, "preferences.dat"));
        Assert.Throws<InvalidDataException>(() => Store.Load());
        Assert.Throws<InvalidDataException>(() => Store.Save(new(), Guid.Empty));
    }

    [Fact]
    public void UnknownSchemaCannotBeOverwritten()
    {
        Directory.CreateDirectory(_directory);
        var data = ProtectedData.Protect("{\"SchemaVersion\":999}"u8.ToArray(), "SOL.preferences.v1"u8.ToArray(), DataProtectionScope.CurrentUser);
        var path = Path.Combine(_directory, "preferences.dat");
        File.WriteAllBytes(path, data);
        Assert.Throws<InvalidDataException>(() => Store.Load());
        Assert.Throws<InvalidDataException>(() => Store.Save(new(), Guid.Empty));
        Assert.Equal(data, File.ReadAllBytes(path));
    }

    [Fact]
    public void ConcurrentStoreDoesNotWriteWithoutLease()
    {
        var first = Store.Save(new(), Guid.Empty);
        using var lease = new FileStream(Path.Combine(_directory, "preferences.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => Store.Save(new(), first.Revision));
    }

    [Fact]
    public void MemoryPreviewStoreUsesSameConflictSemantics()
    {
        var store = new MemoryPreferencesStore();
        var first = store.Load();
        var saved = store.Save(new(), first.Revision);
        Assert.Throws<PreferencesConflictException>(() => store.Save(new(), first.Revision));
        Assert.Equal(saved, store.Load());
    }

    [Theory]
    [InlineData("file:///C:/secret")]
    [InlineData("https://user:password@example.org")]
    [InlineData("not-a-url")]
    public void ProbeTargetRejectsUnsupportedSchemesAndCredentials(string url) =>
        Assert.Throws<ArgumentException>(() => (new UserPreferences { PingUrl = url }).Validate());

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
