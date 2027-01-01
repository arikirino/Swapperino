namespace Swapperino.Models;

public enum EquipSlotKind
{
    Unknown = 0,
    Head,
    Body,
    Hands,
    Legs,
    Feet,
    Ears,
    Neck,
    Wrists,
    RFinger,
    LFinger,
    MainHand,
    OffHand,
}

public static class EquipSlotHelpers
{
    public static string ToSuffix(this EquipSlotKind slot) => slot switch
    {
        EquipSlotKind.Head => "met",
        EquipSlotKind.Body => "top",
        EquipSlotKind.Hands => "glv",
        EquipSlotKind.Legs => "dwn",
        EquipSlotKind.Feet => "sho",
        EquipSlotKind.Ears => "ear",
        EquipSlotKind.Neck => "nek",
        EquipSlotKind.Wrists => "wrs",
        EquipSlotKind.RFinger => "rir",
        EquipSlotKind.LFinger => "ril",
        _ => string.Empty,
    };

    public static string ToPenumbraSlot(this EquipSlotKind slot) => slot switch
    {
        EquipSlotKind.Head => "Head",
        EquipSlotKind.Body => "Body",
        EquipSlotKind.Hands => "Hands",
        EquipSlotKind.Legs => "Legs",
        EquipSlotKind.Feet => "Feet",
        EquipSlotKind.Ears => "Ears",
        EquipSlotKind.Neck => "Neck",
        EquipSlotKind.Wrists => "Wrists",
        EquipSlotKind.RFinger => "RFinger",
        EquipSlotKind.LFinger => "LFinger",
        EquipSlotKind.MainHand => "MainHand",
        EquipSlotKind.OffHand => "OffHand",
        _ => string.Empty,
    };

    public static string ToDisplayName(this EquipSlotKind slot) => slot switch
    {
        EquipSlotKind.Head => "Head",
        EquipSlotKind.Body => "Body",
        EquipSlotKind.Hands => "Hands",
        EquipSlotKind.Legs => "Legs",
        EquipSlotKind.Feet => "Feet",
        EquipSlotKind.Ears => "Earrings",
        EquipSlotKind.Neck => "Necklace",
        EquipSlotKind.Wrists => "Bracelet",
        EquipSlotKind.RFinger => "Right Ring",
        EquipSlotKind.LFinger => "Left Ring",
        EquipSlotKind.MainHand => "Main Hand",
        EquipSlotKind.OffHand => "Off Hand",
        _ => "Unknown",
    };

    public static bool IsAccessory(this EquipSlotKind slot) => slot is
        EquipSlotKind.Ears or EquipSlotKind.Neck or EquipSlotKind.Wrists
        or EquipSlotKind.RFinger or EquipSlotKind.LFinger;

    public static bool IsWeapon(this EquipSlotKind slot) => slot is
        EquipSlotKind.MainHand or EquipSlotKind.OffHand;

    public static bool IsArmor(this EquipSlotKind slot) => slot is
        EquipSlotKind.Head or EquipSlotKind.Body or EquipSlotKind.Hands
        or EquipSlotKind.Legs or EquipSlotKind.Feet;

    public static int ToEqdpBitShift(this EquipSlotKind slot) => slot switch
    {
        EquipSlotKind.Head or EquipSlotKind.Ears => 0,
        EquipSlotKind.Body or EquipSlotKind.Neck => 2,
        EquipSlotKind.Hands or EquipSlotKind.Wrists => 4,
        EquipSlotKind.Legs or EquipSlotKind.RFinger => 6,
        EquipSlotKind.Feet or EquipSlotKind.LFinger => 8,
        _ => 0,
    };

    public static EquipSlotKind FromSuffix(string suffix) => suffix.ToLowerInvariant() switch
    {
        "met" => EquipSlotKind.Head,
        "top" => EquipSlotKind.Body,
        "glv" => EquipSlotKind.Hands,
        "dwn" => EquipSlotKind.Legs,
        "sho" => EquipSlotKind.Feet,
        "ear" => EquipSlotKind.Ears,
        "nek" => EquipSlotKind.Neck,
        "wrs" => EquipSlotKind.Wrists,
        "rir" => EquipSlotKind.RFinger,
        "ril" => EquipSlotKind.LFinger,
        _ => EquipSlotKind.Unknown,
    };

    public static EquipSlotKind FromPenumbraSlot(string slot) => slot.ToLowerInvariant() switch
    {
        "head" => EquipSlotKind.Head,
        "body" => EquipSlotKind.Body,
        "hands" => EquipSlotKind.Hands,
        "legs" => EquipSlotKind.Legs,
        "feet" => EquipSlotKind.Feet,
        "ears" => EquipSlotKind.Ears,
        "neck" => EquipSlotKind.Neck,
        "wrists" => EquipSlotKind.Wrists,
        "rfinger" => EquipSlotKind.RFinger,
        "lfinger" => EquipSlotKind.LFinger,
        "mainhand" => EquipSlotKind.MainHand,
        "offhand" => EquipSlotKind.OffHand,
        _ => EquipSlotKind.Unknown,
    };
}

