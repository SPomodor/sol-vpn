using System.Collections.Concurrent;
using System.Text;

namespace Sol.Infrastructure.Geo;

public static class GeoDataIndex
{
    private static readonly ConcurrentDictionary<string, (long Size, DateTime Time, string[] Tags)> Cache = new();
    public static string[] Read(string file)
    {
        var info = new FileInfo(file);
        if (!info.Exists) throw new InvalidOperationException($"Нет {info.Name} в папке SOL.");
        if (info.Length is <= 0 or > 64000000) throw new InvalidOperationException("Некорректный размер геофайла.");
        if (Cache.TryGetValue(info.FullName, out var cached) && cached.Size == info.Length && cached.Time == info.LastWriteTimeUtc) return cached.Tags;
        using var stream = File.OpenRead(file);var tags = new SortedSet<string>(StringComparer.Ordinal);
        while (stream.Position < stream.Length)
        {
            var key = Varint(stream);if (key != 10) throw new InvalidOperationException($"Неизвестный формат {info.Name}.");
            var len = Varint(stream);if (len > stream.Length - stream.Position) throw new InvalidOperationException($"Повреждён {info.Name}.");
            var end = stream.Position + len;
            while (stream.Position < end)
            {
                var field = Varint(stream);
                if (field == 10)
                {
                    var size = Varint(stream);if (size > 256 || stream.Position + size > end) throw new InvalidOperationException($"Повреждён {info.Name}.");
                    var bytes = new byte[(int)size];stream.ReadExactly(bytes);tags.Add(Encoding.UTF8.GetString(bytes).ToLowerInvariant());break;
                }
                switch (field & 7)
                {
                    case 0: Varint(stream);break;
                    case 1: stream.Position += 8;break;
                    case 2: var skip = Varint(stream);if (skip > end - stream.Position) throw new InvalidOperationException("Повреждён геофайл.");stream.Position += skip;break;
                    case 5: stream.Position += 4;break;
                    default: throw new InvalidOperationException($"Неизвестный формат {info.Name}.");
                }
                if (stream.Position > end) throw new InvalidOperationException("Повреждён геофайл.");
            }
            stream.Position = end;
        }
        var result = tags.ToArray();if (Cache.Count > 64) Cache.Clear();Cache[info.FullName] = (info.Length, info.LastWriteTimeUtc, result);return result.ToArray();
    }
    private static long Varint(Stream stream)
    {
        long value = 0;
        for (var shift = 0; shift < 63; shift += 7)
        {
            var next = stream.ReadByte();if (next < 0) throw new InvalidOperationException("Повреждён геофайл.");
            value |= (long)(next & 127) << shift;if ((next & 128) == 0) return value;
        }
        throw new InvalidOperationException("Некорректный размер в геофайле.");
    }
}
