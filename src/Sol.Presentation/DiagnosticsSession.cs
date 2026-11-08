using System.Runtime.InteropServices;
using System.Text;
using Sol.Core.Diagnostics;
using Sol.Core.Settings;

namespace Sol.Presentation;

public sealed partial class ShellViewModel
{
    private Func<UserPreferences>? _diagnosticPreferences;
    private Func<string>? _diagnosticContext;
    public Command CopyDiagnosticsCommand { get; private set; } = new(_ => { }, () => false);

    public void ConfigureDiagnostics(Action<string> copyText, Func<UserPreferences>? preferences = null, Func<string>? context = null)
    {
        _diagnosticPreferences = preferences;_diagnosticContext = context;
        CopyDiagnosticsCommand = Command.FromAsync(async _ =>
        {
            copyText(await BuildDiagnosticsReportAsync(_lifetime.Token));
            Notice("Диагностика скопирована. Секреты и ссылки скрыты.");
        }, ReportError);
    }

    // Snapshot only: exporting must never start a component or change the network.
    public async Task<string> BuildDiagnosticsReportAsync(CancellationToken token = default)
    {
        var report = new StringBuilder();
        var secrets = new List<string>();
        void Section(string title) => report.AppendLine().AppendLine("=== " + title + " ===");
        void Line(string label, object? value) => report.AppendLine(label + ": " + (value ?? "нет данных"));
        void Read(string title, Action read)
        {
            try { read(); }
            catch (Exception error) { Line(title + " — ошибка чтения", error.Message); }
        }
        report.AppendLine("SOL — диагностический отчёт");
        Line("Время", DateTimeOffset.Now.ToString("O"));
        Line("Версия", typeof(ShellViewModel).Assembly.GetName().Version);
        Line("Среда", $"{RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}; {RuntimeInformation.FrameworkDescription}");
        Line("Демонстрация", _demo);
        report.AppendLine("Текущее состояние и последние результаты проверок. Новые сетевые проверки не запускались.");
        Read("Настройки", () =>
        {
            if (_diagnosticPreferences?.Invoke() is not { } prefs) return;
            secrets.AddRange([prefs.ControllerSecret, prefs.TelegramSecret, prefs.PingUrl]);
            Line("Порты API / прокси", $"{prefs.ControllerPort} / {prefs.MixedPort}");
            Line("Обновление подписок", $"{prefs.AutoRefreshSubscriptions}; интервал {prefs.SubscriptionRefreshMinutes} мин.");
        });
        Read("Системная диагностика", () => report.AppendLine(_diagnosticContext?.Invoke()));

        Section("VPN / mihomo");
        Line("Состояние", _connection?.Snapshot.Phase.ToString() ?? VpnStateTitle);
        Line("Захват", IsTun ? "TUN" : "Системный прокси");
        Line("Маршрутизация", IsGlobal ? "Глобально" : "По правилам");
        Line("Выбранное подключение", SelectedName);Line("Статус", Status);Line("Последняя проверка", Health);
        Read("mihomo", () =>
        {
            Line("Ошибка", _connection?.Snapshot.Error);
            Line("Конфликт системного прокси", _connection?.HasProxyConflict);
            Line("Требуется восстановление прокси", _connection?.HasProxyRecovery);
            if (_connection?.Controller is { } controller) { Line("Активный порт API", controller.Port);secrets.Add(controller.Secret); }
        });
        Line("Проверка задержки", $"{PingMode}; таймаут {PingTimeoutMs} мс");
        foreach (var profile in Profiles) Line("Задержка — " + profile.Name, ServerPing(profile.Id));

        Section("Подписки, группы и правила");
        Line("Объединение подписок", MergeSubscriptions);
        Line("Количество", $"подписки {Subscriptions.Count}; серверы {Profiles.Count}; группы {ProxyGroups.Count}; правила {Rules.Count}; наборы {DomainSets.Count}");
        Read("Каталог", () =>
        {
            if (_catalog is not { } catalog) return;
            foreach (var source in catalog.State.Subscriptions)
            {
                secrets.Add(source.Url);
                Line("Подписка — " + source.Name, $"обновлена {source.UpdatedAt:O}; срок {source.ExpiresAt:O}; серверов {catalog.State.Profiles.Count(p => p.SubscriptionId == source.Id)}");
            }
            foreach (var profile in catalog.State.Profiles) secrets.AddRange(DiagnosticRedactor.SensitiveValues(profile.Parameters));
            foreach (var provider in catalog.State.RuleProviders) secrets.AddRange(DiagnosticRedactor.SensitiveValues(provider.Parameters));
            Line("Источников правил", catalog.State.RuleProviders.Length);
        });
        foreach (var group in ProxyGroups)
            Line("Группа — " + group.Name, $"{group.Kind}; участников {group.Members.Length}; выбран {TargetName(CurrentGroupMember(group.Id) ?? group.SelectedMemberId ?? "не выбран")}");
        foreach (var rule in Rules) Line("Правило — " + rule.Name, $"включено {rule.Enabled}; {rule.MatchSummary}; {rule.Direction}; zapret {rule.UseZapret}");

        Section("zapret2");
        Line("Включён", ZapretEnabled);Line("Стратегия", SelectedZapretPreset.DisplayName);
        Read("zapret2", () =>
        {
            Line("Переход", _zapretService?.Snapshot.Transition);Line("Ошибка", _zapretService?.Snapshot.Error);
            Line("Требуется восстановление", _zapretService?.NeedsRecovery);
        });
        Line("Режимы", $"глобально {ZapretGlobal}; QUIC {ZapretQuic}; голос {ZapretVoice}; приоритет VPN {AutoPreferVpn}");
        Line("Каталоги", $"Flowseal: {FlowsealSourceStatus}; Asterlike: {AsterlikeSourceStatus}; Noob: {NoobSourceStatus}");
        Line("Автоподбор", AutoStatus);Line("Лучший результат", AutoBestLabel);Line("Проверка стратегии", ZapretProbeResult);
        foreach (var row in ZapretProbeRows) Line(row.Domain, $"TLS 1.2 {row.Tls12}; TLS 1.3 {row.Tls13}; HTTPS {row.Https}");

        Section("Telegram");
        Line("Приостановка правил Telegram", SuspendTelegramRules && TelegramProxyRunning ? "активна" : SuspendTelegramRules ? "ожидает запуска моста" : "выключена");
        Line("Состояние", TelegramProxyStatus);Line("Адрес", TelegramProxyEndpoint);
        if (_telegramService is { } telegram) { secrets.Add(telegram.SecretHex);Line("Ошибка запуска", telegram.StartError); }
        secrets.Add(TelegramProxySecret);
        Line("Переписка", TelegramChatResult);Line("Медиа", TelegramMediaResult);

        Section("GEOSITE / GEOIP");
        foreach (var ip in new[] { false, true })
        {
            token.ThrowIfCancellationRequested();
            var name = ip ? "GEOIP" : "GEOSITE";
            try
            {
                var tags = _geo is null ? null : await _geo.GetCachedTagsAsync(ip, token);
                Line(name, tags is null ? "локальная база недоступна" : $"локальная база проверена, категорий {tags.Count}");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception error) { Line(name, "ошибка чтения: " + error.Message); }
        }
        Section("Журнал событий — все компоненты");
        foreach (var entry in Events.ToArray().Reverse()) report.AppendLine(entry);
        Section("Последние сообщения ядра mihomo");
        if (_connection is { } connection) foreach (var entry in connection.RecentLogs.ToArray()) report.AppendLine(entry);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home)) secrets.AddRange([home, home.Replace('\\', '/')]);
        var safe = DiagnosticRedactor.Sanitize(report.ToString(), secrets);
        return safe;
    }
}
