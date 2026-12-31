using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Swapperino.Models;

namespace Swapperino.Services;

public sealed partial class ModScannerService
{
    private readonly GameDataService gameData;
    private readonly IPluginLog log;

    [GeneratedRegex(@"^chara/equipment/e(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex EquipPrefixRegex();

    [GeneratedRegex(@"^chara/accessory/a(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex AccPrefixRegex();

    [GeneratedRegex(@"^chara/weapon/w(\d{4})/obj/body/b(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex WeaponPrefixRegex();

    [GeneratedRegex(@"_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)(?:[_.\b]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SlotSuffixRegex();

    [GeneratedRegex(@"/v(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex MaterialVariantRegex();

    [GeneratedRegex(@"/v(\d{2})_", RegexOptions.IgnoreCase)]
    private static partial Regex TextureVariantRegex();

    [GeneratedRegex(@"^chara/human/(c\d{4})/animation/a\d{4}/(.+)\.pap$", RegexOptions.IgnoreCase)]
    private static partial Regex HumanPapRegex();

    [GeneratedRegex(@"^chara/action/(.+)\.tmb$", RegexOptions.IgnoreCase)]
    private static partial Regex ActionTmbRegex();

    public ModScannerService(GameDataService gameData, IPluginLog log)
    {
        this.gameData = gameData;
        this.log = log;
    }

    /// <summary>
    /// Fast lightweight check of a mod's JSON metadata to determine whether it touches gear
    /// and/or emote/animation files without opening any binary .pap/.mdl files.
    /// </summary>
    public static (bool HasGear, bool HasAnims) QuickClassifyMod(string modFullPath)
    {
        var hasGear = false;
        var hasAnims = false;

        if (!Directory.Exists(modFullPath))
            return (false, false);

        try
        {
            void InspectJsonFile(string path)
            {
                if (!File.Exists(path) || (hasGear && hasAnims))
                    return;

                var text = File.ReadAllText(path);
                if (!hasAnims && (text.Contains(".pap\"", StringComparison.OrdinalIgnoreCase)
                                  || text.Contains("chara/action/", StringComparison.OrdinalIgnoreCase)))
                    hasAnims = true;

                if (!hasGear && (text.Contains("chara/equipment/", StringComparison.OrdinalIgnoreCase)
                                 || text.Contains("chara/accessory/", StringComparison.OrdinalIgnoreCase)
                                 || text.Contains("chara/weapon/", StringComparison.OrdinalIgnoreCase)
                                 || text.Contains("\"Imc\"", StringComparison.OrdinalIgnoreCase)
                                 || text.Contains("\"Eqdp\"", StringComparison.OrdinalIgnoreCase)
                                 || text.Contains("\"Eqp\"", StringComparison.OrdinalIgnoreCase)))
                    hasGear = true;
            }

            InspectJsonFile(Path.Combine(modFullPath, "meta.json"));
            if (!hasGear || !hasAnims)
                InspectJsonFile(Path.Combine(modFullPath, "default_mod.json"));
            if (!hasGear || !hasAnims)
            {
                foreach (var groupFile in Directory.EnumerateFiles(modFullPath, "group_*.json"))
                {
                    InspectJsonFile(groupFile);
                    if (hasGear && hasAnims) break;
                }
            }
        }
        catch
        {
            // Ignore unreadable mod folders during quick classification
        }

        return (hasGear, hasAnims);
    }

    public ModScanResult ScanMod(ModSummary mod)
    {
        var result = new ModScanResult
        {
            ModDirectory = mod.DirectoryName,
            ModDisplayName = mod.DisplayName,
            ModFullPath = mod.FullPath,
        };

        if (!Directory.Exists(mod.FullPath))
        {
            result.ErrorMessage = "Can't find this mod folder.";
            return result;
        }

        try
        {
            var metaPath = Path.Combine(mod.FullPath, "meta.json");
            if (!File.Exists(metaPath))
            {
                result.ErrorMessage = "This mod is missing its meta.json.";
                return result;
            }

            var metaNode = JsonNode.Parse(File.ReadAllText(metaPath)) as JsonObject;
            var fileVersion = metaNode?["FileVersion"]?.GetValue<int>() ?? 3;

            var gearAcc = new Dictionary<string, GearAccumulator>(StringComparer.OrdinalIgnoreCase);
            var animAcc = new Dictionary<string, DetectedAnimGroup>(StringComparer.OrdinalIgnoreCase);

            var containers = CollectOptionContainers(mod.FullPath, metaNode, fileVersion);
            foreach (var (optionLabel, container) in containers)
            {
                ScanContainer(mod.FullPath, optionLabel, container, gearAcc, animAcc);
            }

            // Materialize gear items
            foreach (var acc in gearAcc.Values)
            {
                var slot = acc.Slot;
                var variant = acc.HasExplicitVariant ? acc.Variant : (byte)1;
                var matches = gameData.FindItemsByModel(slot, acc.PrimaryId, acc.SecondaryId, variant, acc.HasExplicitVariant);

                // For weapons where slot wasn't known from path, check MainHand then OffHand
                if (slot == EquipSlotKind.MainHand && matches.Count == 0)
                {
                    var offMatches = gameData.FindItemsByModel(EquipSlotKind.OffHand, acc.PrimaryId, acc.SecondaryId, variant, acc.HasExplicitVariant);
                    if (offMatches.Count > 0)
                    {
                        slot = EquipSlotKind.OffHand;
                        matches = offMatches;
                    }
                }

                var detected = new DetectedGearItem
                {
                    Key = acc.Key,
                    Slot = slot,
                    PrimaryId = acc.PrimaryId,
                    SecondaryId = acc.SecondaryId,
                    Variant = variant,
                    HasExplicitVariant = acc.HasExplicitVariant,
                    MatchedItem = matches.FirstOrDefault(),
                    AllMatchingItems = matches,
                    FileCount = acc.FileCount,
                    ManipulationCount = acc.ManipulationCount,
                };

                foreach (var opt in acc.OptionNames)
                    detected.OptionNames.Add(opt);

                result.GearItems.Add(detected);
            }

            result.GearItems.Sort((a, b) =>
            {
                var slotCmp = a.Slot.CompareTo(b.Slot);
                return slotCmp != 0 ? slotCmp : string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
            });

            result.AnimGroups.AddRange(animAcc.Values.OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to scan mod {Mod}", mod.DisplayName);
            result.ErrorMessage = $"Couldn't read this mod: {ex.Message}";
        }

        return result;
    }

    public static List<(string OptionLabel, JsonObject Container)> CollectOptionContainers(
        string modFullPath,
        JsonObject? metaNode,
        int fileVersion)
    {
        var list = new List<(string, JsonObject)>();

        if (fileVersion >= 4 && metaNode != null)
        {
            if (metaNode["DefaultData"] is JsonObject defDataObj)
                list.Add(("Default", defDataObj));
            else if (metaNode["Default"] is JsonObject defObj)
                list.Add(("Default", defObj));

            if (metaNode["Groups"] is JsonArray groups)
            {
                foreach (var gNode in groups)
                {
                    if (gNode is not JsonObject groupObj) continue;
                    var groupName = groupObj["Name"]?.GetValue<string>() ?? "Group";

                    if (groupObj["Options"] is JsonArray options)
                    {
                        foreach (var oNode in options)
                        {
                            if (oNode is not JsonObject optObj) continue;
                            var optName = optObj["Name"]?.GetValue<string>() ?? "Option";
                            list.Add(($"{groupName}: {optName}", optObj));
                        }
                    }

                    if (groupObj["Containers"] is JsonArray containers)
                    {
                        var idx = 0;
                        foreach (var cNode in containers)
                        {
                            if (cNode is not JsonObject contObj) continue;
                            list.Add(($"{groupName} #{++idx}", contObj));
                        }
                    }
                }
            }
        }
        else
        {
            // Penumbra FileVersion 3: default_mod.json + group_*.json
            var defPath = Path.Combine(modFullPath, "default_mod.json");
            if (File.Exists(defPath) && JsonNode.Parse(File.ReadAllText(defPath)) is JsonObject defObj)
                list.Add(("Default", defObj));

            foreach (var groupFile in Directory.GetFiles(modFullPath, "group_*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                if (JsonNode.Parse(File.ReadAllText(groupFile)) is not JsonObject groupObj) continue;
                var groupName = groupObj["Name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(groupFile);

                if (groupObj["Options"] is JsonArray options)
                {
                    foreach (var oNode in options)
                    {
                        if (oNode is not JsonObject optObj) continue;
                        var optName = optObj["Name"]?.GetValue<string>() ?? "Option";
                        list.Add(($"{groupName}: {optName}", optObj));
                    }
                }

                if (groupObj["Containers"] is JsonArray containers)
                {
                    var idx = 0;
                    foreach (var cNode in containers)
                    {
                        if (cNode is not JsonObject contObj) continue;
                        list.Add(($"{groupName} #{++idx}", contObj));
                    }
                }
            }
        }

        return list;
    }

    private void ScanContainer(
        string modFullPath,
        string optionLabel,
        JsonObject container,
        Dictionary<string, GearAccumulator> gearAcc,
        Dictionary<string, DetectedAnimGroup> animAcc)
    {
        if (container["Files"] is JsonObject filesObj)
        {
            foreach (var kvp in filesObj)
            {
                var gamePath = kvp.Key.Replace('\\', '/');
                var localRel = kvp.Value?.GetValue<string>() ?? string.Empty;
                ProcessGamePath(modFullPath, optionLabel, gamePath, localRel, gearAcc, animAcc);
            }
        }

        if (container["FileSwaps"] is JsonObject swapsObj)
        {
            foreach (var kvp in swapsObj)
            {
                var gamePath = kvp.Key.Replace('\\', '/');
                ProcessGamePath(modFullPath, optionLabel, gamePath, null, gearAcc, animAcc);
            }
        }

        if (container["Manipulations"] is JsonArray manips)
        {
            foreach (var mNode in manips)
            {
                if (mNode is not JsonObject mObj) continue;
                ProcessManipulation(optionLabel, mObj, gearAcc);
            }
        }
    }

    private void ProcessGamePath(
        string modFullPath,
        string optionLabel,
        string gamePath,
        string? localRelPath,
        Dictionary<string, GearAccumulator> gearAcc,
        Dictionary<string, DetectedAnimGroup> animAcc)
    {
        // 1. Equipment
        var eqMatch = EquipPrefixRegex().Match(gamePath);
        if (eqMatch.Success && ushort.TryParse(eqMatch.Groups[1].Value, out var eqId))
        {
            var slot = ExtractSlot(gamePath);
            if (slot != EquipSlotKind.Unknown)
            {
                var (hasVar, variant) = ExtractVariant(gamePath);
                RegisterGear(gearAcc, slot, eqId, 0, variant, hasVar, optionLabel, isManip: false);
            }
            return;
        }

        // 2. Accessory
        var accMatch = AccPrefixRegex().Match(gamePath);
        if (accMatch.Success && ushort.TryParse(accMatch.Groups[1].Value, out var accId))
        {
            var slot = ExtractSlot(gamePath);
            if (slot != EquipSlotKind.Unknown)
            {
                var (hasVar, variant) = ExtractVariant(gamePath);
                RegisterGear(gearAcc, slot, accId, 0, variant, hasVar, optionLabel, isManip: false);
            }
            return;
        }

        // 3. Weapon
        var wepMatch = WeaponPrefixRegex().Match(gamePath);
        if (wepMatch.Success
            && ushort.TryParse(wepMatch.Groups[1].Value, out var wId)
            && ushort.TryParse(wepMatch.Groups[2].Value, out var bId))
        {
            var (hasVar, variant) = ExtractVariant(gamePath);
            RegisterGear(gearAcc, EquipSlotKind.MainHand, wId, bId, variant, hasVar, optionLabel, isManip: false);
            return;
        }

        // 4. Human .pap animation
        var papMatch = HumanPapRegex().Match(gamePath);
        if (papMatch.Success)
        {
            var skeleton = papMatch.Groups[1].Value.ToLowerInvariant();
            var relAnim = papMatch.Groups[2].Value; // e.g. bt_common/emote/dance01
            var timelineKey = NormalizeTimelineKeyFromPap(relAnim);
            var leaf = GameDataService.ExtractLeafName(relAnim);

            var internalNames = new List<string>();
            if (!string.IsNullOrWhiteSpace(localRelPath))
            {
                var diskPath = Path.Combine(modFullPath, localRelPath);
                internalNames = PapFileHelper.ReadAnimationNames(diskPath);
            }

            var emote = gameData.FindEmoteByTimelineOrLeaf(timelineKey)
                ?? gameData.FindEmoteByTimelineOrLeaf(leaf)
                ?? internalNames.Select(n => gameData.FindEmoteByTimelineOrLeaf(n)).FirstOrDefault(e => e != null);

            var groupKey = emote != null ? $"emote:{emote.RowId}" : $"anim:{timelineKey.ToLowerInvariant()}";
            if (!animAcc.TryGetValue(groupKey, out var group))
            {
                group = new DetectedAnimGroup
                {
                    Key = groupKey,
                    MatchedEmote = emote,
                    DisplayName = emote != null
                        ? (emote.IsPose || string.IsNullOrEmpty(emote.SlashCommand) ? emote.Name : $"{emote.Name} ({emote.SlashCommand})")
                        : timelineKey,
                    IsLooping = emote?.IsLooping ?? gameData.IsTimelineLooping(timelineKey),
                };
                animAcc[groupKey] = group;
            }

            group.TimelineKeys.Add(timelineKey);
            group.PapGamePaths.Add(gamePath);
            group.SkeletonIds.Add(skeleton);
            group.OptionNames.Add(optionLabel);
            foreach (var n in internalNames)
                group.InternalAnimNames.Add(n);
            return;
        }

        // 5. Action .tmb timeline
        var tmbMatch = ActionTmbRegex().Match(gamePath);
        if (tmbMatch.Success)
        {
            var timelineKey = tmbMatch.Groups[1].Value;
            var emote = gameData.FindEmoteByTimelineOrLeaf(timelineKey);
            var groupKey = emote != null ? $"emote:{emote.RowId}" : $"anim:{timelineKey.ToLowerInvariant()}";

            if (!animAcc.TryGetValue(groupKey, out var group))
            {
                group = new DetectedAnimGroup
                {
                    Key = groupKey,
                    MatchedEmote = emote,
                    DisplayName = emote != null
                        ? (emote.IsPose || string.IsNullOrEmpty(emote.SlashCommand) ? emote.Name : $"{emote.Name} ({emote.SlashCommand})")
                        : timelineKey,
                    IsLooping = emote?.IsLooping ?? gameData.IsTimelineLooping(timelineKey),
                };
                animAcc[groupKey] = group;
            }

            group.TimelineKeys.Add(timelineKey);
            group.TmbGamePaths.Add(gamePath);
            group.OptionNames.Add(optionLabel);
        }
    }

    private static void ProcessManipulation(
        string optionLabel,
        JsonObject mObj,
        Dictionary<string, GearAccumulator> gearAcc)
    {
        var type = mObj["Type"]?.GetValue<string>();
        if (string.IsNullOrEmpty(type)) return;
        var manip = mObj["Manipulation"] as JsonObject ?? mObj;

        if (type.Equals("Imc", StringComparison.OrdinalIgnoreCase))
        {
            var objType = manip["ObjectType"]?.GetValue<string>() ?? string.Empty;
            var primary = (ushort)(manip["PrimaryId"]?.GetValue<int>() ?? 0);
            var secondary = (ushort)(manip["SecondaryId"]?.GetValue<int>() ?? 0);
            var variant = (byte)(manip["Variant"]?.GetValue<int>() ?? 1);
            var slotStr = manip["EquipSlot"]?.GetValue<string>() ?? string.Empty;
            var slot = EquipSlotHelpers.FromPenumbraSlot(slotStr);

            if (objType.Equals("Weapon", StringComparison.OrdinalIgnoreCase) && primary > 0)
            {
                RegisterGear(gearAcc, EquipSlotKind.MainHand, primary, secondary, variant, hasVar: true, optionLabel, isManip: true);
            }
            else if (primary > 0 && slot != EquipSlotKind.Unknown)
            {
                RegisterGear(gearAcc, slot, primary, 0, variant, hasVar: true, optionLabel, isManip: true);
            }
        }
        else if (type.Equals("Eqp", StringComparison.OrdinalIgnoreCase)
                 || type.Equals("Eqdp", StringComparison.OrdinalIgnoreCase)
                 || type.Equals("Est", StringComparison.OrdinalIgnoreCase))
        {
            var setId = (ushort)(manip["SetId"]?.GetValue<int>() ?? 0);
            var slotStr = manip["Slot"]?.GetValue<string>() ?? string.Empty;
            var slot = EquipSlotHelpers.FromPenumbraSlot(slotStr);
            if (setId > 0 && slot != EquipSlotKind.Unknown)
                RegisterGear(gearAcc, slot, setId, 0, 1, hasVar: false, optionLabel, isManip: true);
        }
    }

    private static void RegisterGear(
        Dictionary<string, GearAccumulator> accMap,
        EquipSlotKind slot,
        ushort primaryId,
        ushort secondaryId,
        byte variant,
        bool hasVar,
        string optionLabel,
        bool isManip)
    {
        // Group by (Slot, PrimaryId, SecondaryId) and upgrade variant when an explicit one is seen
        var key = $"{slot}:{primaryId}:{secondaryId}";
        if (!accMap.TryGetValue(key, out var acc))
        {
            acc = new GearAccumulator
            {
                Key = key,
                Slot = slot,
                PrimaryId = primaryId,
                SecondaryId = secondaryId,
                Variant = variant,
                HasExplicitVariant = hasVar,
            };
            accMap[key] = acc;
        }
        else if (hasVar && !acc.HasExplicitVariant)
        {
            acc.Variant = variant;
            acc.HasExplicitVariant = true;
        }

        if (isManip) acc.ManipulationCount++;
        else acc.FileCount++;
        acc.OptionNames.Add(optionLabel);
    }

    private static EquipSlotKind ExtractSlot(string gamePath)
    {
        var match = SlotSuffixRegex().Match(gamePath);
        return match.Success ? EquipSlotHelpers.FromSuffix(match.Groups[1].Value) : EquipSlotKind.Unknown;
    }

    private static (bool HasExplicit, byte Variant) ExtractVariant(string gamePath)
    {
        var m = MaterialVariantRegex().Match(gamePath);
        if (m.Success && byte.TryParse(m.Groups[1].Value, out var v1))
            return (true, v1);

        var t = TextureVariantRegex().Match(gamePath);
        if (t.Success && byte.TryParse(t.Groups[1].Value, out var v2))
            return (true, v2);

        return (false, 1);
    }

    private static string NormalizeTimelineKeyFromPap(string relAnim)
    {
        // e.g. "bt_common/emote/dance01" -> "emote/dance01"
        var cleaned = relAnim.Replace('\\', '/');
        if (cleaned.StartsWith("bt_common/", StringComparison.OrdinalIgnoreCase))
            return cleaned["bt_common/".Length..];
        return cleaned;
    }

    private sealed class GearAccumulator
    {
        public string Key { get; init; } = string.Empty;
        public EquipSlotKind Slot { get; init; }
        public ushort PrimaryId { get; init; }
        public ushort SecondaryId { get; init; }
        public byte Variant { get; set; }
        public bool HasExplicitVariant { get; set; }
        public int FileCount { get; set; }
        public int ManipulationCount { get; set; }
        public HashSet<string> OptionNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
