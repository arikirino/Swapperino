using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Swapperino.Services;

/// <summary>
/// Structured reader/writer for FFXIV .pap animation files (header, embedded TMLB timelines,
/// and Havok motion container). Used to rename animations cleanly, handle default standing idle's
/// hit-reaction track, and generate zero-length skipped intro timelines.
/// </summary>
internal sealed class PapDocument
{
    internal const long MaxFileSize = 128L * 1024 * 1024;
    internal const string HitReactionName = "cbna_add_dmg_f";
    internal const string DefaultIdleName = "cbnm_id0";

    internal sealed record Track(byte[] Header, byte[] Data)
    {
        internal string Name => ReadNullTerminatedAscii(Header, 0);
    }

    internal readonly Track[] Tracks;
    internal readonly byte[] Motion;
    private readonly byte[] head;

    /// <summary>
    /// The default standing idle carries a hit-reaction track at index 0 in front of the pose itself.
    /// </summary>
    internal int MainTrackIndex => Tracks.Length > 1 && Tracks[0].Name == HitReactionName ? 1 : 0;

    internal string MainAnimationName => Tracks[MainTrackIndex].Name;

    internal PapDocument(byte[] raw)
    {
        Check(raw.Length > 66 && raw.AsSpan(0, 4).SequenceEqual("pap "u8) && ReadInt32(raw, 14) == 26);
        head = raw[..26];
        var count = ReadUInt16LittleEndian(raw.AsSpan(8));
        var dataOffset = ReadInt32(raw, 18);
        var timeOffset = ReadInt32(raw, 22);
        var headerEnd = 26 + 40 * count;

        Check(count is > 0 and <= 8
            && dataOffset >= headerEnd
            && dataOffset - headerEnd <= 15
            && timeOffset > dataOffset
            && timeOffset < raw.Length
            && raw.AsSpan(headerEnd, dataOffset - headerEnd).IndexOfAnyExcept((byte)0) < 0);

        Motion = raw[dataOffset..timeOffset];
        Tracks = new Track[count];

        var cursor = timeOffset;
        for (var i = 0; i < count; i++)
        {
            while (cursor < raw.Length && raw[cursor] == 0) cursor++;
            Check(cursor <= raw.Length - 12 && raw.AsSpan(cursor, 4).SequenceEqual("TMLB"u8));
            var length = ReadInt32(raw, cursor + 4);
            Check(length >= 12 && length <= raw.Length - cursor);
            var header = raw[(26 + i * 40)..(66 + i * 40)];
            Check(ReadInt16LittleEndian(header.AsSpan(34)) == i);
            Tracks[i] = new Track(header, raw[cursor..(cursor + length)]);
            cursor += length;
        }
    }

    private PapDocument(byte[] head, Track[] tracks, byte[] motion)
    {
        this.head = head;
        Tracks = tracks;
        Motion = motion;
    }

    internal static PapDocument ReadFromFile(string path)
    {
        if (new FileInfo(path).Length > MaxFileSize)
            throw new IOException("This animation file is larger than 128 MB.");
        return new PapDocument(File.ReadAllBytes(path));
    }

    internal PapDocument WithMainTimeline(byte[] timelineData)
    {
        var tracks = Tracks.ToArray();
        tracks[MainTrackIndex] = tracks[MainTrackIndex] with { Data = timelineData };
        return new PapDocument(head, tracks, Motion);
    }

