using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Lumina.Excel.Sheets;
using Swapperino.Models;

namespace Swapperino.Services;

public sealed class GameDataService
{
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;

    private readonly List<GameItemEntry> allItems = [];
    private readonly Dictionary<EquipSlotKind, List<GameItemEntry>> itemsBySlot = [];
    private readonly Dictionary<uint, GameItemEntry> itemsByRowId = [];
    private readonly Dictionary<(EquipSlotKind Slot, ushort Primary, ushort Secondary, byte Variant), List<GameItemEntry>> itemsByModel = [];
    private readonly Dictionary<(EquipSlotKind Slot, ushort Primary, ushort Secondary), List<GameItemEntry>> itemsByModelAnyVariant = [];

    private readonly List<GameEmoteEntry> allEmotes = [];
    private readonly Dictionary<string, GameEmoteEntry> emoteByTimelineKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GameEmoteEntry> emoteByLeafName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, bool> timelineLoopMap = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<GameItemEntry> AllItems => allItems;
    public IReadOnlyList<GameEmoteEntry> AllEmotes => allEmotes;

    public GameDataService(IDataManager dataManager, IPluginLog log)
    {
        this.dataManager = dataManager;
        this.log = log;
        LoadItems();
        LoadEmotes();
    }

    private void LoadItems()
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Item>();
            if (sheet == null) return;

            foreach (var row in sheet)
            {
                var name = row.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var slot = MapEquipSlot(row.EquipSlotCategory.ValueNullable);
                if (slot == EquipSlotKind.Unknown)
                    continue;

                var modelMain = row.ModelMain;
                if (modelMain == 0)
                    continue;

                ushort primary;
                ushort secondary;
                byte variant;

                if (slot.IsWeapon())
                {
                    primary = (ushort)(modelMain & 0xFFFF);
                    secondary = (ushort)((modelMain >> 16) & 0xFFFF);
                    variant = (byte)((modelMain >> 32) & 0xFF);
                }
                else
                {
                    primary = (ushort)(modelMain & 0xFFFF);
                    secondary = 0;
                    variant = (byte)((modelMain >> 16) & 0xFF);
                }

                if (primary == 0)
                    continue;

                var entry = new GameItemEntry
                {
                    RowId = row.RowId,
                    Name = name,
                    IconId = row.Icon,
                    Slot = slot,
                    PrimaryId = primary,
                    SecondaryId = secondary,
                    Variant = variant == 0 ? (byte)1 : variant,
                    SearchKey = $"{name.ToLowerInvariant()} {row.RowId} {(slot.IsWeapon() ? $"w{primary:D4}" : slot.IsAccessory() ? $"a{primary:D4}" : $"e{primary:D4}")}",
                };

                allItems.Add(entry);
                itemsByRowId[entry.RowId] = entry;

                if (!itemsBySlot.TryGetValue(slot, out var slotList))
                {
                    slotList = [];
                    itemsBySlot[slot] = slotList;
                }
                slotList.Add(entry);

                var exactKey = (slot, entry.PrimaryId, entry.SecondaryId, entry.Variant);
                if (!itemsByModel.TryGetValue(exactKey, out var exactList))
                {
                    exactList = [];
                    itemsByModel[exactKey] = exactList;
                }
                exactList.Add(entry);

                var anyKey = (slot, entry.PrimaryId, entry.SecondaryId);
                if (!itemsByModelAnyVariant.TryGetValue(anyKey, out var anyList))
                {
                    anyList = [];
                    itemsByModelAnyVariant[anyKey] = anyList;
                }
                anyList.Add(entry);
            }

