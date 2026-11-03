using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Sol.Core.Settings;

namespace Sol.Infrastructure.Settings;

internal sealed class ProtectedJsonStore<T> where T : class
{
    private const int SchemaVersion = 1;
    private const int MaxFileBytes = 16 * 1024 * 1024;
    private readonly byte[] _entropy;
    private readonly Func<T> _defaults;
    private readonly Action<T> _validate;
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private readonly string _directory;
    private readonly string _path;

    public ProtectedJsonStore(string directory, string fileName, string purpose, Func<T> defaults, Action<T> validate)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, fileName + ".dat");
        _entropy = System.Text.Encoding.UTF8.GetBytes(purpose);
        _defaults = defaults;
        _validate = validate;
    }

    public StoredDocument<T> Load()
    {
        using var lease = AcquireLease();
        return ReadCurrent();
    }

    public StoredDocument<T> Save(T value, Guid expectedRevision)
    {
        _validate(value);
        using var lease = AcquireLease();
        var current = ReadCurrent(); // Corruption and unknown schemas must never be overwritten.
        if (current.Revision != expectedRevision) throw new PreferencesConflictException();
        var snapshot = new StoredDocument<T>(Guid.NewGuid(), value);
        var plaintext = JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, snapshot), Json);
        byte[] ciphertext;
        try { ciphertext = ProtectedData.Protect(plaintext, _entropy, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
        var temporary = Path.Combine(_directory, $"{Path.GetFileNameWithoutExtension(_path)}.{Guid.NewGuid():N}.tmp");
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
        return new FileStream(Path.Combine(_directory, Path.GetFileNameWithoutExtension(_path) + ".lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
    }

    private StoredDocument<T> ReadCurrent()
    {
        if (!File.Exists(_path))
        {
            if (File.Exists(_path + ".bak")) throw new InvalidDataException("Основной файл настроек отсутствует. Сохранена резервная копия; требуется восстановление.");
            return new(Guid.Empty, _defaults());
        }
        using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > MaxFileBytes) throw new InvalidDataException("Недопустимый размер файла настроек.");
        var ciphertext = new byte[(int)stream.Length];
        stream.ReadExactly(ciphertext);
        var plaintext = ProtectedData.Unprotect(ciphertext, _entropy, DataProtectionScope.CurrentUser);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(plaintext, Json);
            if (document?.SchemaVersion != SchemaVersion || document.Snapshot?.Value is null || document.Snapshot.Revision == Guid.Empty)
                throw new InvalidDataException("Версия или структура настроек не поддерживается.");
            _validate(document.Snapshot.Value);
            return document.Snapshot;
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private sealed record Document(int SchemaVersion, StoredDocument<T> Snapshot);
}

internal sealed record StoredDocument<T>(Guid Revision, T Value);