public sealed class GameItemEntry
{
    public uint RowId { get; init; }
    public string Name { get; init; } = string.Empty;
    public uint IconId { get; init; }
    public EquipSlotKind Slot { get; init; }
    public ushort PrimaryId { get; init; }
    public ushort SecondaryId { get; init; }
    public byte Variant { get; init; }
    public string SearchKey { get; init; } = string.Empty;

    public string ModelCode => Slot.IsWeapon()
        ? $"w{PrimaryId:D4}/b{SecondaryId:D4} v{Variant}"
        : Slot.IsAccessory()
            ? $"a{PrimaryId:D4} v{Variant}"
            : $"e{PrimaryId:D4} v{Variant}";
}

public enum PoseKind
{
    None = 0,
    Standing,
    Chair,
    Ground,
    Sleep,
}

public sealed class GameEmoteEntry
{
    public uint RowId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string SlashCommand { get; init; } = string.Empty;
    public uint IconId { get; init; }
    public bool IsLooping { get; init; }
    public bool IsPose => PoseKind != PoseKind.None;
    public PoseKind PoseKind { get; init; }
    public int PoseIndex { get; init; }
    public List<string> TimelineKeys { get; init; } = [];
    public string PrimaryTimelineKey { get; init; } = string.Empty;
    public string PrimaryLeafName { get; init; } = string.Empty;
    public string? IntroTimelineKey { get; init; }
    public bool HasAnimatedIntro { get; init; }
    public string SearchKey { get; init; } = string.Empty;
}

public sealed class ModSummary
{
    public string DirectoryName { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string SearchKey { get; init; } = string.Empty;
    public bool IsClassified { get; set; }
    public bool HasGear { get; set; }
    public bool HasAnims { get; set; }
}

public sealed class DetectedGearItem
{
    public string Key { get; init; } = string.Empty;
    public EquipSlotKind Slot { get; init; }
    public ushort PrimaryId { get; init; }
    public ushort SecondaryId { get; init; }
    public byte Variant { get; init; }
    public bool HasExplicitVariant { get; init; }
    public GameItemEntry? MatchedItem { get; init; }
    public List<GameItemEntry> AllMatchingItems { get; init; } = [];
    public int FileCount { get; set; }
    public int ManipulationCount { get; set; }
    public HashSet<string> OptionNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    // User's selected swap target (null = leave unchanged)
    public GameItemEntry? TargetItem { get; set; }

    public string DisplayName => MatchedItem?.Name ?? $"{Slot.ToDisplayName()} ({ModelCode})";

