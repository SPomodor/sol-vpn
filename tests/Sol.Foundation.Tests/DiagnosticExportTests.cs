using System.Text.Json;
using Sol.Core.Diagnostics;
using Sol.Core.Settings;
using Sol.Presentation;

namespace Sol.Foundation.Tests;

public sealed class DiagnosticExportTests
{
    [Fact]
    public void RedactorRemovesNestedCredentialsLinksAndEncodedValues()
    {
        using var json = JsonDocument.Parse("""
            {"proxies":[{"private-key":"private-value+/=","peers":[{"pre-shared-key":"shared-value"}],"uuid":"uuid-value","password":"pass-value"}]}
            """);
        var secrets = DiagnosticRedactor.SensitiveValues(json.RootElement);
        Assert.Equal(4, secrets.Length);
        var raw = string.Join("\n", secrets) + "\n" + Uri.EscapeDataString(secrets[0]) +
            "\nhttps://host/sub/token\nvless://credential@host\nsecret: unexpected-key\nAuthorization: Bearer header-token\npassword=unknown-password";
        var safe = DiagnosticRedactor.Sanitize(raw, secrets);
        foreach (var secret in secrets) { Assert.DoesNotContain(secret, safe);Assert.DoesNotContain(Uri.EscapeDataString(secret), safe); }
        foreach (var value in new[] { "host/sub/token", "credential@host", "unexpected-key", "header-token", "unknown-password" }) Assert.DoesNotContain(value, safe);
    }

    [Fact]
    public async Task ExportCollectsAllComponentsAndUnfilteredJournalWithoutStartingThem()
    {
        using var model = new ShellViewModel(false);
        var prefs = new UserPreferences { ControllerSecret = "controller-private", TelegramSecret = "0123456789abcdef0123456789abcdef" };
        string? copied = null;
        model.ConfigureDiagnostics(text => copied = text, () => prefs, () => "API: не проверен");
        model.Events.Add("mihomo older " + prefs.ControllerSecret);
        model.Events.Insert(0, "zapret newest " + prefs.TelegramSecret);
        model.Events.Add("[tg-proxy] https://private.host/sub/credential");
        model.CopyDiagnosticsCommand.Execute(null);await model.CopyDiagnosticsCommand.Execution;
        Assert.NotNull(copied);
        foreach (var section in new[] { "VPN / mihomo", "zapret2", "Telegram", "GEOSITE / GEOIP", "Подписки, группы и правила", "API: не проверен", "mihomo older", "zapret newest", "[tg-proxy]" }) Assert.Contains(section, copied);
        Assert.DoesNotContain(prefs.ControllerSecret, copied);Assert.DoesNotContain(prefs.TelegramSecret, copied);
        Assert.DoesNotContain("private.host", copied);
        Assert.False(model.Connected);Assert.False(model.ZapretEnabled);Assert.False(model.TelegramProxyRunning);
        Assert.Contains("локальная база недоступна", copied);
        Assert.True(copied.IndexOf("mihomo older", StringComparison.Ordinal) < copied.IndexOf("zapret newest", StringComparison.Ordinal));
    }
}
