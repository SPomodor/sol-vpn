namespace Sol.Infrastructure.Zapret;

public static class StrategyEdits
{
    // Reuse the broker's existing allow-list. Editing cannot introduce a new Lua
    // file, executable, arbitrary path or unsupported engine argument.
    public static CommunityProfile Create(CommunityProfile source, string text)
    {
        if (text.Length > 128_000) throw new InvalidOperationException("Слишком большой список аргументов.");
        var args = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var name = source.Name.Length > 140 ? source.Name[..140] : source.Name;
        var profile = new CommunityProfile("generated.sol." + OnlineZapretCatalog.ArgumentHash(args), name + " · Изменено", "SOL · локальное изменение", source.Description, args);
        if (!OnlineZapretCatalog.ValidProfile(profile)) throw new InvalidOperationException("Аргументы не поддерживаются комплектом SOL. Сохраните обязательные Lua-компоненты и используйте только совместимые параметры.");
        return profile;
    }
}