    /// <summary>
    /// Renames the main animation in both the .pap header and its embedded TMLB timeline.
    /// When swapping to or from default standing idle (cbnm_id0), splices or removes the
    /// required hit-reaction track (cbna_add_dmg_f) in both Tracks and the Havok motion container.
    /// </summary>
    internal PapDocument Rename(string targetName, PapDocument? vanillaTarget = null)
    {
        Check(targetName.Length is > 0 and < 32);

        var track = Tracks[MainTrackIndex];
        var header = track.Header.ToArray();
        Array.Clear(header, 0, 32);
        Encoding.ASCII.GetBytes(targetName).CopyTo(header, 0);

        var tracks = Tracks.ToList();
        tracks[MainTrackIndex] = new Track(header, PapTimeline.RenameMotionCue(track.Data, track.Name, targetName));

        var hasHitReaction = MainTrackIndex == 1;
        var wantsHitReaction = targetName == DefaultIdleName;
        var motion = Motion;

        if (hasHitReaction != wantsHitReaction)
        {
            var sourceMotion = new HavokMotionContainer(Motion);
            var parts = sourceMotion.Parts.ToList();
            Check(parts.Count == tracks.Count);

            if (hasHitReaction)
            {
                tracks.RemoveAt(0);
                parts.RemoveAt(0);
            }
            else
            {
                Check(vanillaTarget is { MainTrackIndex: 1 });
                tracks.Insert(0, vanillaTarget!.Tracks[0]);
                parts.Insert(0, new HavokMotionContainer(vanillaTarget.Motion).Parts[0]);
            }

            motion = sourceMotion.Pack(parts);
        }

        var result = new PapDocument(head, tracks.ToArray(), motion);
        Check(result.Tracks[result.MainTrackIndex].Name == targetName
            && result.MainTrackIndex == (wantsHitReaction ? 1 : 0));
        return result;
    }

    /// <summary>
    /// Replaces the main timeline with a zero-length timeline so the game skips this intro
    /// and jumps straight to the loop animation.
    /// </summary>
    internal PapDocument WithSkippedIntro()
    {
        var skipped = PapTimeline.CreateSkipped(Tracks[MainTrackIndex].Data);
        return WithMainTimeline(skipped);
    }

    internal byte[] Save()
    {
        using var ms = new MemoryStream();
        ms.Write(head);
        for (var i = 0; i < Tracks.Length; i++)
        {
            var header = Tracks[i].Header.ToArray();
            WriteInt16LittleEndian(header.AsSpan(34), (short)i);
            ms.Write(header);
        }

        var origPadding = ReadInt32(head, 18) - (26 + 40 * ReadUInt16LittleEndian(head.AsSpan(8)));
        if (origPadding > 0)
            ms.Write(new byte[origPadding]);

        var dataOffset = (int)ms.Position;
        ms.Write(Motion);

        var timeOffset = (int)ms.Position;
        foreach (var track in Tracks)
        {
            while ((ms.Position - timeOffset) % 4 != 0)
                ms.WriteByte(0);
            ms.Write(track.Data);
        }

        var result = ms.ToArray();
        WriteInt16LittleEndian(result.AsSpan(8), (short)Tracks.Length);
        WriteInt32(result, 18, dataOffset);
        WriteInt32(result, 22, timeOffset);

        // Self-verify the saved layout before writing to disk
        var verify = new PapDocument(result);
        Check(verify.Motion.AsSpan().SequenceEqual(Motion)
            && verify.Tracks.Length == Tracks.Length
            && verify.Tracks.Zip(Tracks).All(t =>
                t.First.Name == t.Second.Name && t.First.Data.AsSpan().SequenceEqual(t.Second.Data)));

        return result;
    }

    internal static void Check(bool ok)
    {
        if (!ok)
            throw new InvalidDataException("Unsupported .pap animation layout.");
    }

    internal static int ReadInt32(byte[] data, int offset) => ReadInt32LittleEndian(data.AsSpan(offset));

    internal static void WriteInt32(byte[] data, int offset, int value) => WriteInt32LittleEndian(data.AsSpan(offset), value);

    internal static string ReadNullTerminatedAscii(byte[] data, int pos)
    {
        Check(pos >= 0 && pos < data.Length);
        var end = Array.IndexOf(data, (byte)0, pos);
        Check(end >= pos);
        return Encoding.ASCII.GetString(data, pos, end - pos);
    }
}

/// <summary>
/// Minimal TMLB (embedded timeline) helpers for renaming C009 motion cues and creating zero-length skipped intros.
/// </summary>
internal static class PapTimeline
{
    private static IEnumerable<(string Code, int At)> ReadEntries(byte[] data)
    {
        PapDocument.Check(data.Length >= 12 && data.AsSpan(0, 4).SequenceEqual("TMLB"u8));
        var count = PapDocument.ReadInt32(data, 8);
        var at = 12;
        for (var i = 0; i < count; i++)
        {
            PapDocument.Check(at + 8 <= data.Length);
            var size = PapDocument.ReadInt32(data, at + 4);
            PapDocument.Check(size >= 8 && size <= data.Length - at);
            yield return (Encoding.ASCII.GetString(data, at, 4), at);
            at += size;
        }
    }

