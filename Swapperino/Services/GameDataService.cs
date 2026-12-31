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
            if (timelineSheet != null)
            {
                foreach (var tl in timelineSheet)
                {
                    var key = tl.Key.ExtractText();
                    if (!string.IsNullOrWhiteSpace(key))
                        timelineLoopMap[key] = tl.IsLoop;
                }
            }

            var emoteSheet = dataManager.GetExcelSheet<Emote>();
            if (emoteSheet == null) return;

            foreach (var row in emoteSheet)
            {
                var name = row.Name.ExtractText();
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var keys = new List<string>();
                var isLooping = false;

                foreach (var tlRef in row.ActionTimeline)
                {
                    var tl = tlRef.ValueNullable;
                    if (tl == null) continue;
                    var key = tl.Value.Key.ExtractText();
                    if (string.IsNullOrWhiteSpace(key)) continue;
                    if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase))
                        keys.Add(key);
                    if (tl.Value.IsLoop)
                        isLooping = true;
                }

                if (keys.Count == 0)
                    continue;

                var slash = row.TextCommand.ValueNullable?.Command.ExtractText() ?? string.Empty;
                var primaryKey = keys[0];
                var primaryLeaf = ExtractLeafName(primaryKey);

                var entry = new GameEmoteEntry
                {
                    RowId = row.RowId,
                    Name = name,
                    SlashCommand = slash,
                    IconId = row.Icon,
                    IsLooping = isLooping || keys.Count > 1,
                    TimelineKeys = keys,
                    PrimaryTimelineKey = primaryKey,
                    PrimaryLeafName = primaryLeaf,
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

            allEmotes.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            log.Info($"Loaded {allEmotes.Count} emotes.");
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to load Emote sheet.");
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
