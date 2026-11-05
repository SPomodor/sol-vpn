using static Sol.Visual.Shared.UiElements;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Sol.Core.Profiles;
using Sol.Presentation;

namespace Sol.Visual;

public sealed partial class MainWindow
{
    private FrameworkElement GroupsView(FrameworkElement tabs)
    {
        var list = List(Model.ProxyGroups, value =>
        {
            var group = (ProxyGroup)value;
            var buttons = Actions(Button("Использовать", async () =>
            { try { await Model.ChooseProxyGroupAsync(group.Id); } catch (Exception error) { Model.ReportOperationError(error); } }, true),
                Button(group.SubscriptionId is null ? "Изменить" : "Создать копию", () => _ = ProxyGroupDialogAsync(group)));
            if (group.SubscriptionId is null) buttons.Children.Add(Button("Удалить", async () =>
            {
                if (!await ConfirmAsync("Удалить группу?", "Серверы останутся в каталоге.")) return;
                try { await Model.DeleteProxyGroupAsync(group.Id); } catch (Exception error) { Model.ReportOperationError(error); }
            }));
            var details = Stack(Text(group.Name, "FieldTitle"), Text($"{GroupKindName(group.Kind)} · {group.Members.Length} участников" +
                (group.SubscriptionId is null ? " · Своя группа" : " · " + Model.Subscriptions.FirstOrDefault(s => s.Id == group.SubscriptionId)?.Name), "Caption"));
            if (group.Kind == ProxyGroupKind.Select)
            {
                var members = Model.GroupMembers().Where(m => group.Members.Contains(m.Id)).ToArray();
                var select = new ComboBox { Header = "Выбранный участник", ItemsSource = members,
                    SelectedItem = members.FirstOrDefault(m => m.Id == group.SelectedMemberId), MinWidth = 240, MaxWidth = 520,
                    HorizontalAlignment = HorizontalAlignment.Stretch };
                select.SelectionChanged += async (_, _) =>
                {
                    if (select.SelectedItem is not GroupTargetChoice member || member.Id == group.SelectedMemberId) return;
                    try { await Model.ChooseGroupMemberAsync(group.Id, member.Id); } catch (Exception error) { Model.ReportOperationError(error); }
                };
                details.Children.Add(select);
            }
            else details.Children.Add(Text("Сервер выбирает mihomo по настройкам этой группы.", "Caption"));
            if (Model.SelectedGroupId == group.Id) details.Children.Add(Text("Выбрана для VPN", "Caption"));
            return Panel(Stack(details, buttons));
        });
        list.Name = "ProxyGroupsList";list.SelectionMode = ListViewSelectionMode.None;
        Watch(() => list.IsEnabled = !_preview && Model.CanConfigure);
        return Page("Серверы", "Группы серверов и политики выбора", tabs,
            Actions(Button("Создать группу", () => _ = ProxyGroupDialogAsync(), true),
                Button("Создать автовыбор", () => _ = ProxyGroupDialogAsync(kind: ProxyGroupKind.UrlTest)),
                Button("Создать резервную группу", () => _ = ProxyGroupDialogAsync(kind: ProxyGroupKind.Fallback))),
            Text("Выбранная группа задаёт маршрут PROXY. Правила со своей группой используют собственное назначение. Вложенные группы поддерживаются.", "Caption"),
            list, Live(() => Model.ProxyGroups.Count == 0 ? "Групп пока нет. Создайте свою или импортируйте конфигурацию с proxy-groups." : "", "Caption"));
    }
    private static string GroupKindName(ProxyGroupKind kind) => kind switch
    { ProxyGroupKind.Select => "Ручной выбор", ProxyGroupKind.UrlTest => "Автовыбор по задержке", ProxyGroupKind.Fallback => "Резервирование", _ => "Балансировка подключений" };