    private static string ReadLink(byte[] data, int entryStart, int fieldOffset)
        => PapDocument.ReadNullTerminatedAscii(data, entryStart + 8 + PapDocument.ReadInt32(data, entryStart + fieldOffset));

    /// <summary>
    /// Updates C009 body motion cues in an embedded TMLB block to reference the new animation name.
    /// </summary>
    internal static byte[] RenameMotionCue(byte[] data, string fromName, string toName)
    {
        var motionCues = ReadEntries(data).Where(e => e.Code == "C009").Select(e => e.At).ToArray();
        PapDocument.Check(motionCues.Length > 0);

        var hits = motionCues.Length == 1
            ? motionCues
            : motionCues.Where(p => ReadLink(data, p, 20) == fromName).ToArray();
        PapDocument.Check(hits.Length > 0);

        if (hits.All(p => ReadLink(data, p, 20) == toName))
            return data;

        var result = data.Concat(Encoding.ASCII.GetBytes(toName + "\0")).ToArray();
        foreach (var p in hits)
            PapDocument.WriteInt32(result, p + 20, data.Length - p - 8);
        PapDocument.WriteInt32(result, 4, result.Length);

        PapDocument.Check(hits.All(p => ReadLink(result, p, 20) == toName));
        return result;
    }

    /// <summary>
    /// Builds a zero-length TMLB timeline holding only the C009 motion reference so the game
    /// skips the intro immediately and transitions to the loop.
    /// </summary>
    internal static byte[] CreateSkipped(byte[] source)
    {
        var entries = ReadEntries(source).ToArray();
        var motionCue = entries.FirstOrDefault(e => e.Code == "C009").At;
        PapDocument.Check(motionCue > 0 && entries[0].Code == "TMDH" && source.Length >= 28);

        var name = ReadLink(source, motionCue, 20);
        var text = Encoding.ASCII.GetBytes(name + "\0");
        var result = new byte[126 + text.Length];

        "TMLB"u8.CopyTo(result);
        PapDocument.WriteInt32(result, 4, result.Length);
        PapDocument.WriteInt32(result, 8, 5);

        var at = 12;
        void WriteChunk(string code, params int[] fields)
        {
            Encoding.ASCII.GetBytes(code).CopyTo(result, at);
            PapDocument.WriteInt32(result, at + 4, 8 + 4 * fields.Length);
            for (var i = 0; i < fields.Length; i++)
                PapDocument.WriteInt32(result, at + 8 + 4 * i, fields[i]);
            at += 8 + 4 * fields.Length;
        }

        WriteChunk("TMDH", 1, PapDocument.ReadInt32(source, 24) & ~0xffff);
        WriteChunk("TMAL", 120 - 36, 1);
        WriteChunk("TMAC", 2, 0, 0, 122 - 52, 1);
        WriteChunk("TMTR", 3, 124 - 80, 1, 0);
        WriteChunk("C009", 4, 0, PapDocument.ReadInt32(source, motionCue + 16), 126 - 104);

        for (ushort id = 2; id <= 4; id++, at += 2)
            WriteUInt16LittleEndian(result.AsSpan(at), id);

        text.CopyTo(result, at);
        PapDocument.Check(at == 126 && ReadLink(result, 104, 20) == name);
        return result;
    }
}

/// <summary>
/// Parses and repacks simple Havok packfile animation containers inside .pap files without
/// resampling motion data, allowing hit-reaction tracks to be spliced or removed cleanly.
/// </summary>
internal sealed class HavokMotionContainer
{
    private const string Interleaved = "hkaInterleavedUncompressedAnimation";
    private const string Spline = "hkaSplineCompressedAnimation";
    private const string Predictive = "hkaPredictiveCompressedAnimation";
    private const string Quantized = "hkaQuantizedAnimation";