    public string ModelCode => Slot.IsWeapon()
        ? $"w{PrimaryId:D4}/b{SecondaryId:D4} v{Variant}"
        : Slot.IsAccessory()
            ? $"a{PrimaryId:D4} v{Variant}"
            : $"e{PrimaryId:D4} v{Variant}";
}

public sealed class DetectedAnimGroup
{
    public string Key { get; init; } = string.Empty;
    public GameEmoteEntry? MatchedEmote { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public bool IsLooping { get; init; }
    public HashSet<string> TimelineKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> PapGamePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> TmbGamePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> InternalAnimNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> SkeletonIds { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> OptionNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    // User's selected target emote (null = leave unchanged)
    public GameEmoteEntry? TargetEmote { get; set; }

    // When true and target has an intro (_start), replace intro timeline with zero-length skip
    public bool SkipIntro { get; set; }
}

public sealed class ModScanResult
{
    public string ModDirectory { get; init; } = string.Empty;
    public string ModDisplayName { get; init; } = string.Empty;
    public string ModFullPath { get; init; } = string.Empty;
    public int FileVersion { get; init; }
    public List<DetectedGearItem> GearItems { get; } = [];
    public List<DetectedAnimGroup> AnimGroups { get; } = [];
    public string? ErrorMessage { get; set; }
}

public sealed class SwapOperationResult
{
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
    public string TargetModDir { get; init; } = string.Empty;
    public string? BackupDir { get; init; }
    public int PathsRewritten { get; init; }
    public int ManipulationsUpdated { get; init; }
    public int BinaryFilesPatched { get; init; }
    public List<string> Warnings { get; } = [];
}

public enum UsedItemHighlightMode
{
    Red = 0,
    GreyOut = 1,
    Off = 2,
}

public readonly record struct GearModelKey(EquipSlotKind Slot, ushort PrimaryId, ushort SecondaryId);

public readonly record struct GearVariantKey(EquipSlotKind Slot, ushort PrimaryId, ushort SecondaryId, byte Variant);

public sealed class ModUsageIndex
{
    public static readonly ModUsageIndex Empty = new([], [], []);

    private readonly Dictionary<GearModelKey, List<(string Dir, string Name)>> anyVariantGear;
    private readonly Dictionary<GearVariantKey, List<(string Dir, string Name)>> exactVariantGear;
    private readonly Dictionary<uint, List<(string Dir, string Name)>> emotes;

    private ModUsageIndex(
        Dictionary<GearModelKey, List<(string Dir, string Name)>> anyVariantGear,
        Dictionary<GearVariantKey, List<(string Dir, string Name)>> exactVariantGear,
        Dictionary<uint, List<(string Dir, string Name)>> emotes)
    {
        this.anyVariantGear = anyVariantGear;
        this.exactVariantGear = exactVariantGear;
        this.emotes = emotes;
    }

    public static EquipSlotKind CanonicalSlot(EquipSlotKind slot) =>
        slot == EquipSlotKind.OffHand ? EquipSlotKind.MainHand : slot;

    public bool HasOtherModUsing(GameItemEntry item, string excludeModDir)
    {
        var slot = CanonicalSlot(item.Slot);
        if (anyVariantGear.TryGetValue(new GearModelKey(slot, item.PrimaryId, item.SecondaryId), out var anyList)
            && ContainsOther(anyList, excludeModDir))
            return true;

        if (exactVariantGear.TryGetValue(new GearVariantKey(slot, item.PrimaryId, item.SecondaryId, item.Variant), out var exactList)
            && ContainsOther(exactList, excludeModDir))
            return true;

        return false;
    }

    public List<string> GetOtherModsUsing(GameItemEntry item, string excludeModDir)
    {
        var slot = CanonicalSlot(item.Slot);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();

        if (anyVariantGear.TryGetValue(new GearModelKey(slot, item.PrimaryId, item.SecondaryId), out var anyList))
            CollectOtherNames(anyList, excludeModDir, seen, names);

        if (exactVariantGear.TryGetValue(new GearVariantKey(slot, item.PrimaryId, item.SecondaryId, item.Variant), out var exactList))
            CollectOtherNames(exactList, excludeModDir, seen, names);

        return names;
    }

    public bool HasOtherModUsing(GameEmoteEntry emote, string excludeModDir) =>
        emotes.TryGetValue(emote.RowId, out var list) && ContainsOther(list, excludeModDir);

    public List<string> GetOtherModsUsing(GameEmoteEntry emote, string excludeModDir)
    {
        var names = new List<string>();
        if (emotes.TryGetValue(emote.RowId, out var list))
            CollectOtherNames(list, excludeModDir, new HashSet<string>(StringComparer.OrdinalIgnoreCase), names);
        return names;
    }

    private static bool ContainsOther(List<(string Dir, string Name)> list, string excludeModDir)
    {
        foreach (var (dir, _) in list)
        {
            if (!dir.Equals(excludeModDir, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void CollectOtherNames(
        List<(string Dir, string Name)> list,
        string excludeModDir,
        HashSet<string> seenDirs,
        List<string> outNames)
    {
        foreach (var (dir, name) in list)
        {
            if (!dir.Equals(excludeModDir, StringComparison.OrdinalIgnoreCase) && seenDirs.Add(dir))
                outNames.Add(name);
        }
    }

    public sealed class Builder
    {
        private readonly Dictionary<GearModelKey, List<(string Dir, string Name)>> anyVariantGear = [];
        private readonly Dictionary<GearVariantKey, List<(string Dir, string Name)>> exactVariantGear = [];
        private readonly Dictionary<uint, List<(string Dir, string Name)>> emotes = [];

        public void AddModUsage(
            string modDir,
            string modDisplayName,
            HashSet<GearModelKey> anyGear,
            HashSet<GearVariantKey> exactGear,
            HashSet<uint> emoteIds)
        {
            var entry = (modDir, modDisplayName);

            foreach (var key in anyGear)
            {
                if (!anyVariantGear.TryGetValue(key, out var list))
                    anyVariantGear[key] = list = [];
                list.Add(entry);
            }

            foreach (var key in exactGear)
            {
                if (!exactVariantGear.TryGetValue(key, out var list))
                    exactVariantGear[key] = list = [];
                list.Add(entry);
            }

            foreach (var id in emoteIds)
            {
                if (!emotes.TryGetValue(id, out var list))
                    emotes[id] = list = [];
                list.Add(entry);
            }
        }

        public ModUsageIndex Build() => new(anyVariantGear, exactVariantGear, emotes);
    }
}

public sealed class SwapHistoryEntry
{
    public DateTime Timestamp { get; set; } = DateTime.Now;
    public string Kind { get; set; } = "Gear";
    public string SourceModDir { get; set; } = string.Empty;
    public string TargetModDir { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string? BackupDir { get; set; }
    public bool WasInPlace { get; set; }
}
