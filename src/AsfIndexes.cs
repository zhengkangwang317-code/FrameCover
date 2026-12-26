using System.Buffers.Binary;
using System.IO;
using static FrameCover.VideoFile;
namespace FrameCover;

internal sealed partial class AsfHeader
{
    static readonly Guid PacketIndex = new("D6E229D3-35DA-11D1-9034-00A0C90349BE");
    static readonly Guid IndexParameters = new("D6E229DF-35DA-11D1-9034-00A0C90349BE");
    static uint UInt(ReadOnlySpan<byte> bytes, int p) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[p..]);

    // Both supported layouts are relative to the first packet, so moving the
    // entire Data Object and index suffix together preserves their targets.
    void ValidateIndexes(FileStream file, long pos, Guid fileId, long packets, int min, int max)
    {
        if (pos == fileSize) return;
        Require(fileSize - pos <= Limit);
        List<byte[]> simple = [];
        byte[]? index = null;
        for (int count = 0; pos < fileSize; count++)
        {
            Require(count < 128 && fileSize - pos >= 24);
            byte[] head = Get(file, pos, 24);
            long length = Long(head, 16);
            Require(length >= 24 && length <= fileSize - pos);
            if (Id(head) == SimpleIndex)
                simple.Add(Get(file, pos, (int)length));
            else
            {
                Require(Id(head) == PacketIndex && index == null && min == max);
                index = Get(file, pos, (int)length);
            }
            pos += length;
        }

        var videos = objects.Where(o => Id(o) == Stream && Id(o.AsSpan(24)) == Video)
            .Select(o => U16(o, 72) & 127).Order().ToArray();
        Require(simple.Count <= videos.Length);
        HashSet<int> corroborated = [];
        if (index != null) ValidatePacketIndex(index, simple, videos, packets, min, corroborated);
        for (int i = 0; i < simple.Count; i++)
        {
            var s = simple[i];
            Require(s.Length >= 56 && Long(s, 40) > 0 && Int(s, 52) > 0 &&
                s.Length == 56L + 6L * Int(s, 52));
            Guid id = Id(s.AsSpan(24));
            Require(id == fileId || id == Guid.Empty);
            // A missing index ID never overrides a conflicting nonempty ID or
            // the required File Properties / Data Object identity check.
            if (id == Guid.Empty && index != null) Require(corroborated.Contains(i));
            uint maximum = UInt(s, 48);
            Require(maximum > 0 && maximum <= packets);
            long previous = -1;
            for (int p = 56; p < s.Length; p += 6)
            {
                long first = UInt(s, p);
                int span = U16(s, p + 4);
                Require(first >= previous && span > 0 && first + span <= packets);
                // Some encoders report a maximum of one for multi-packet frames.
                Require(span <= maximum || (maximum == 1 && corroborated.Contains(i)));
                previous = first;
            }
        }
    }

    // ASF 6.2: a block has one 64-bit base per specifier, followed by
    // interleaved rows of 32-bit byte offsets. No absolute offsets are edited.
    void ValidatePacketIndex(byte[] index, List<byte[]> simple, int[] videos, long packets,
        int width, HashSet<int> corroborated)
    {
        var parameters = children.Where(o => Id(o) == IndexParameters).ToArray();
        Require(parameters.Length == 1 && index.Length >= 38);
        var param = parameters[0];
        uint interval = UInt(index, 24);
        int columns = U16(index, 28), blocks = Int(index, 30);
        int at = 34 + 4 * columns;
        Require(interval > 0 && columns > 0 && blocks > 0 && at <= index.Length &&
            param.Length == 30 + 4 * columns && U16(param, 28) == columns &&
            param.AsSpan(30).SequenceEqual(index.AsSpan(34, 4 * columns)));
        uint declared = UInt(param, 24);
        Require(declared == interval || declared == 0);
        var streams = objects.Where(o => Id(o) == Stream).Select(o => U16(o, 72) & 127).ToArray();
        Require(streams.All(x => x != 0) && streams.Distinct().Count() == streams.Length);
        HashSet<int> specs = [];
        var compare = new byte[]?[columns];
        for (int col = 0; col < columns; col++)
        {
            int spec = 34 + 4 * col;
            int number = U16(index, spec), type = U16(index, spec + 2);
            Require(streams.Contains(number) && type is >= 1 and <= 3 && specs.Add(Int(index, spec)));
            int slot = Array.IndexOf(videos, number);
            if (type != 3 || slot < 0 || slot >= simple.Count) continue;
            var s = simple[slot];
            Require(s.Length >= 56);
            if (Long(s, 40) != interval * 10000L) continue;
            compare[col] = s;
            corroborated.Add(slot);
        }
        // A zero header interval is tolerated only with a matching independent timeline.
        Require(declared != 0 || corroborated.Count > 0);
        long bytes = checked(packets * width);
        long[] bases = new long[columns], previous = new long[columns];
        int entry = 0;
        for (int block = 0; block < blocks; block++)
        {
            Require(index.Length - at >= 4 + 8 * columns);
            int rows = Int(index, at);
            at += 4;
            Require(rows > 0 && rows <= (index.Length - at - 8 * columns) / (4 * columns));
            for (int col = 0; col < columns; col++, at += 8)
            {
                bases[col] = Long(index, at);
                Require(bases[col] >= 0 && bases[col] < bytes && bases[col] % width == 0);
            }
            for (int row = 0; row < rows; row++, entry++)
            for (int col = 0; col < columns; col++, at += 4)
            {
                uint offset = UInt(index, at);
                Require(offset != uint.MaxValue && offset < bytes - bases[col] && offset % width == 0);
                long packet = (bases[col] + offset) / width;
                Require(packet >= previous[col]);
                previous[col] = packet;
                if (compare[col] is { } s)
                    Require(56L + 6L * (entry + 1) <= s.Length && UInt(s, 56 + 6 * entry) == packet);
            }
        }
        Require(at == index.Length);
        foreach (int i in corroborated) Require(Int(simple[i], 52) == entry);
    }
}