    internal sealed record Part(string Skeleton, byte[] Indices, int Hint, string Type, int Bits, byte[] Values);

    internal readonly List<Part> Parts = [];
    private readonly List<string> classes = [""];
    private readonly List<string> strings = ["", ""];
    private readonly byte[] data;
    private readonly int version;
    private readonly int prefix;
    private int pos;

    internal HavokMotionContainer(byte[] input)
    {
        data = input;
        Need(data.Length > 16 && data.AsSpan(0, 8).SequenceEqual(new byte[] { 30, 13, 176, 202, 206, 250, 17, 208 }));
        pos = 8;
        Need(V() == 1);
        version = V();
        Need(version is 3 or 5);
        if (version == 5)
        {
            Need(Word().StartsWith("hk_2014", StringComparison.Ordinal));
            Skip(6);
        }

        while (data[pos] == 4)
        {
            pos++;
            classes.Add(Word());
            V();
            V();
            var count = V();
            Need(count is >= 0 and < 500);
            for (var i = 0; i < count; i++)
            {
                Word();
                var t = V();
                if ((t & 32) != 0) V();
                if ((t & 15) is 8 or 9) Word();
            }
        }

        prefix = pos;
        Need(data.AsSpan(pos, 5).SequenceEqual(new byte[] { 8, 2, 1, 2, 7 }));
        pos += 5;
        Word();
        Need(Word() == "hkaAnimationContainer" && V() == 2 && V() == 4 && V() == 5);
        var off = version == 5 ? 1 : 2;
        Need(Mask(1) == (6 << off) && classes[5] == "hkaAnimationContainer");

        var n = V();
        Need(n is 1 or 2 or 3);
        var indices = new int[n];
        for (var i = 0; i < n; i++) indices[i] = V();
        Need(V() == n);
        foreach (var id in indices) Need(V() == id - 1);

        var found = new Dictionary<int, Part>();
        for (var j = 0; j < n; j++)
        {
            var id = 4 + 2 * j;
            Need(V() == 4 && classes[V()] == "hkaAnimationBinding");
            var bm = Mask(1) >> off;
            Need((bm & 7) == 7 && (bm & ~(version == 5 ? 47 : 31)) == 0 && (bm & 8) == 0);
            var skeleton = Word();
            Need(V() == id);
            var start = pos;
            Numbers();
            var end = pos;
            var hint = (bm & (version == 5 ? 32 : 16)) != 0 ? V() : 0;
            Need(V() == 4);
            var type = classes[V()];
            var spline = type == Spline;
            var inter = type == Interleaved;
            var predictive = type == Predictive;
            var quant = type == Quantized;
            Need(spline || inter || predictive || quant);

            var bits = Mask(inter || quant ? 2 : 3) >> off;
            Need((bits & 7) == 7 && (bits & 48) == 0);
            var values = pos;
            var fieldCount = spline ? 19 : inter ? 8 : quant ? 9 : 17;
            for (var i = 0; i < fieldCount; i++)
            {
                if ((bits & (1 << i)) == 0) continue;
                if (i == 1 || (spline && i is >= 10 and <= 12)) Skip(4);
                else if ((predictive || quant) && i == 6) Skip(V());
                else if (predictive && i == 7) Numbers();
                else if (predictive && i is 8 or 10)
                {
                    Need(V() == 4);
                    for (var y = 0; y < (i == 8 ? 9 : 3); y++) V();
                }
                else if (predictive && i == 9) Skip(checked(4 * V()));
                else if (inter && i >= 6) Skip(checked(V() * (i == 6 ? 48 : 4)));
                else if (spline && i is >= 13 and <= 16) Numbers();
                else if (spline && i == 17) Skip(V());
                else V();
            }

            found.Add(id, new Part(skeleton, data[start..end], hint, type, bits, data[values..pos]));
        }

        Need(V() == 7 && data.AsSpan(pos).IndexOfAnyExcept((byte)0) < 0 && indices.Distinct().Count() == n);
        foreach (var id in indices)
            Parts.Add(found[id]);
    }

