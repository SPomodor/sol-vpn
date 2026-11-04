using System.Collections.Concurrent;
using System.Text;

namespace Sol.Infrastructure.Geo;

public sealed record GeoSiteDomain(int Type, string Value);

public static class GeoSiteDomains
{
    private static readonly ConcurrentDictionary<string, GeoSiteDomain[]> Cache = new();
    public static GeoSiteDomain[] Read(string file, string tag)
    {
        if (tag.Contains('@')) throw new InvalidOperationException("Атрибуты GEOSITE (@...) пока не поддерживаются действием ZAPRET.");
        var info = new FileInfo(file);
        if (!info.Exists || info.Length > 64_000_000) throw new InvalidOperationException("Не найден или слишком большой geosite.dat.");
        tag = tag.ToLowerInvariant();var key = info.FullName + "|" + info.Length + "|" + info.LastWriteTimeUtc.Ticks + "|" + tag;
        if (Cache.TryGetValue(key,out var cached)) return cached.ToArray();
        try
        {
            using var stream = File.OpenRead(file);
            while (stream.Position < stream.Length)
            {
                if (Varint(stream,stream.Length) != 10) throw new InvalidDataException();
                var end = End(stream,stream.Length);string? name = null;var offsets = new List<(long Start,long End)>();
                while (stream.Position < end)
                {
                    var field = Varint(stream,end);
                    if (field == 10) name = Text(stream,end,256).ToLowerInvariant();
                    else if (field == 18) { var domainEnd=End(stream,end);offsets.Add((stream.Position,domainEnd));stream.Position=domainEnd; }
                    else Skip(stream,end,field);
                }
                if (name != tag) continue;
                var domains = new List<GeoSiteDomain>();
                foreach (var offset in offsets)
                {
                    stream.Position=offset.Start;var type=0;string? value=null;
                    while (stream.Position < offset.End)
                    {
                        var field=Varint(stream,offset.End);
                        if (field==8) type=checked((int)Varint(stream,offset.End));
                        else if(field==18) value=Text(stream,offset.End,4096);
                        else Skip(stream,offset.End,field);
                    }
                    if (value is null) throw new InvalidDataException();domains.Add(new(type,value));
                }
                var result=domains.ToArray();if(Cache.Count>64) Cache.Clear();Cache[key]=result;return result.ToArray();
            }
            throw new InvalidOperationException($"GEOSITE «{tag}» отсутствует в geosite.dat.");
        }
        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException or OverflowException or DecoderFallbackException)
        { throw new InvalidOperationException("Не удалось прочитать домены из geosite.dat: повреждён или неизвестен формат.",e); }
    }
    private static long Varint(Stream stream,long end)
    {
        long value=0;
        for(var shift=0;shift<63;shift+=7)
        {
            if(stream.Position>=end) throw new InvalidDataException();var next=stream.ReadByte();
            if(next<0) throw new InvalidDataException();value|=(long)(next&127)<<shift;
            if((next&128)==0) return value;
        }
        throw new InvalidDataException();
    }
    private static long End(Stream stream,long end)
    {
        var length=Varint(stream,end);if(length<0 || length>end-stream.Position) throw new InvalidDataException();
        return stream.Position+length;
    }
    private static string Text(Stream stream,long end,int limit)
    {
        var stop=End(stream,end);var length=stop-stream.Position;if(length>limit) throw new InvalidDataException();
        var bytes=new byte[(int)length];stream.ReadExactly(bytes);return new UTF8Encoding(false,true).GetString(bytes);
    }
    private static void Skip(Stream stream,long end,long key)
    {
        switch(key&7)
        {
            case 0: Varint(stream,end);break;
            case 1: if(end-stream.Position<8) throw new InvalidDataException();stream.Position+=8;break;
            case 2: stream.Position=End(stream,end);break;
            case 5: if(end-stream.Position<4) throw new InvalidDataException();stream.Position+=4;break;
            default: throw new InvalidDataException();
        }
    }
}
