using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sol.Core.Settings;

namespace Sol.Infrastructure.Settings;

public sealed class ProtectedPreferencesStore : IPreferencesStore
{
    private const int SchemaVersion = 1;
    private const int MaxFileBytes = 1024 * 1024;
    private static readonly byte[] Entropy = "SOL.preferences.v1"u8.ToArray();
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter<ServerPingMode>(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly string _directory;
    private readonly string _path;

    public ProtectedPreferencesStore(string directory)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, "preferences.dat");
    }

    public PreferencesSnapshot Load()
    {
        using var lease = AcquireLease();
        return ReadCurrent();
    }

    public PreferencesSnapshot Save(UserPreferences value, Guid expectedRevision)
    {
        value.Validate();
        using var lease = AcquireLease();
        var current = ReadCurrent(); // Corruption and unknown schemas must never be overwritten.
        if (current.Revision != expectedRevision) throw new PreferencesConflictException();
        var snapshot = new PreferencesSnapshot(Guid.NewGuid(), value);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, snapshot), Json);
        byte[] ciphertext;
        try { ciphertext = ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        var temporary = Path.Combine(_directory, $"preferences.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(ciphertext);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(_path)) File.Replace(temporary, _path, _path + ".bak");
            else File.Move(temporary, _path);
            return snapshot; // Acknowledge only after the atomic replacement.
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private FileStream AcquireLease()
    {
        Directory.CreateDirectory(_directory);
        // The OS releases the lock after a crash. Contention fails without changing settings.
        return new FileStream(Path.Combine(_directory, "preferences.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }

    private PreferencesSnapshot ReadCurrent()
    {
        if (!File.Exists(_path))
        {
            if (File.Exists(_path + ".bak")) throw new InvalidDataException("Основной файл настроек отсутствует. Сохранена резервная копия; требуется восстановление.");
            return new(Guid.Empty, new());
        }
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaxFileBytes) throw new InvalidDataException("Недопустимый размер файла настроек.");
        var ciphertext = new byte[(int)stream.Length];
        stream.ReadExactly(ciphertext);
        var plaintext = ProtectedData.Unprotect(ciphertext, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(plaintext, Json);
            if (document?.SchemaVersion != SchemaVersion || document.Snapshot?.Value is null || document.Snapshot.Revision == Guid.Empty)
                throw new InvalidDataException("Версия или структура настроек не поддерживается.");
            document.Snapshot.Value.Validate();
            return document.Snapshot;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private sealed record Document(int SchemaVersion, PreferencesSnapshot Snapshot);
}