    internal byte[] Pack(IReadOnlyList<Part> parts)
    {
        using var ms = new MemoryStream();
        void Bytes(params byte[] b) => ms.Write(b);
        void Num(int n)
        {
            var x = (uint)(Math.Abs(n) * 2 + (n < 0 ? 1 : 0));
            while (x > 127)
            {
                ms.WriteByte((byte)(x | 128));
                x >>= 7;
            }
            ms.WriteByte((byte)x);
        }
        void Str(string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            Num(b.Length);
            Bytes(b);
        }

        Bytes(data[..prefix]);
        var types = classes.ToList();
        if (parts.Any(p => p.Type == Spline) && !types.Contains(Spline))
        {
            Num(2); Str(Spline); Num(0); Num(types.IndexOf("hkaAnimation")); Num(13);
            string[] names = ["numFrames", "numBlocks", "maxFramesPerBlock", "maskAndQuantizationSize", "blockDuration", "blockInverseDuration", "frameDuration", "blockOffsets", "floatBlockOffsets", "transformOffsets", "floatOffsets", "data", "endian"];
            int[] kinds = [2, 2, 2, 2, 3, 3, 3, 18, 18, 18, 18, 17, 2];
            for (var i = 0; i < 13; i++) { Str(names[i]); Num(kinds[i]); }
            types.Add(Spline);
        }

        var off = version == 5 ? 1 : 2;
        Bytes(8, 2, 1, 2, 7, 25, 25, 4, 8, 10, (byte)(6 << off));
        for (var j = 0; j < 2; j++)
        {
            Num(parts.Count);
            for (var k = parts.Count - 1; k >= 0; k--)
                Num(4 + 2 * k - j);
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[parts.Count - 1 - i];
            Num(4); Num(types.IndexOf("hkaAnimationBinding"));
            Bytes((byte)((7 | (p.Hint == 0 ? 0 : version == 5 ? 32 : 16)) << off));
            Str(p.Skeleton); Num(4 + i * 2); Bytes(p.Indices);
            if (p.Hint != 0) Num(p.Hint);
            Need(types.Contains(p.Type));
            Num(4); Num(types.IndexOf(p.Type));
            var mask = p.Bits << off;
            var maskBytes = p.Type is Interleaved or Quantized ? 2 : 3;
            for (var k = 0; k < maskBytes; k++)
                Bytes((byte)(mask >> (k * 8)));
            Bytes(p.Values);
        }

        Num(7);
        var result = ms.ToArray();
        var check = new HavokMotionContainer(result).Parts;
        Need(check.Count == parts.Count);
        foreach (var (a, b) in parts.Zip(check))
            Need(a.Type == b.Type && a.Skeleton == b.Skeleton && a.Hint == b.Hint && a.Bits == b.Bits
                && a.Indices.AsSpan().SequenceEqual(b.Indices) && a.Values.AsSpan().SequenceEqual(b.Values));
        return result;
    }

    private int V()
    {
        uint result = 0;
        for (var shift = 0; shift <= 28; shift += 7)
        {
            var b = data[pos++];
            result |= (uint)(b & 127) << shift;
            if (b < 128) return (int)(result >> 1) * ((result & 1) != 0 ? -1 : 1);
        }
        throw new InvalidDataException("Unsupported Havok varint.");
    }

    private string Word()
    {
        var size = V();
        if (size < 0) return strings[-size];
        Need(size <= 4096);
        var s = Encoding.UTF8.GetString(data, pos, size);
        pos += size;
        if (size > 0) strings.Add(s);
        return s;
    }

    private static void Need(bool ok)
    {
        if (!ok) throw new InvalidDataException("Unsupported Havok motion container.");
    }

    private void Skip(int n)
    {
        Need(n >= 0 && n <= data.Length - pos);
        pos += n;
    }

    private void Numbers()
    {
        var n = V();
        Need(n is >= 0 and < 2_000_000);
        if (n != 0)
        {
            Need(V() == 4);
            for (var i = 0; i < n; i++) V();
        }
    }

    private int Mask(int bytes)
    {
        var value = 0;
        for (var i = 0; i < bytes; i++)
            value |= data[pos++] << (8 * i);
        return value;
    }
}
