using System.Text;

namespace Swapperino.Services;

public static class PapFileHelper
{
    private const int EntrySize = 40;
    private const int NameFieldSize = 32;

    /// <summary>
    /// Reads the internal animation names from a .pap file header without touching Havok data.
    /// </summary>
    public static List<string> ReadAnimationNames(string filePath)
    {
        var names = new List<string>();
        try
        {
            if (!File.Exists(filePath)) return names;
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 26) return names;

            using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
            var magic = br.ReadBytes(4);
            if (magic[0] != (byte)'p' || magic[1] != (byte)'a' || magic[2] != (byte)'p' || magic[3] != (byte)' ')
                return names;

            fs.Seek(0x08, SeekOrigin.Begin);
            var animCount = br.ReadUInt16();
            fs.Seek(0x0E, SeekOrigin.Begin);
            var infoOffset = br.ReadInt32();

            if (animCount == 0 || infoOffset < 26 || infoOffset + (long)animCount * EntrySize > fs.Length)
                return names;

            for (var i = 0; i < animCount; i++)
            {
                fs.Seek(infoOffset + i * EntrySize, SeekOrigin.Begin);
                var raw = br.ReadBytes(NameFieldSize);
                var nullIdx = Array.IndexOf(raw, (byte)0);
                var len = nullIdx >= 0 ? nullIdx : raw.Length;
                var name = Encoding.ASCII.GetString(raw, 0, len).Trim();
                if (!string.IsNullOrEmpty(name))
                    names.Add(name);
            }
        }
        catch
        {
            // Ignore unreadable or non-standard .pap files
        }

        return names;
    }

    /// <summary>
    /// Renames a .pap file using full structured rewriting (32-byte header + embedded TMLB C009 cue
    /// + Havok hit-reaction splicing/removal for default standing idle). Optionally replaces the
    /// timeline with a zero-length skipped intro. Falls back to simple header patching if the file
    /// has an unusual layout.
    /// </summary>
    public static bool RenamePapFile(
        string filePath,
        string targetInternalName,
        byte[]? vanillaTargetBytes,
        bool skipIntro,
        out string? warning)
    {
        warning = null;
        if (string.IsNullOrWhiteSpace(targetInternalName) || !File.Exists(filePath))
            return false;

        try
        {
            var doc = PapDocument.ReadFromFile(filePath);
            PapDocument? vanillaDoc = null;
            if (vanillaTargetBytes is { Length: > 0 })
            {
                try { vanillaDoc = new PapDocument(vanillaTargetBytes); }
                catch { vanillaDoc = null; }
            }

            var resolvedTargetName = vanillaDoc?.MainAnimationName ?? targetInternalName;
            doc = doc.Rename(resolvedTargetName, vanillaDoc);
            if (skipIntro)
                doc = doc.WithSkippedIntro();

            File.WriteAllBytes(filePath, doc.Save());
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            // Fallback to safe fixed-size 32-byte header patch
            var fallbackOk = PatchAnimationNames(filePath, [targetInternalName], out var patchWarn);
            var extra = skipIntro ? " Couldn't skip intro on this file's layout." : string.Empty;
            warning = string.IsNullOrEmpty(patchWarn)
                ? $"Used basic header rename for {Path.GetFileName(filePath)} ({ex.Message}).{extra}"
                : $"{patchWarn}{extra}";
            return fallbackOk;
        }
        catch (Exception ex)
        {
            warning = $"Couldn't patch {Path.GetFileName(filePath)}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Creates a zero-length skipped-intro .pap from a vanilla intro .pap so the game jumps straight to the loop.
    /// </summary>
    public static bool TryCreateSkippedIntroPap(byte[] vanillaIntroBytes, out byte[]? result, out string? warning)
    {
        result = null;
        warning = null;
        try
        {
            var doc = new PapDocument(vanillaIntroBytes);
            result = doc.WithSkippedIntro().Save();
            return true;
        }
        catch (Exception ex)
        {
            warning = $"Couldn't build skip-intro animation: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Patches animation name slots (fixed 32-byte null-padded ASCII fields) in a .pap file.
    /// Never changes file size or offsets, so Havok and timeline blocks stay intact.
    /// </summary>
    public static bool PatchAnimationNames(string filePath, IReadOnlyList<string> targetNames, out string? warning)
    {
        warning = null;
        if (targetNames.Count == 0 || !File.Exists(filePath))
            return false;

        try
        {
            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Length < 26) return false;
            if (bytes[0] != (byte)'p' || bytes[1] != (byte)'a' || bytes[2] != (byte)'p' || bytes[3] != (byte)' ')
                return false;

            var animCount = BitConverter.ToUInt16(bytes, 0x08);
            var infoOffset = BitConverter.ToInt32(bytes, 0x0E);
            if (animCount == 0 || infoOffset < 26 || infoOffset + (long)animCount * EntrySize > bytes.Length)
                return false;

            var modified = false;
            for (var i = 0; i < animCount; i++)
            {
                var target = i < targetNames.Count ? targetNames[i] : targetNames[0];
                var encoded = Encoding.ASCII.GetBytes(target);
                if (encoded.Length >= NameFieldSize)
                {
                    warning = $"Animation key '{target}' was truncated to 31 characters in {Path.GetFileName(filePath)}.";
                    Array.Resize(ref encoded, NameFieldSize - 1);
                }

                var slotOffset = infoOffset + i * EntrySize;
                Array.Clear(bytes, slotOffset, NameFieldSize);
                Array.Copy(encoded, 0, bytes, slotOffset, encoded.Length);
                modified = true;
            }

            if (modified)
                File.WriteAllBytes(filePath, bytes);

            return modified;
        }
        catch (Exception ex)
        {
            warning = $"Couldn't patch {Path.GetFileName(filePath)}: {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Performs exact same-length ASCII token replacements inside binary .mdl / .mtrl files.
    /// Because lengths are identical, all internal string table offsets remain 100% valid.
    /// </summary>
    public static bool PatchSameLengthAsciiTokens(string filePath, IReadOnlyList<(string OldToken, string NewToken)> replacements)
    {
        if (replacements.Count == 0 || !File.Exists(filePath))
            return false;

        var validPairs = new List<(byte[] OldBytes, byte[] NewBytes)>();
        foreach (var (oldTok, newTok) in replacements)
        {
            if (string.IsNullOrEmpty(oldTok) || string.IsNullOrEmpty(newTok)) continue;
            if (oldTok.Length != newTok.Length) continue;
            if (string.Equals(oldTok, newTok, StringComparison.OrdinalIgnoreCase)) continue;
            validPairs.Add((Encoding.ASCII.GetBytes(oldTok.ToLowerInvariant()), Encoding.ASCII.GetBytes(newTok.ToLowerInvariant())));
        }

        if (validPairs.Count == 0)
            return false;

        var data = File.ReadAllBytes(filePath);
        var modified = false;

        foreach (var (oldBytes, newBytes) in validPairs)
        {
            var len = oldBytes.Length;
            for (var i = 0; i <= data.Length - len; i++)
            {
                var match = true;
                for (var j = 0; j < len; j++)
                {
                    var b = data[i + j];
                    // Case-insensitive ASCII comparison
                    if (b is >= (byte)'A' and <= (byte)'Z')
                        b = (byte)(b + 32);
                    if (b != oldBytes[j])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    Array.Copy(newBytes, 0, data, i, len);
                    modified = true;
                    i += len - 1;
                }
            }
        }

        if (modified)
            File.WriteAllBytes(filePath, data);

        return modified;
    }
}
