using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sol.Infrastructure.Zapret;

internal static class CatalogFormat
{
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
