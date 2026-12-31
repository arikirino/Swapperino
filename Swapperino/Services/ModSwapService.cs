using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Swapperino.Models;

namespace Swapperino.Services;

public sealed partial class ModSwapService
{
    private static readonly JsonSerializerOptions WriteOpts = new() { WriteIndented = true };

    private readonly PenumbraIpcService penumbra;
    private readonly GameDataService gameData;
    private readonly IPluginLog log;
    private readonly string backupsRoot;

    [GeneratedRegex(@"^chara/(equipment|accessory)/([ea])(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex EquipOrAccPrefixRegex();

    [GeneratedRegex(@"/model/(c\d{4})[ea]\d{4}_", RegexOptions.IgnoreCase)]
    private static partial Regex ModelRaceCodeRegex();

    private static readonly (string Code, string Gender, string Race)[] RaceCodeTable =
    [
        ("c0101", "Male", "Midlander"),
        ("c0201", "Female", "Midlander"),
        ("c0301", "Male", "Highlander"),
        ("c0401", "Female", "Highlander"),
        ("c0501", "Male", "Elezen"),
        ("c0601", "Female", "Elezen"),
        ("c0701", "Male", "Miqote"),
        ("c0801", "Female", "Miqote"),
        ("c0901", "Male", "Roegadyn"),
        ("c1001", "Female", "Roegadyn"),
        ("c1101", "Male", "Lalafell"),
        ("c1201", "Female", "Lalafell"),
        ("c1301", "Male", "AuRa"),
        ("c1401", "Female", "AuRa"),
        ("c1501", "Male", "Hrothgar"),
        ("c1601", "Female", "Hrothgar"),
        ("c1701", "Male", "Viera"),
        ("c1801", "Female", "Viera"),
    ];

    [GeneratedRegex(@"^chara/weapon/w(\d{4})/obj/body/b(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex WeaponPathPrefixRegex();

    [GeneratedRegex(@"_(met|top|glv|dwn|sho|ear|nek|wrs|rir|ril)(?=[_.]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex SlotTokenRegex();

    [GeneratedRegex(@"/v(\d{4})/", RegexOptions.IgnoreCase)]
    private static partial Regex MatVariantRegex();

    [GeneratedRegex(@"^(chara/human/c\d{4}/animation/a\d{4}/)(.+)\.pap$", RegexOptions.IgnoreCase)]
    private static partial Regex HumanPapRewriteRegex();

    [GeneratedRegex(@"^(chara/action/)(.+)\.tmb$", RegexOptions.IgnoreCase)]
    private static partial Regex ActionTmbRewriteRegex();

    public ModSwapService(PenumbraIpcService penumbra, GameDataService gameData, IPluginLog log, string configDir)
    {
        this.penumbra = penumbra;
        this.gameData = gameData;
        this.log = log;
        backupsRoot = Path.Combine(configDir, "backups");
    }

    public SwapOperationResult ApplyGearSwaps(
        ModScanResult scan,
        IReadOnlyList<DetectedGearItem> swapsToApply,
        bool createCopy,
        string? copyDisplayName,
        bool autoRedraw,
        bool notifySyncPlugins = true)
    {
        var activeSwaps = swapsToApply.Where(s => s.TargetItem != null).ToList();
        if (activeSwaps.Count == 0)
            return new SwapOperationResult { Success = false, Message = "Pick at least one target item first." };

        try
        {
            var (targetDirName, targetFullPath, backupDir, prepError) = PrepareTargetMod(
                scan, createCopy, copyDisplayName, "Swapped");
            if (prepError != null)
                return new SwapOperationResult { Success = false, Message = prepError };

            var warnings = new List<string>();
            var pathsRewritten = 0;
            var manipsUpdated = 0;
            var binaryPatched = 0;

            var jsonFiles = GetEditableJsonFiles(targetFullPath);
            var localFilesToPatch = new Dictionary<string, List<(string OldToken, string NewToken)>>(StringComparer.OrdinalIgnoreCase);

            foreach (var jsonPath in jsonFiles)
            {
                var rootNode = JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject;
                if (rootNode == null) continue;

                var fileModified = false;
                var containers = ExtractContainersFromJson(jsonPath, rootNode);

                foreach (var container in containers)
                {
                    var swappedInContainer = new Dictionary<DetectedGearItem, HashSet<string>>();

                    // Rewrite Files
                    if (container["Files"] is JsonObject filesObj)
                    {
                        var updated = new List<(string OldKey, string NewKey, string LocalRel, List<(string, string)> Tokens)>();
                        foreach (var kvp in filesObj)
                        {
                            var oldKey = kvp.Key;
                            var localRel = kvp.Value?.GetValue<string>() ?? string.Empty;
                            if (TryRewriteGearPath(oldKey, activeSwaps, out var newKey, out var tokens, out var matchedSwap))
                            {
                                updated.Add((oldKey, newKey, localRel, tokens));

                                if (matchedSwap != null)
                                {
                                    if (!swappedInContainer.TryGetValue(matchedSwap, out var races))
                                    {
                                        races = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                        swappedInContainer[matchedSwap] = races;
                                    }
                                    var raceMatch = ModelRaceCodeRegex().Match(newKey);
                                    if (raceMatch.Success)
                                        races.Add(raceMatch.Groups[1].Value.ToLowerInvariant());
                                }
                            }
                        }

                        if (updated.Count > 0)
                        {
                            foreach (var item in updated)
                                filesObj.Remove(item.OldKey);
                            foreach (var item in updated)
                            {
                                filesObj[item.NewKey] = item.LocalRel;
                                pathsRewritten++;
                                fileModified = true;

                                if (!string.IsNullOrWhiteSpace(item.LocalRel) && item.Tokens.Count > 0)
                                {
                                    var ext = Path.GetExtension(item.LocalRel);
                                    if (ext.Equals(".mdl", StringComparison.OrdinalIgnoreCase)
                                        || ext.Equals(".mtrl", StringComparison.OrdinalIgnoreCase))
                                    {
                                        var diskPath = Path.Combine(targetFullPath, item.LocalRel);
                                        if (!localFilesToPatch.TryGetValue(diskPath, out var tokenList))
                                        {
                                            tokenList = [];
                                            localFilesToPatch[diskPath] = tokenList;
                                        }
                                        tokenList.AddRange(item.Tokens);
                                    }
                                }
                            }
                        }
                    }

                    // Rewrite FileSwaps
                    if (container["FileSwaps"] is JsonObject swapsObj)
                    {
                        var updated = new List<(string OldKey, string NewKey, string NewVal)>();
                        foreach (var kvp in swapsObj)
                        {
                            var oldKey = kvp.Key;
                            var oldVal = kvp.Value?.GetValue<string>() ?? string.Empty;
                            var keyChanged = TryRewriteGearPath(oldKey, activeSwaps, out var newKey, out _, out _);
                            var valChanged = TryRewriteGearPath(oldVal, activeSwaps, out var newVal, out _, out _);
                            if (keyChanged || valChanged)
                                updated.Add((oldKey, keyChanged ? newKey : oldKey, valChanged ? newVal : oldVal));
                        }

                        if (updated.Count > 0)
                        {
                            foreach (var item in updated)
                                swapsObj.Remove(item.OldKey);
                            foreach (var item in updated)
                            {
                                swapsObj[item.NewKey] = item.NewVal;
                                pathsRewritten++;
                                fileModified = true;
                            }
                        }
                    }

                    // Rewrite existing Manipulations
                    if (container["Manipulations"] is JsonArray manips)
                    {
                        foreach (var mNode in manips)
                        {
                            if (mNode is JsonObject mObj && TryRewriteManipulation(mObj, activeSwaps))
                            {
                                manipsUpdated++;
                                fileModified = true;
                            }
                        }
                    }

                    // Ensure required Imc + Eqdp manipulations exist for every swapped item in this container
                    if (swappedInContainer.Count > 0)
                    {
                        var added = EnsureRequiredManipulations(container, swappedInContainer);
                        if (added > 0)
                        {
                            manipsUpdated += added;
                            fileModified = true;
                        }
                    }
                }

                if (fileModified)
                    File.WriteAllText(jsonPath, rootNode.ToJsonString(WriteOpts));
            }

            // Patch .mdl / .mtrl files with same-length ASCII tokens so internal material/texture refs resolve cleanly
            foreach (var (diskPath, tokens) in localFilesToPatch)
            {
                if (!createCopy && backupDir != null)
                    BackupSingleFile(targetFullPath, diskPath, backupDir);

                var deduped = tokens.Distinct().ToList();
                if (PapFileHelper.PatchSameLengthAsciiTokens(diskPath, deduped))
                    binaryPatched++;
            }

            // Notify Penumbra
            FinalizeWithPenumbra(createCopy, targetDirName, copyDisplayName ?? scan.ModDisplayName, autoRedraw, notifySyncPlugins, warnings);

            var result = new SwapOperationResult
            {
                Success = true,
                Message = createCopy
                    ? $"Created '{targetDirName}' with {activeSwaps.Count} swapped item(s)."
                    : $"Updated '{scan.ModDisplayName}' with {activeSwaps.Count} swapped item(s).",
                TargetModDir = targetDirName,
                BackupDir = backupDir,
                PathsRewritten = pathsRewritten,
                ManipulationsUpdated = manipsUpdated,
                BinaryFilesPatched = binaryPatched,
            };
            result.Warnings.AddRange(warnings);
            return result;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Gear swap failed for {Mod}", scan.ModDisplayName);
            return new SwapOperationResult { Success = false, Message = $"Swap failed: {ex.Message}" };
        }
    }

    public SwapOperationResult ApplyAnimSwaps(
        ModScanResult scan,
        IReadOnlyList<DetectedAnimGroup> swapsToApply,
        bool createCopy,
        string? copyDisplayName,
        bool autoRedraw,
        bool notifySyncPlugins = true)
    {
        var activeSwaps = swapsToApply.Where(s => s.TargetEmote != null).ToList();
        if (activeSwaps.Count == 0)
            return new SwapOperationResult { Success = false, Message = "Pick at least one target emote first." };

        try
        {
            var (targetDirName, targetFullPath, backupDir, prepError) = PrepareTargetMod(
                scan, createCopy, copyDisplayName, "Emote Swap");
            if (prepError != null)
                return new SwapOperationResult { Success = false, Message = prepError };

            var warnings = new List<string>();
            var pathsRewritten = 0;
            var binaryPatched = 0;

            var jsonFiles = GetEditableJsonFiles(targetFullPath);
            var papsToPatch = new Dictionary<string, PapPatchJob>(StringComparer.OrdinalIgnoreCase);

            foreach (var jsonPath in jsonFiles)
            {
                var rootNode = JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject;
                if (rootNode == null) continue;

                var fileModified = false;
                var containers = ExtractContainersFromJson(jsonPath, rootNode);

                foreach (var container in containers)
                {
                    if (container["Files"] is JsonObject filesObj)
                    {
                        var updated = new List<(string OldKey, string NewKey, string LocalRel, PapPatchJob? PatchJob, bool ExactRace, DetectedAnimGroup? Swap, int RaceId, bool IsIntro)>();

                        foreach (var kvp in filesObj)
                        {
                            var oldKey = kvp.Key;
                            var localRel = kvp.Value?.GetValue<string>() ?? string.Empty;

                            if (TryRewriteAnimPath(oldKey, activeSwaps, out var newKey, out var patchJob, out var exactRace, out var matchedSwap, out var raceId, out var isIntro))
                            {
                                updated.Add((oldKey, newKey, localRel, patchJob, exactRace, matchedSwap, raceId, isIntro));
                            }
                        }

                        if (updated.Count > 0)
                        {
                            foreach (var item in updated)
                                filesObj.Remove(item.OldKey);

                            // Apply fallback-race matches first so exact-race files win if two races map to the same fallback path
                            foreach (var item in updated.OrderBy(u => u.ExactRace))
                            {
                                filesObj[item.NewKey] = item.LocalRel;
                                pathsRewritten++;
                                fileModified = true;

                                if (item.PatchJob != null && !string.IsNullOrWhiteSpace(item.LocalRel))
                                {
                                    var diskPath = Path.Combine(targetFullPath, item.LocalRel);
                                    papsToPatch[diskPath] = item.PatchJob;
                                }
                            }

                            // If SkipIntro is enabled and the mod didn't already supply an intro .pap, generate a skipped-intro file from vanilla
                            var coveredIntroPaths = new HashSet<string>(
                                updated.Where(u => u.IsIntro).Select(u => u.NewKey),
                                StringComparer.OrdinalIgnoreCase);

                            foreach (var grp in updated.Where(u => u.Swap is { SkipIntro: true, TargetEmote: { HasAnimatedIntro: true, IntroTimelineKey: not null } })
                                         .Select(u => (u.Swap!.TargetEmote!, u.RaceId))
                                         .Distinct())
                            {
                                var (targetEmote, raceId) = grp;
                                var introGamePath = gameData.ResolveGamePapPath(raceId, targetEmote.IntroTimelineKey!);
                                if (introGamePath == null || coveredIntroPaths.Contains(introGamePath))
                                    continue;

                                var vanillaIntro = gameData.GetGameFileBytes(introGamePath);
                                if (vanillaIntro == null)
                                    continue;

                                if (PapFileHelper.TryCreateSkippedIntroPap(vanillaIntro, out var skippedBytes, out var skipWarn) && skippedBytes != null)
                                {
                                    var skipDir = Path.Combine(targetFullPath, "swapperino_skip_intro");
                                    Directory.CreateDirectory(skipDir);
                                    var fileName = $"c{raceId:D4}_{GameDataService.ExtractLeafName(targetEmote.IntroTimelineKey!)}.pap";
                                    var relPath = Path.Combine("swapperino_skip_intro", fileName);
                                    var diskPath = Path.Combine(targetFullPath, relPath);
                                    File.WriteAllBytes(diskPath, skippedBytes);

                                    filesObj[introGamePath] = relPath;
                                    coveredIntroPaths.Add(introGamePath);
                                    pathsRewritten++;
                                    binaryPatched++;
                                    fileModified = true;
                                }
                                else if (!string.IsNullOrEmpty(skipWarn))
                                {
                                    warnings.Add(skipWarn);
                                }
                            }
                        }
                    }

                    if (container["FileSwaps"] is JsonObject swapsObj)
                    {
                        var updated = new List<(string OldKey, string NewKey, string NewVal)>();
                        foreach (var kvp in swapsObj)
                        {
                            var oldKey = kvp.Key;
                            var oldVal = kvp.Value?.GetValue<string>() ?? string.Empty;
                            var keyChanged = TryRewriteAnimPath(oldKey, activeSwaps, out var newKey, out _, out _, out _, out _, out _);
                            var valChanged = TryRewriteAnimPath(oldVal, activeSwaps, out var newVal, out _, out _, out _, out _, out _);
                            if (keyChanged || valChanged)
                                updated.Add((oldKey, keyChanged ? newKey : oldKey, valChanged ? newVal : oldVal));
                        }

                        if (updated.Count > 0)
                        {
                            foreach (var item in updated)
                                swapsObj.Remove(item.OldKey);
                            foreach (var item in updated)
                            {
                                swapsObj[item.NewKey] = item.NewVal;
                                pathsRewritten++;
                                fileModified = true;
                            }
                        }
                    }
                }

                if (fileModified)
                    File.WriteAllText(jsonPath, rootNode.ToJsonString(WriteOpts));
            }

            // Rewrite .pap headers, embedded TMLB C009 cues, default-idle hit-reaction tracks, and optional skipped intros
            foreach (var (diskPath, job) in papsToPatch)
            {
                if (!createCopy && backupDir != null)
                    BackupSingleFile(targetFullPath, diskPath, backupDir);

                if (PapFileHelper.RenamePapFile(diskPath, job.TargetLeafName, job.VanillaTargetBytes, job.SkipIntro, out var warn))
                    binaryPatched++;
                if (!string.IsNullOrEmpty(warn))
                    warnings.Add(warn);
            }

            FinalizeWithPenumbra(createCopy, targetDirName, copyDisplayName ?? scan.ModDisplayName, autoRedraw, notifySyncPlugins, warnings);

            var result = new SwapOperationResult
            {
                Success = true,
                Message = createCopy
                    ? $"Created '{targetDirName}' with {activeSwaps.Count} swapped emote(s)."
                    : $"Updated '{scan.ModDisplayName}' with {activeSwaps.Count} swapped emote(s).",
                TargetModDir = targetDirName,
                BackupDir = backupDir,
                PathsRewritten = pathsRewritten,
                BinaryFilesPatched = binaryPatched,
            };
            result.Warnings.AddRange(warnings);
            return result;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Animation swap failed for {Mod}", scan.ModDisplayName);
            return new SwapOperationResult { Success = false, Message = $"Swap failed: {ex.Message}" };
        }
    }

    public bool TryRevertBackup(SwapHistoryEntry entry, out string message)
    {
        if (string.IsNullOrWhiteSpace(entry.BackupDir) || !Directory.Exists(entry.BackupDir))
        {
            message = "Backup files aren't available for this swap.";
            return false;
        }

        var modPath = Path.Combine(penumbra.ModDirectory, entry.TargetModDir);
        if (!Directory.Exists(modPath))
        {
            message = $"Mod folder '{entry.TargetModDir}' no longer exists.";
            return false;
        }

        try
        {
            foreach (var file in Directory.GetFiles(entry.BackupDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(entry.BackupDir, file);
                var dest = Path.Combine(modPath, rel);
                var destDir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(destDir))
                    Directory.CreateDirectory(destDir);
                File.Copy(file, dest, overwrite: true);
            }

            penumbra.TryReloadMod(entry.TargetModDir, entry.TargetModDir, out _);
            penumbra.RedrawSelf();
            message = $"Restored '{entry.TargetModDir}' from backup.";
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to restore backup for {Mod}", entry.TargetModDir);
            message = $"Couldn't restore backup: {ex.Message}";
            return false;
        }
    }

    private (string TargetDirName, string TargetFullPath, string? BackupDir, string? Error) PrepareTargetMod(
        ModScanResult scan,
        bool createCopy,
        string? copyDisplayName,
        string defaultSuffix)
    {
        if (createCopy)
        {
            var desiredName = string.IsNullOrWhiteSpace(copyDisplayName)
                ? $"{scan.ModDisplayName} ({defaultSuffix})"
                : copyDisplayName.Trim();

            var safeDirName = SanitizeFolderName(desiredName);
            var targetFullPath = Path.Combine(penumbra.ModDirectory, safeDirName);

            // Avoid overwriting an existing folder by appending a counter
            var suffix = 2;
            while (Directory.Exists(targetFullPath))
            {
                safeDirName = SanitizeFolderName($"{desiredName} ({suffix++})");
                targetFullPath = Path.Combine(penumbra.ModDirectory, safeDirName);
            }

            CopyDirectory(scan.ModFullPath, targetFullPath);

            // Give the copy a fresh Name and Identifier in meta.json
            var metaPath = Path.Combine(targetFullPath, "meta.json");
            if (File.Exists(metaPath) && JsonNode.Parse(File.ReadAllText(metaPath)) is JsonObject metaObj)
            {
                metaObj["Name"] = desiredName;
                if (metaObj.ContainsKey("Identifier"))
                    metaObj["Identifier"] = Guid.NewGuid().ToString();
                File.WriteAllText(metaPath, metaObj.ToJsonString(WriteOpts));
            }

            return (safeDirName, targetFullPath, null, null);
        }
        else
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backupDir = Path.Combine(backupsRoot, $"{SanitizeFolderName(scan.ModDirectory)}_{stamp}");
            Directory.CreateDirectory(backupDir);

            foreach (var jf in GetEditableJsonFiles(scan.ModFullPath))
                BackupSingleFile(scan.ModFullPath, jf, backupDir);

            return (scan.ModDirectory, scan.ModFullPath, backupDir, null);
        }
    }

    private void FinalizeWithPenumbra(
        bool createCopy,
        string targetDirName,
        string targetDisplayName,
        bool autoRedraw,
        bool notifySyncPlugins,
        List<string> warnings)
    {
        if (createCopy)
        {
            if (!penumbra.TryAddMod(targetDirName, out var err) && err != null)
                warnings.Add(err);
        }
        else
        {
            if (!penumbra.TryReloadMod(targetDirName, targetDisplayName, out var err) && err != null)
                warnings.Add(err);
        }

        if (notifySyncPlugins && !createCopy)
            penumbra.TryNudgeSyncPlugins(targetDirName);

        if (autoRedraw)
            penumbra.RedrawSelf();
    }

    private static bool TryRewriteGearPath(
        string gamePath,
        IReadOnlyList<DetectedGearItem> swaps,
        out string rewritten,
        out List<(string OldToken, string NewToken)> binaryTokens,
        out DetectedGearItem? matchedSwap)
    {
        rewritten = gamePath;
        binaryTokens = [];
        matchedSwap = null;
        var normalized = gamePath.Replace('\\', '/');

        // Equipment / Accessory
        var eqMatch = EquipOrAccPrefixRegex().Match(normalized);
        if (eqMatch.Success && ushort.TryParse(eqMatch.Groups[3].Value, out var id))
        {
            var slotMatch = SlotTokenRegex().Match(normalized);
            var pathSlot = slotMatch.Success ? EquipSlotHelpers.FromSuffix(slotMatch.Groups[1].Value) : EquipSlotKind.Unknown;
            var match = swaps.FirstOrDefault(s =>
                !s.Slot.IsWeapon()
                && s.PrimaryId == id
                && (pathSlot == EquipSlotKind.Unknown || s.Slot == pathSlot));

            if (match?.TargetItem == null)
                return false;

            matchedSwap = match;
            var target = match.TargetItem;
            var oldPrefix = match.Slot.IsAccessory() ? "accessory" : "equipment";
            var newPrefix = target.Slot.IsAccessory() ? "accessory" : "equipment";
            var oldLetter = match.Slot.IsAccessory() ? "a" : "e";
            var newLetter = target.Slot.IsAccessory() ? "a" : "e";

            var oldCode = $"{oldLetter}{match.PrimaryId:D4}";
            var newCode = $"{newLetter}{target.PrimaryId:D4}";

            var result = normalized;
            result = ReplaceCaseInsensitive(result, $"chara/{oldPrefix}/{oldCode}/", $"chara/{newPrefix}/{newCode}/");
            result = ReplaceCaseInsensitive(result, oldCode, newCode);

            // Both "equipment" and "accessory" are 9 chars, so full prefix replacement is exact same length
            if (!oldPrefix.Equals(newPrefix, StringComparison.OrdinalIgnoreCase))
                binaryTokens.Add(($"chara/{oldPrefix}/{oldCode}", $"chara/{newPrefix}/{newCode}"));
            binaryTokens.Add((oldCode, newCode));

            // Cross-slot suffix replacement if slot changed
            var oldSuf = match.Slot.ToSuffix();
            var newSuf = target.Slot.ToSuffix();
            if (!string.IsNullOrEmpty(oldSuf) && !string.IsNullOrEmpty(newSuf) && !oldSuf.Equals(newSuf, StringComparison.OrdinalIgnoreCase))
            {
                result = ReplaceCaseInsensitive(result, $"_{oldSuf}.", $"_{newSuf}.");
                result = ReplaceCaseInsensitive(result, $"_{oldSuf}_", $"_{newSuf}_");
                binaryTokens.Add(($"_{oldSuf}.", $"_{newSuf}."));
                binaryTokens.Add(($"_{oldSuf}_", $"_{newSuf}_"));
            }

            // Update material variant folder /vXXXX/ -> /vYYYY/
            var varMatch = MatVariantRegex().Match(result);
            if (varMatch.Success)
            {
                var oldVarFolder = varMatch.Value;
                var newVarFolder = $"/v{target.Variant:D4}/";
                result = ReplaceCaseInsensitive(result, oldVarFolder, newVarFolder);
            }

            rewritten = result;
            return !string.Equals(normalized, rewritten, StringComparison.OrdinalIgnoreCase);
        }

        // Weapon
        var wepMatch = WeaponPathPrefixRegex().Match(normalized);
        if (wepMatch.Success
            && ushort.TryParse(wepMatch.Groups[1].Value, out var wId)
            && ushort.TryParse(wepMatch.Groups[2].Value, out var bId))
        {
            var match = swaps.FirstOrDefault(s =>
                s.Slot.IsWeapon()
                && s.PrimaryId == wId
                && s.SecondaryId == bId);

            if (match?.TargetItem == null)
                return false;

            matchedSwap = match;
            var target = match.TargetItem;
            var oldW = $"w{match.PrimaryId:D4}";
            var newW = $"w{target.PrimaryId:D4}";
            var oldB = $"b{match.SecondaryId:D4}";
            var newB = $"b{target.SecondaryId:D4}";

            var result = normalized;
            result = ReplaceCaseInsensitive(result, $"chara/weapon/{oldW}/obj/body/{oldB}/", $"chara/weapon/{newW}/obj/body/{newB}/");
            result = ReplaceCaseInsensitive(result, $"{oldW}{oldB}", $"{newW}{newB}");
            binaryTokens.Add((oldW, newW));
            binaryTokens.Add((oldB, newB));

            var varMatch = MatVariantRegex().Match(result);
            if (varMatch.Success)
                result = ReplaceCaseInsensitive(result, varMatch.Value, $"/v{target.Variant:D4}/");

            rewritten = result;
            return !string.Equals(normalized, rewritten, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool TryRewriteManipulation(JsonObject mObj, IReadOnlyList<DetectedGearItem> swaps)
    {
        var type = mObj["Type"]?.GetValue<string>();
        if (string.IsNullOrEmpty(type)) return false;
        var manip = mObj["Manipulation"] as JsonObject ?? mObj;

        if (type.Equals("Imc", StringComparison.OrdinalIgnoreCase))
        {
            var objType = manip["ObjectType"]?.GetValue<string>() ?? string.Empty;
            var primary = (ushort)(manip["PrimaryId"]?.GetValue<int>() ?? 0);
            var secondary = (ushort)(manip["SecondaryId"]?.GetValue<int>() ?? 0);
            var slotStr = manip["EquipSlot"]?.GetValue<string>() ?? string.Empty;
            var slot = EquipSlotHelpers.FromPenumbraSlot(slotStr);

            DetectedGearItem? match;
            if (objType.Equals("Weapon", StringComparison.OrdinalIgnoreCase))
                match = swaps.FirstOrDefault(s => s.Slot.IsWeapon() && s.PrimaryId == primary && s.SecondaryId == secondary);
            else
                match = swaps.FirstOrDefault(s => !s.Slot.IsWeapon() && s.PrimaryId == primary && s.Slot == slot);

            if (match?.TargetItem == null) return false;

            var target = match.TargetItem;
            manip["PrimaryId"] = (int)target.PrimaryId;
            if (target.Slot.IsWeapon())
            {
                manip["SecondaryId"] = (int)target.SecondaryId;
                manip["ObjectType"] = "Weapon";
            }
            else
            {
                manip["ObjectType"] = target.Slot.IsAccessory() ? "Accessory" : "Equipment";
                manip["EquipSlot"] = target.Slot.ToPenumbraSlot();
            }
            manip["Variant"] = (int)target.Variant;
            if (manip["Entry"] is JsonObject entryObj && entryObj.ContainsKey("MaterialId"))
                entryObj["MaterialId"] = (int)target.Variant;

            return true;
        }

        if (type.Equals("Eqdp", StringComparison.OrdinalIgnoreCase))
        {
            var setId = (ushort)(manip["SetId"]?.GetValue<int>() ?? 0);
            var slotStr = manip["Slot"]?.GetValue<string>() ?? string.Empty;
            var slot = EquipSlotHelpers.FromPenumbraSlot(slotStr);

            var match = swaps.FirstOrDefault(s => !s.Slot.IsWeapon() && s.PrimaryId == setId && s.Slot == slot);
            if (match?.TargetItem == null) return false;

            // Shift the 2-bit Eqdp value from the old slot's bit offset to the target slot's bit offset!
            var oldEntry = manip["Entry"]?.GetValue<int>() ?? 0;
            var oldShift = match.Slot.ToEqdpBitShift();
            var newShift = match.TargetItem.Slot.ToEqdpBitShift();
            var twoBitVal = (oldEntry >> oldShift) & 3;

            manip["SetId"] = (int)match.TargetItem.PrimaryId;
            manip["Slot"] = match.TargetItem.Slot.ToPenumbraSlot();
            manip["Entry"] = twoBitVal << newShift;
            return true;
        }

        if (type.Equals("Eqp", StringComparison.OrdinalIgnoreCase))
        {
            var setId = (ushort)(manip["SetId"]?.GetValue<int>() ?? 0);
            var slotStr = manip["Slot"]?.GetValue<string>() ?? string.Empty;
            var slot = EquipSlotHelpers.FromPenumbraSlot(slotStr);

            // Eqp bitmasks are slot-specific; only rewrite on same-slot armor swaps
            var match = swaps.FirstOrDefault(s => s.Slot.IsArmor() && s.PrimaryId == setId && s.Slot == slot);
            if (match?.TargetItem == null || match.TargetItem.Slot != match.Slot) return false;

            manip["SetId"] = (int)match.TargetItem.PrimaryId;
            return true;
        }

        if (type.Equals("Est", StringComparison.OrdinalIgnoreCase))
        {
            var setId = (ushort)(manip["SetId"]?.GetValue<int>() ?? 0);
            var slotStr = manip["Slot"]?.GetValue<string>() ?? string.Empty;
            var slot = EquipSlotHelpers.FromPenumbraSlot(slotStr);

            var match = swaps.FirstOrDefault(s => !s.Slot.IsWeapon() && s.PrimaryId == setId && s.Slot == slot);
            if (match?.TargetItem == null) return false;
            if (match.TargetItem.Slot is not (EquipSlotKind.Head or EquipSlotKind.Body)) return false;

            manip["SetId"] = (int)match.TargetItem.PrimaryId;
            manip["Slot"] = match.TargetItem.Slot.ToPenumbraSlot();
            return true;
        }

        if (type.Equals("Gmp", StringComparison.OrdinalIgnoreCase))
        {
            var setId = (ushort)(manip["SetId"]?.GetValue<int>() ?? 0);
            var match = swaps.FirstOrDefault(s => s.Slot == EquipSlotKind.Head && s.PrimaryId == setId);
            if (match?.TargetItem == null || match.TargetItem.Slot != EquipSlotKind.Head) return false;

            manip["SetId"] = (int)match.TargetItem.PrimaryId;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Ensures each swapped item in this option container has a matching Imc entry (so the game loads
    /// the target variant's material folder) and Eqdp entries matching the .mdl race codes present
    /// (so FFXIV loads the modded model and falls back cleanly on cross-slot swaps).
    /// </summary>
    private static int EnsureRequiredManipulations(
        JsonObject container,
        Dictionary<DetectedGearItem, HashSet<string>> swappedInContainer)
    {
        var added = 0;
        if (container["Manipulations"] is not JsonArray manips)
        {
            manips = new JsonArray();
            container["Manipulations"] = manips;
        }

        foreach (var (swap, presentRaces) in swappedInContainer)
        {
            var target = swap.TargetItem;
            if (target == null) continue;

            // 1. Ensure Imc entry exists for (target.PrimaryId, target.Variant, target.Slot)
            var targetSlotName = target.Slot.ToPenumbraSlot();
            var targetObjType = target.Slot.IsWeapon() ? "Weapon" : target.Slot.IsAccessory() ? "Accessory" : "Equipment";

            var hasImc = manips.Any(m =>
            {
                if (m is not JsonObject mo) return false;
                if (!string.Equals(mo["Type"]?.GetValue<string>(), "Imc", StringComparison.OrdinalIgnoreCase)) return false;
                var inner = mo["Manipulation"] as JsonObject ?? mo;
                return inner["PrimaryId"]?.GetValue<int>() == target.PrimaryId
                       && inner["Variant"]?.GetValue<int>() == target.Variant
                       && (target.Slot.IsWeapon()
                           ? inner["SecondaryId"]?.GetValue<int>() == target.SecondaryId
                           : string.Equals(inner["EquipSlot"]?.GetValue<string>(), targetSlotName, StringComparison.OrdinalIgnoreCase));
            });

            if (!hasImc)
            {
                var imcInner = new JsonObject
                {
                    ["ObjectType"] = targetObjType,
                    ["PrimaryId"] = (int)target.PrimaryId,
                    ["Variant"] = (int)target.Variant,
                };
                if (target.Slot.IsWeapon())
                    imcInner["SecondaryId"] = (int)target.SecondaryId;
                else
                    imcInner["EquipSlot"] = targetSlotName;

                imcInner["Entry"] = new JsonObject
                {
                    ["MaterialId"] = (int)target.Variant,
                    ["DecalId"] = 0,
                    ["VfxId"] = 0,
                    ["MaterialAnimationId"] = 0,
                    ["AttributeMask"] = 1023,
                    ["SoundId"] = 0,
                };

                manips.Add(new JsonObject
                {
                    ["Type"] = "Imc",
                    ["Manipulation"] = imcInner,
                });
                added++;
            }

            // 2. For armor & accessories with .mdl files, ensure Eqdp matches the present race skeletons
            if (!target.Slot.IsWeapon() && presentRaces.Count > 0)
            {
                var shift = target.Slot.ToEqdpBitShift();
                var enableBits = 3 << shift;

                foreach (var (code, gender, race) in RaceCodeTable)
                {
                    var hasModel = presentRaces.Contains(code);
                    var desiredEntry = hasModel ? enableBits : 0;

                    var existing = manips.OfType<JsonObject>().FirstOrDefault(mo =>
                    {
                        if (!string.Equals(mo["Type"]?.GetValue<string>(), "Eqdp", StringComparison.OrdinalIgnoreCase)) return false;
                        var inner = mo["Manipulation"] as JsonObject ?? mo;
                        return inner["SetId"]?.GetValue<int>() == target.PrimaryId
                               && string.Equals(inner["Slot"]?.GetValue<string>(), targetSlotName, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(inner["Gender"]?.GetValue<string>(), gender, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(inner["Race"]?.GetValue<string>(), race, StringComparison.OrdinalIgnoreCase);
                    });

                    if (existing != null)
                    {
                        var inner = existing["Manipulation"] as JsonObject ?? existing;
                        if (hasModel && (inner["Entry"]?.GetValue<int>() ?? 0) == 0)
                        {
                            inner["Entry"] = enableBits;
                            added++;
                        }
                    }
                    else
                    {
                        manips.Add(new JsonObject
                        {
                            ["Type"] = "Eqdp",
                            ["Manipulation"] = new JsonObject
                            {
                                ["Gender"] = gender,
                                ["Race"] = race,
                                ["SetId"] = (int)target.PrimaryId,
                                ["Slot"] = targetSlotName,
                                ["Entry"] = desiredEntry,
                            },
                        });
                        added++;
                    }
                }
            }
        }

        return added;
    }

    private sealed record PapPatchJob(string TargetLeafName, byte[]? VanillaTargetBytes, bool SkipIntro);

    private bool TryRewriteAnimPath(
        string gamePath,
        IReadOnlyList<DetectedAnimGroup> swaps,
        out string rewritten,
        out PapPatchJob? patchJob,
        out bool exactRace,
        out DetectedAnimGroup? matchedSwap,
        out int raceId,
        out bool isIntro)
    {
        rewritten = gamePath;
        patchJob = null;
        exactRace = true;
        matchedSwap = null;
        raceId = 201;
        isIntro = false;
        var normalized = gamePath.Replace('\\', '/');

        var papMatch = HumanPapRewriteRegex().Match(normalized);
        if (papMatch.Success)
        {
            var prefix = papMatch.Groups[1].Value; // chara/human/cXXXX/animation/a0001/
            var relAnim = papMatch.Groups[2].Value;
            var cleanRel = relAnim.StartsWith("bt_common/", StringComparison.OrdinalIgnoreCase)
                ? relAnim["bt_common/".Length..]
                : relAnim;

            var match = swaps.FirstOrDefault(s =>
                s.PapGamePaths.Contains(normalized)
                || s.TimelineKeys.Contains(cleanRel));

            if (match?.TargetEmote == null)
                return false;

            matchedSwap = match;
            var target = match.TargetEmote;
            var sourceIsIntro = cleanRel.EndsWith("_start", StringComparison.OrdinalIgnoreCase);

            string targetKey;
            if (sourceIsIntro && !string.IsNullOrEmpty(target.IntroTimelineKey))
            {
                targetKey = target.IntroTimelineKey;
                isIntro = true;
            }
            else
            {
                var sourceKeys = match.TimelineKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();
                var idx = sourceKeys.FindIndex(k => k.Equals(cleanRel, StringComparison.OrdinalIgnoreCase));
                targetKey = (idx >= 0 && idx < target.TimelineKeys.Count)
                    ? target.TimelineKeys[idx]
                    : target.PrimaryTimelineKey;
                isIntro = targetKey.EndsWith("_start", StringComparison.OrdinalIgnoreCase);
            }

            // Extract race code from prefix (chara/human/cXXXX/...) and resolve race fallback if needed
            var raceSlash = prefix.IndexOf("chara/human/", StringComparison.OrdinalIgnoreCase);
            var skelCode = raceSlash >= 0 && prefix.Length >= raceSlash + 17
                ? prefix.Substring(raceSlash + 12, 5)
                : "c0201";
            raceId = GameDataService.ParseRaceIdFromSkeleton(skelCode);

            var resolvedPath = gameData.ResolveGamePapPath(raceId, targetKey);
            if (resolvedPath != null)
            {
                rewritten = resolvedPath;
                exactRace = resolvedPath.Contains($"/c{raceId:D4}/", StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                rewritten = $"{prefix}bt_common/{targetKey}.pap";
                exactRace = true;
            }

            var vanillaBytes = resolvedPath != null ? gameData.GetGameFileBytes(resolvedPath) : null;
            var skipThisIntro = isIntro && match.SkipIntro;
            patchJob = new PapPatchJob(GameDataService.ExtractLeafName(targetKey), vanillaBytes, skipThisIntro);
            return true;
        }

        var tmbMatch = ActionTmbRewriteRegex().Match(normalized);
        if (tmbMatch.Success)
        {
            var relTmb = tmbMatch.Groups[2].Value;
            var match = swaps.FirstOrDefault(s =>
                s.TmbGamePaths.Contains(normalized)
                || s.TimelineKeys.Contains(relTmb));

            if (match?.TargetEmote == null)
                return false;

            matchedSwap = match;
            var target = match.TargetEmote;
            rewritten = $"chara/action/{target.PrimaryTimelineKey}.tmb";
            return true;
        }

        return false;
    }

    private static List<string> GetEditableJsonFiles(string modFullPath)
    {
        var files = new List<string>();
        var meta = Path.Combine(modFullPath, "meta.json");
        if (File.Exists(meta)) files.Add(meta);
        var def = Path.Combine(modFullPath, "default_mod.json");
        if (File.Exists(def)) files.Add(def);
        files.AddRange(Directory.GetFiles(modFullPath, "group_*.json"));
        return files;
    }

    private static List<JsonObject> ExtractContainersFromJson(string jsonPath, JsonObject rootNode)
    {
        var list = new List<JsonObject>();
        var name = Path.GetFileName(jsonPath);

        if (name.Equals("meta.json", StringComparison.OrdinalIgnoreCase))
        {
            if (rootNode["DefaultData"] is JsonObject defDataObj)
                list.Add(defDataObj);
            else if (rootNode["Default"] is JsonObject defObj)
                list.Add(defObj);
            if (rootNode["Groups"] is JsonArray groups)
            {
                foreach (var g in groups)
                {
                    if (g is not JsonObject gObj) continue;
                    if (gObj["Options"] is JsonArray opts)
                        foreach (var o in opts)
                            if (o is JsonObject oObj) list.Add(oObj);
                    if (gObj["Containers"] is JsonArray conts)
                        foreach (var c in conts)
                            if (c is JsonObject cObj) list.Add(cObj);
                }
            }
        }
        else if (name.Equals("default_mod.json", StringComparison.OrdinalIgnoreCase))
        {
            list.Add(rootNode);
        }
        else
        {
            if (rootNode["Options"] is JsonArray opts)
                foreach (var o in opts)
                    if (o is JsonObject oObj) list.Add(oObj);
            if (rootNode["Containers"] is JsonArray conts)
                foreach (var c in conts)
                    if (c is JsonObject cObj) list.Add(cObj);
        }

        return list;
    }

    private static void BackupSingleFile(string modRoot, string filePath, string backupDir)
    {
        if (!File.Exists(filePath)) return;
        var rel = Path.GetRelativePath(modRoot, filePath);
        var dest = Path.Combine(backupDir, rel);
        if (File.Exists(dest)) return; // Already backed up in this operation
        var dir = Path.GetDirectoryName(dest);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.Copy(filePath, dest, overwrite: false);
    }

    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(destDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: true);
        }

        foreach (var subDir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(destDir, Path.GetFileName(subDir));
            CopyDirectory(subDir, destSub);
        }
    }

    private static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(cleaned) ? "Swapped Mod" : cleaned;
    }

    private static string ReplaceCaseInsensitive(string input, string oldValue, string newValue)
    {
        return Regex.Replace(input, Regex.Escape(oldValue), newValue.Replace("$", "$$"), RegexOptions.IgnoreCase);
    }
}