            allItems.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            foreach (var list in itemsBySlot.Values)
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            log.Info($"Loaded {allItems.Count} equippable items.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to load Item sheet.");
        }
    }

    private void LoadEmotes()
    {
        try
        {
            var timelineSheet = dataManager.GetExcelSheet<ActionTimeline>();
            var animatedIds = new HashSet<uint>();
            if (timelineSheet != null)
            {
                foreach (var tl in timelineSheet)
                {
                    var key = tl.Key.ExtractText();
                    if (!string.IsNullOrWhiteSpace(key))
                        timelineLoopMap[key] = tl.IsLoop;
                    if (tl.ActionTimelineIDMode == 1)
                        animatedIds.Add(tl.RowId);
                }
            }

            var emoteSheet = dataManager.GetExcelSheet<Emote>();
            var poseIcons = new Dictionary<PoseKind, uint>();
            if (emoteSheet != null)
            {
                foreach (var row in emoteSheet)
                {
                    var name = row.Name.ExtractText();
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    var keys = new List<string>();
                    var isLooping = false;
                    string? introKey = null;
                    var hasAnimatedIntro = false;

                    for (var i = 0; i < row.ActionTimeline.Count; i++)
                    {
                        var tlRef = row.ActionTimeline[i];
                        var tl = tlRef.ValueNullable;
                        if (tl == null) continue;
                        var key = tl.Value.Key.ExtractText();
                        if (string.IsNullOrWhiteSpace(key)) continue;
                        if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
                            keys.Add(key);
                        if (tl.Value.IsLoop)
                            isLooping = true;

                        if (i == 1 && key.EndsWith("_start", StringComparison.OrdinalIgnoreCase))
                        {
                            introKey = key;
                            hasAnimatedIntro = animatedIds.Contains(tlRef.RowId);
                        }
                    }

                    if (keys.Count == 0)
                        continue;

                    var slash = row.TextCommand.ValueNullable?.Command.ExtractText() ?? string.Empty;
                    if (slash.Equals("/cpose", StringComparison.OrdinalIgnoreCase))
                        poseIcons.TryAdd(PoseKind.Standing, row.Icon);
                    else if (slash.Equals("/sit", StringComparison.OrdinalIgnoreCase))
                        poseIcons.TryAdd(PoseKind.Chair, row.Icon);
                    else if (slash.Equals("/groundsit", StringComparison.OrdinalIgnoreCase))
                        poseIcons.TryAdd(PoseKind.Ground, row.Icon);
                    else if (slash.Equals("/doze", StringComparison.OrdinalIgnoreCase))
                        poseIcons.TryAdd(PoseKind.Sleep, row.Icon);

                    var primaryKey = keys[0];
                    var primaryLeaf = ExtractLeafName(primaryKey);

                    var entry = new GameEmoteEntry
                    {
                        RowId = row.RowId,
                        Name = name,
                        SlashCommand = slash,
                        IconId = row.Icon,
                        IsLooping = isLooping || keys.Count > 1 || primaryKey.EndsWith("_loop", StringComparison.OrdinalIgnoreCase),
                        TimelineKeys = keys,
                        PrimaryTimelineKey = primaryKey,
                        PrimaryLeafName = primaryLeaf,
                        IntroTimelineKey = introKey,
                        HasAnimatedIntro = hasAnimatedIntro,
                        SearchKey = $"{name.ToLowerInvariant()} {slash.ToLowerInvariant()} {primaryKey.ToLowerInvariant()}",
                    };

                    allEmotes.Add(entry);

                    foreach (var k in keys)
                    {
                        emoteByTimelineKey.TryAdd(k, entry);
                        var leaf = ExtractLeafName(k);
                        if (!string.IsNullOrEmpty(leaf))
                            emoteByLeafName.TryAdd(leaf, entry);
                    }
                }
            }

            // Add standard character poses (Standing, Chair, Ground, Sleep) using real emote icons
            LoadPoses(poseIcons);

            allEmotes.Sort((a, b) =>
            {
                if (a.IsPose != b.IsPose) return a.IsPose ? 1 : -1;
                if (a.IsPose)
                {
                    var k = a.PoseKind.CompareTo(b.PoseKind);
                    return k != 0 ? k : a.PoseIndex.CompareTo(b.PoseIndex);
                }
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            log.Info($"Loaded {allEmotes.Count} emotes and poses.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to load Emote sheet.");
        }
    }

    private void LoadPoses(Dictionary<PoseKind, uint> poseIcons)
    {
        uint nextPoseRowId = 900_000;
        void AddPose(PoseKind kind, int index, string papKey, string? aliasKey, string? startKey)
        {
            // Check if this pose exists in game files for either Midlander male or female
            if (ResolveGamePapPath(201, papKey) == null && ResolveGamePapPath(101, papKey) == null)
                return;

            var kindLabel = kind switch
            {
                PoseKind.Standing => "Standing",
                PoseKind.Chair => "Chair",
                PoseKind.Ground => "Ground",
                PoseKind.Sleep => "Sleep",
                _ => "Pose",
            };
            var icon = poseIcons.GetValueOrDefault(kind, 0u);

            var name = index == 0 ? $"{kindLabel}: Default" : $"{kindLabel}: Pose {index}";
            var keys = new List<string> { papKey };
            var hasIntro = startKey != null && (ResolveGamePapPath(201, startKey) != null || ResolveGamePapPath(101, startKey) != null);
            if (hasIntro && startKey != null)
                keys.Add(startKey);

            var entry = new GameEmoteEntry
            {
                RowId = nextPoseRowId++,
                Name = name,
                SlashCommand = "/cpose",
                IconId = icon,
                IsLooping = true,
                PoseKind = kind,
                PoseIndex = index,
                TimelineKeys = keys,
                PrimaryTimelineKey = papKey,
                PrimaryLeafName = ExtractLeafName(papKey),
                IntroTimelineKey = hasIntro ? startKey : null,
                HasAnimatedIntro = hasIntro,
                SearchKey = $"{name.ToLowerInvariant()} pose cpose {papKey.ToLowerInvariant()} {(aliasKey ?? "").ToLowerInvariant()}",
            };

            allEmotes.Add(entry);
            emoteByTimelineKey.TryAdd(papKey, entry);
            emoteByLeafName.TryAdd(ExtractLeafName(papKey), entry);
            if (!string.IsNullOrEmpty(aliasKey))
                emoteByTimelineKey.TryAdd(aliasKey, entry);
            if (hasIntro && startKey != null)
            {
                emoteByTimelineKey.TryAdd(startKey, entry);
                emoteByLeafName.TryAdd(ExtractLeafName(startKey), entry);
            }
        }

        AddPose(PoseKind.Standing, 0, "resident/idle", "normal/idle", null);
        AddPose(PoseKind.Chair, 0, "emote/sit", null, null);
        AddPose(PoseKind.Ground, 0, "emote/jmn", null, null);
        AddPose(PoseKind.Sleep, 0, "emote/bed_liedown_loop", null, "emote/bed_liedown_start");

        foreach (var (kind, prefix) in new[] { (PoseKind.Standing, ""), (PoseKind.Chair, "s_"), (PoseKind.Ground, "j_"), (PoseKind.Sleep, "l_") })
        {
            for (var i = 1; i < 10; i++)
                AddPose(kind, i, $"emote/{prefix}pose{i:00}_loop", null, $"emote/{prefix}pose{i:00}_start");
        }
    }

    public static int GetParentRaceId(int raceId) => raceId switch
    {
        101 => 0,
        201 => 101,
        1201 => 1101,
        1501 => 901,
        1601 => 1001,
        _ => (raceId / 100) % 2 == 0 ? 201 : 101,
    };

    public static int ParseRaceIdFromSkeleton(string skeletonCode)
    {
        if (skeletonCode.Length >= 5 && (skeletonCode[0] == 'c' || skeletonCode[0] == 'C')
            && int.TryParse(skeletonCode.AsSpan(1, 4), out var race))
            return race;
        return 201;
    }

    /// <summary>
    /// Resolves a game .pap path for a race using FFXIV's race fallback chain.
    /// </summary>
    public string? ResolveGamePapPath(int raceId, string timelineKey)
    {
        var clean = timelineKey.Replace('\\', '/');
        if (clean.StartsWith("bt_common/", StringComparison.OrdinalIgnoreCase))
            clean = clean["bt_common/".Length..];
        if (clean.Equals("normal/idle", StringComparison.OrdinalIgnoreCase))
            clean = "resident/idle";

        for (var r = raceId; r != 0; r = GetParentRaceId(r))
        {
            var route = $"chara/human/c{r:0000}/animation/a0001/bt_common/{clean}.pap";
            if (dataManager.FileExists(route))
                return route;
        }

        return null;
    }

    public byte[]? GetGameFileBytes(string gamePath)
    {
        try
        {
            return dataManager.FileExists(gamePath) ? dataManager.GetFile(gamePath)?.Data : null;
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Could not read game file {Path}", gamePath);
            return null;
        }
    }

    public IReadOnlyList<GameItemEntry> GetItemsForSlot(EquipSlotKind slot)
    {
        if (slot == EquipSlotKind.Unknown)
            return allItems;
        return itemsBySlot.TryGetValue(slot, out var list) ? list : [];
    }

    public List<GameItemEntry> FindItemsByModel(EquipSlotKind slot, ushort primaryId, ushort secondaryId, byte variant, bool hasExplicitVariant)
    {
        if (hasExplicitVariant && itemsByModel.TryGetValue((slot, primaryId, secondaryId, variant), out var exact))
            return exact;
        if (itemsByModelAnyVariant.TryGetValue((slot, primaryId, secondaryId), out var any))
            return any;
        return [];
    }

    public GameEmoteEntry? FindEmoteByTimelineOrLeaf(string keyOrLeaf)
    {
        if (string.IsNullOrWhiteSpace(keyOrLeaf))
            return null;

        if (emoteByTimelineKey.TryGetValue(keyOrLeaf, out var exact))
            return exact;

        var leaf = ExtractLeafName(keyOrLeaf);
        if (!string.IsNullOrEmpty(leaf) && emoteByLeafName.TryGetValue(leaf, out var byLeaf))
            return byLeaf;

        return null;
    }

    public bool IsTimelineLooping(string key) => timelineLoopMap.TryGetValue(key, out var loop) && loop;

    public unsafe Dictionary<EquipSlotKind, GameItemEntry> GetCurrentlyEquippedItems()
    {
        var result = new Dictionary<EquipSlotKind, GameItemEntry>();
        try
        {
            var invMgr = InventoryManager.Instance();
            if (invMgr == null) return result;

            var container = invMgr->GetInventoryContainer(InventoryType.EquippedItems);
            if (container == null) return result;

            // FFXIV EquippedItems slot order:
            // 0=MainHand, 1=OffHand, 2=Head, 3=Body, 4=Hands, 5=Waist(unused), 6=Legs, 7=Feet,
            // 8=Ears, 9=Neck, 10=Wrists, 11=RFinger, 12=LFinger
            (int InvSlot, EquipSlotKind Kind)[] map =
            [
                (0, EquipSlotKind.MainHand),
                (1, EquipSlotKind.OffHand),
                (2, EquipSlotKind.Head),
                (3, EquipSlotKind.Body),
                (4, EquipSlotKind.Hands),
                (6, EquipSlotKind.Legs),
                (7, EquipSlotKind.Feet),
                (8, EquipSlotKind.Ears),
                (9, EquipSlotKind.Neck),
                (10, EquipSlotKind.Wrists),
                (11, EquipSlotKind.RFinger),
                (12, EquipSlotKind.LFinger),
            ];

            foreach (var (invSlot, kind) in map)
            {
                if (invSlot >= container->Size) continue;
                var slotPtr = container->GetInventorySlot(invSlot);
                if (slotPtr == null) continue;

                // Prefer glamour item if present, otherwise base item
                var itemId = slotPtr->GlamourId != 0 ? slotPtr->GlamourId : slotPtr->ItemId;
                if (itemId == 0) continue;

                // Strip HQ offset if any
                if (itemId > 1_000_000)
                    itemId -= 1_000_000;

                if (itemsByRowId.TryGetValue(itemId, out var entry))
                    result[kind] = entry;
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Could not read equipped items.");
        }

        return result;
    }

    private static EquipSlotKind MapEquipSlot(EquipSlotCategory? cat)
    {
        if (cat == null) return EquipSlotKind.Unknown;
        var c = cat.Value;
        if (c.Head == 1) return EquipSlotKind.Head;
        if (c.Body == 1) return EquipSlotKind.Body;
        if (c.Gloves == 1) return EquipSlotKind.Hands;
        if (c.Legs == 1) return EquipSlotKind.Legs;
        if (c.Feet == 1) return EquipSlotKind.Feet;
        if (c.Ears == 1) return EquipSlotKind.Ears;
        if (c.Neck == 1) return EquipSlotKind.Neck;
        if (c.Wrists == 1) return EquipSlotKind.Wrists;
        if (c.FingerR == 1) return EquipSlotKind.RFinger;
        if (c.FingerL == 1) return EquipSlotKind.LFinger;
        if (c.MainHand == 1) return EquipSlotKind.MainHand;
        if (c.OffHand == 1) return EquipSlotKind.OffHand;
        return EquipSlotKind.Unknown;
    }

    public static string ExtractLeafName(string pathOrKey)
    {
        var cleaned = pathOrKey.Replace('\\', '/').Trim();
        var slash = cleaned.LastIndexOf('/');
        var leaf = slash >= 0 ? cleaned[(slash + 1)..] : cleaned;
        if (leaf.EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
            leaf = leaf[..^4];
        else if (leaf.EndsWith(".tmb", StringComparison.OrdinalIgnoreCase))
            leaf = leaf[..^4];
        return leaf;
    }
}
