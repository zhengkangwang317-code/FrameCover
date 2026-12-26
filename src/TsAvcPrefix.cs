using System.IO;
namespace FrameCover;

// Repair only the first AVC access unit, in the bytes sent to the two tools.
// All TS headers, timestamps, non-video streams and coded slices stay in place.
internal sealed class TsAvcPrefix
{
    internal int Pid { get; }
    readonly int[] positions;
    readonly byte[] before, after;

    TsAvcPrefix(int pid, int[] positions, byte[] before, byte[] after)
    {
        Pid = pid;
        this.positions = positions;
        this.before = before;
        this.after = after;
    }

    internal void Apply(Span<byte> block)
    {
        for (int i = 0; i < positions.Length; i++)
            if (positions[i] >= block.Length || block[positions[i]] != before[i])
                throw new InvalidDataException("视频开头已变化，请重新打开。");
        for (int i = 0; i < positions.Length; i++) block[positions[i]] = after[i];
    }

    internal static TsAvcPrefix? Inspect(FileStream file, int size) =>
        Find(VideoFile.Get(file, 0, (int)Math.Min(size * 2048, file.Length)), size);

    // A single bounded PES prefix. Never search across another payload start,
    // a discontinuity or a missing packet for a parameter set.
    internal static TsAvcPrefix? Find(ReadOnlySpan<byte> block, int size)
    {
        if (size is not (188 or 192 or 204)) return null;
        const int limit = 65536;
        int pid = -1, previous = -1, count = 0;
        byte[] data = new byte[limit];
        int[] map = new int[limit];
        for (int p = size == 192 ? 4 : 0; p + 188 <= block.Length && count < limit; p += size)
        {
            var packet = block.Slice(p, 188);
            int current = (packet[1] & 31) * 256 + packet[2];
            if (pid >= 0 && pid != current) continue;
            if (packet[0] != 0x47 || (packet[1] & 0x80) != 0 || (packet[3] & 0xc0) != 0) return null;
            if ((packet[3] & 0x10) == 0) continue;
            int at = (packet[3] & 0x20) == 0 ? 4 : 5 + packet[4];
            if (at >= 188) return null;
            bool start = (packet[1] & 0x40) != 0;
            if (pid < 0)
            {
                if (!start || current is 0 or 8191 || at > 179) continue;
                var pes = packet[at..];
                if (pes[0] != 0 || pes[1] != 0 || pes[2] != 1 || (pes[3] & 0xf0) != 0xe0) continue;
                if ((pes[6] & 0xf0) != 0x80 || (pes[7] & 2) != 0 || pes[4] != 0 || pes[5] != 0) return null;
                at += 9 + pes[8];
                if (at >= 188) return null;
                pid = current;
            }
            else
            {
                if (start) break;
                if ((packet[3] & 15) != (previous + 1) % 16 ||
                    (at > 5 && (packet[5] & 0x80) != 0)) return null;
            }
            previous = packet[3] & 15;
            for (; at < 188 && count < limit; at++, count++)
            {
                data[count] = packet[at];
                map[count] = p + at;
            }
        }
        return Parse(pid, data.AsSpan(0, count), map);
    }

    static TsAvcPrefix? Parse(int pid, ReadOnlySpan<byte> data, int[] map)
    {
        int timing = -1, sps = -1, pps = -1, units = 0;
        for (int i = 0; i + 5 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1) continue;
            int start = i > 0 && data[i - 1] == 0 ? i - 1 : i;
            byte header = data[i + 3];
            if ((header & 128) != 0 || (units == 0 && start != 0)) return null;
            switch (header & 31)
            {
                case 9 when units == 0: break; // access unit delimiter
                case 6 when sps < 0:
                    if (data[i + 4] == 0 && timing < 0) timing = start; // buffering period
                    break;
                case 7 when timing >= 0 && sps < 0: sps = start; break;
                case 8 when sps >= 0 && pps < 0: pps = start; break;
                case 5 when pps >= 0:
                    // Move the original SPS/PPS pair before the timing SEI.
                    // No parameter sets are invented, discarded or re-encoded.
                    if (pps - sps < 8 || start - pps < 5 || sps - timing < 6) return null;
                    return new(pid, map[timing..start], data[timing..start].ToArray(),
                        [.. data[sps..start], .. data[timing..sps]]);
                default: return null;
            }
            units++;
            i += 2;
        }
        return null;
    }
}
