using System.IO;
using System.Text;
using static FrameCover.VideoFile;
namespace FrameCover;

static partial class Mp4
{
    // Only a known, well-formed metadata layout can request the remux path.
    // Never catch a general parser, locking, journal or write failure as a fallback.
    internal sealed class MdtaRemuxRequired : IOException
    {
        internal MdtaRemuxRequired() : base("原索引空间不足，需要无损转封装。原文件未改动。") { }
    }
    readonly record struct MetadataLayout(byte[]? Raw, bool Nested, bool MovieMeta);

    static Box Unique(List<Box> boxes, string type)
    {
        var items = boxes.Where(x => x.Id == type).Take(2).ToArray();
        return items.Length > 1 ? throw Bad() : items.FirstOrDefault();
    }
    static byte[]? Keyed(byte[] b, Box meta)
    {
        if (meta.Size == 0) return null;
        if (meta.Size < meta.Header + 4 || U32(b, meta.At) == 0) throw Bad();
        var entries = Children(b, meta);
        var handler = Unique(entries, "hdlr");
        if (entries.Any(x => x.Id == "keys") &&
            (handler.Size < handler.Header + 12 || !b.AsSpan(handler.Start + 8, 4).SequenceEqual("mdta"u8)))
            throw Bad();
        if (handler.Size == 0) return null;
        if (handler.Size < handler.Header + 12) throw Bad();
        if (!b.AsSpan(handler.Start + 8, 4).SequenceEqual("mdta"u8)) return null;
        if (U32(b, meta.Start) != 0 || handler.Size < handler.Header + 24 ||
            entries.Any(x => U32(b, x.At) == 0 || x.Id is not ("hdlr" or "keys" or "ilst" or "free" or "skip")))
            throw Bad();
        var keys = Unique(entries, "keys");
        var list = Unique(entries, "ilst");
        if (keys.Size < keys.Header + 8 || list.Size == 0 || U32(b, keys.Start) != 0) throw Bad();
        uint count = U32(b, keys.Start + 4);
        if (count > 100000 || count > (keys.Size - keys.Header - 8) / 8) throw Bad();
        int offset = keys.Start + 8;
        var artwork = new HashSet<uint>();
        for (uint i = 0; i < count; i++)
        {
            if (offset > keys.End - 8) throw Bad();
            uint size = U32(b, offset);
            if (size < 9 || size > keys.End - offset) throw Bad();
            var key = b.AsSpan(offset + 8, (int)size - 8);
            if (key.SequenceEqual("com.apple.quicktime.artwork"u8) || key.SequenceEqual("cover_art"u8))
                artwork.Add(i + 1);
            offset += (int)size;
        }
        if (offset != keys.End) throw Bad();
        // Numeric item IDs are 1-based keys, not FourCC strings. Never insert
        // 'covr' into this list, renumber entries or transcode binary tag values.
        var indexes = new HashSet<uint>();
        foreach (var item in Children(b, list))
        {
            uint number = U32(b, item.At + 4);
            if (U32(b, item.At) == 0 || number == 0 || number > count || !indexes.Add(number)) throw Bad();
            var values = Children(b, item);
            if (!values.Any(x => x.Id == "data") ||
                values.Any(x => U32(b, x.At) == 0 || x.Id is not ("data" or "name" or "mean" or "free") ||
                    (x.Id == "data" && x.Size < x.Header + 8))) throw Bad();
            // Some exporters store a text tag under an artwork key. Treat it
            // as opaque metadata. Never dereference it or overwrite binary art.
            if (artwork.Contains(number))
            {
                foreach (var value in values.Where(x => x.Id == "data"))
                {
                    if (U32(b, value.Start) != 1)
                        throw new InvalidDataException("mdta 中已有独立封面字段，已停止以免重复写入。");
                    try { _ = new UTF8Encoding(false, true).GetCharCount(b, value.Start + 8, value.Count - value.Header - 8); }
                    catch (DecoderFallbackException) { throw Bad(); }
                }
            }
        }
        return Raw(b, meta);
    }

    static MetadataLayout Metadata(byte[] movie)
    {
        var root = Boxes(new MemoryStream(movie, false), 0, movie.Length).Single();
        if (root.Id != "moov") throw Bad();
        var fields = Children(movie, root);
        var direct = Unique(fields, "meta");
        var user = Unique(fields, "udta");
        var nested = user.Size == 0 ? default : Unique(Children(movie, user), "meta");
        byte[]? fromUser = Keyed(movie, nested);
        if (fromUser != null && direct.Size != 0) throw Bad();
        return new(fromUser ?? Keyed(movie, direct), fromUser != null, direct.Size != 0);
    }

    internal readonly record struct RemuxInput(bool Fragmented, bool Required, byte[]? Mdta, byte[]? Trailer);
    internal static RemuxInput InspectRemux(FileStream f, bool forSave = false)
    {
        var top = Boxes(f, 0, f.Length, topLevel: true);
        bool fragmented = IsFragmented(f, top);
        if (top.Count == 0) throw Bad();
        var outer = Unique(top, "meta");
        bool openEnd = top[^1].Id == "mdat" && U32(Get(f, top[^1].Pos, 4), 0) == 0;
        if (!fragmented && !openEnd && outer.Size == 0 && !forSave) return default;
        if (top.Count(b => b.Id == "ftyp") != 1 || top.Count(b => b.Id == "moov") != 1 ||
            !top.Any(b => b.Id == "mdat") || top.Any(b => b.Id is "pssh" or "uuid") ||
            (!fragmented && top.Any(b => b.Id is "mfra" or "sidx" or "ssix"))) throw Bad();
        var index = top.Single(b => b.Id == "moov");
        if (index.Size > Limit) throw Bad();
        byte[] movie = Get(f, index.Pos, index.Count);
        var root = Boxes(new MemoryStream(movie, false), 0, movie.Length).Single();
        var children = Children(movie, root);
        if (children.Any(b => b.Id is "pssh" or "uuid") || !children.Any(b => b.Id == "trak")) throw Bad();
        var layout = Metadata(movie);
        Rewrite(movie, null, out bool covered, fragmented);
        byte[]? raw = layout.Raw;
        if (outer.Size != 0)
        {
            // A file-level meta must never go through Read/Save in-place.
            if (fragmented || layout.MovieMeta || raw != null || outer.Size > Limit) throw Bad();
            var bytes = Get(f, outer.Pos, outer.Count);
            raw = Keyed(bytes, outer with { Pos = 0 }) ?? throw Bad();
        }
        // Even an empty covr/data pair needs 24 bytes. A larger candidate
        // reserve is tried against the actual JPEG by the normal save plan.
        long spare = top.SkipWhile(b => b.Pos <= index.Pos).TakeWhile(b => b.Id == "free").Sum(b => b.Size);
        bool noRoom = openEnd && raw != null && !covered && spare < 24;
        return new(fragmented, fragmented || outer.Size != 0 || noRoom, raw, ReadTrailer(f, top));
    }
}
