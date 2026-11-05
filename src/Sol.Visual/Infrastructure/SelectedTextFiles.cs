using System.Text;

namespace Sol.Visual.Infrastructure;

internal static class SelectedTextFiles
{
    public static async Task<string> ReadProtectedQaFixtureAsync(string path)
    {
        var file = new FileInfo(path);
        if (file.Length > 6 * 1024 * 1024) throw new InvalidOperationException("QA fixture exceeds its limit.");
        var bytes = await File.ReadAllBytesAsync(path);
        var clear = System.Security.Cryptography.ProtectedData.Unprotect(bytes, Encoding.UTF8.GetBytes("SOL.subscription.qa"), System.Security.Cryptography.DataProtectionScope.CurrentUser);
        if (clear.Length > 5 * 1024 * 1024) throw new InvalidOperationException("QA fixture exceeds its limit.");
        return new UTF8Encoding(false, true).GetString(clear);
    }
    public static async Task<string> ReadAsync(string path, int maximumBytes, int maximumCharacters)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
        if (file.Length > maximumBytes) throw new InvalidOperationException("Файл превышает допустимый размер.");
        using var reader = new StreamReader(file, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
        var result = new StringBuilder();var buffer = new char[4096];int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory())) > 0)
        {
            if (file.Position > maximumBytes || result.Length + count > maximumCharacters) throw new InvalidOperationException("Файл превышает допустимый размер.");
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }
}