    private async Task ProxyGroupDialogAsync(ProxyGroup? existing = null, ProxyGroupKind kind = ProxyGroupKind.Select)
    {
        if (!Model.CanConfigure) return;
        var copy = existing?.SubscriptionId is not null;
        var id = existing is null || copy ? Guid.NewGuid().ToString("N") : existing.Id;
        var name = new TextBox { Header = "Название", MaxLength = 128, Text = existing?.Name + (copy ? " (копия)" : "") };
        if (name.Text.Length > 128) name.Text = name.Text[..128];
        if (existing is null) name.Text = kind == ProxyGroupKind.Select ? "Новая группа" : GroupKindName(kind);
        var type = new ComboBox { Header = "Политика", ItemsSource = Enum.GetValues<ProxyGroupKind>().Select(GroupKindName).ToArray(), SelectedIndex = (int)(existing?.Kind ?? kind), HorizontalAlignment = HorizontalAlignment.Stretch };
        var candidates = Model.GroupMembers(copy ? null : existing?.Id);
        var members = new ListView { ItemsSource = candidates, SelectionMode = ListViewSelectionMode.Multiple, MaxHeight = 260 };
        foreach (var member in existing?.Members ?? Model.Profiles.Select(p => p.Id).ToArray())
            if (candidates.FirstOrDefault(c => c.Id == member) is { } choice) members.SelectedItems.Add(choice);
        var url = new TextBox { Header = "Адрес проверки", Text = existing?.Url ?? "https://www.gstatic.com/generate_204" };
        var interval = new NumberBox { Header = "Интервал проверки, секунд", Minimum = 10, Maximum = 86400, Value = existing?.IntervalSeconds ?? 300, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var tolerance = new NumberBox { Header = "Допуск переключения, мс", Minimum = 0, Maximum = 10000, Value = existing?.ToleranceMs ?? 50 };
        var strategy = new ComboBox { Header = "Балансировка", ItemsSource = new[] { "consistent-hashing", "round-robin", "sticky-sessions" }, SelectedItem = existing?.Strategy ?? "consistent-hashing", HorizontalAlignment = HorizontalAlignment.Stretch };
        var checks = Stack(url, interval, tolerance, strategy);
        void UpdateType() { checks.Visibility = type.SelectedIndex == 0 ? Visibility.Collapsed : Visibility.Visible;tolerance.Visibility = type.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;strategy.Visibility = type.SelectedIndex == 3 ? Visibility.Visible : Visibility.Collapsed; }
        type.SelectionChanged += (_, _) => UpdateType();UpdateType();
        var error = Text("", "InlineError");
        var body = Stack(name, type, Text("Участники · порядок выбора задаёт приоритет резервирования", "Caption"), members, checks, error);
        body.MinWidth = 300;body.MaxWidth = 360;
        var dialog = Dialog(copy ? "Копия группы подписки" : existing is null ? "Новая группа" : "Изменение группы", body);
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;var deferral = args.GetDeferral();dialog.IsPrimaryButtonEnabled = false;
            try
            {
                var selected = members.SelectedItems.Cast<GroupTargetChoice>().Select(m => m.Id).ToArray();
                var preferred = selected.Contains(existing?.SelectedMemberId ?? "") ? existing!.SelectedMemberId : selected.FirstOrDefault();
                await Model.SaveProxyGroupAsync(new(id, name.Text.Trim(), (ProxyGroupKind)type.SelectedIndex, selected, SelectedMemberId: preferred,
                    Url: url.Text.Trim(), IntervalSeconds: (int)interval.Value, ToleranceMs: (int)tolerance.Value, Strategy: strategy.SelectedItem?.ToString() ?? "consistent-hashing"));
                args.Cancel = false;
            }
            catch (Exception failure) { error.Text = failure is InvalidOperationException or InvalidDataException ? failure.Message : "Группа не сохранена. Проверьте параметры."; }
            finally { dialog.IsPrimaryButtonEnabled = true;deferral.Complete(); }
        };
        await dialog.ShowAsync();
    }
}
