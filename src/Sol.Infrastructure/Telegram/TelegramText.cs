namespace Sol.Infrastructure.Telegram;

internal static class TelegramText
{
    public static string Format(string text, params object[] args) => args.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.CurrentCulture, text, args);
}
