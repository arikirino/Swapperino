using System.Numerics;
using System.Reflection;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using Swapperino.Models;
using Swapperino.Services;

namespace Swapperino.Windows;

public sealed class MainWindow : Window
{
    public enum ActiveTab
    {
        Gear,
        Emotes,
        History,
        Settings,
    }

    // Same clean palette as Babel
    private static readonly Vector4 Green = new(0.45f, 0.85f, 0.55f, 1f);
    private static readonly Vector4 Amber = new(0.95f, 0.78f, 0.40f, 1f);
    private static readonly Vector4 Red = new(0.95f, 0.45f, 0.45f, 1f);
    private static readonly Vector4 Blue = new(0.58f, 0.80f, 0.98f, 1f);
    private static readonly Vector4 Muted = new(0.62f, 0.62f, 0.68f, 1f);
    private static readonly Vector4 GreyedOut = new(0.46f, 0.46f, 0.50f, 1f);
    private static readonly Vector4 GreyedOutIconTint = new(0.55f, 0.55f, 0.55f, 0.55f);
    private static readonly Vector4 PrimaryBtn = new(0.30f, 0.24f, 0.52f, 0.95f);
    private static readonly Vector4 PrimaryBtnHover = new(0.38f, 0.31f, 0.64f, 1.0f);
    private static readonly Vector4 DangerBtn = new(0.55f, 0.20f, 0.20f, 0.85f);

    private readonly Configuration config;
    private readonly GameDataService gameData;
    private readonly PenumbraIpcService penumbra;
    private readonly ModScannerService scanner;
    private readonly ModSwapService swapper;
    private readonly AnimationPreviewService preview;
    private readonly ITextureProvider textureProvider;

    private ActiveTab currentTab = ActiveTab.Gear;
    private List<ModSummary> mods = [];
    private int classifyGeneration;
    private volatile bool isClassifyingMods;
    private volatile ModUsageIndex modUsageIndex = ModUsageIndex.Empty;
    private string modSearch = string.Empty;
    private string selectedModDir = string.Empty;
    private ModScanResult? currentScan;
    private readonly HashSet<uint> missingIcons = [];

    // Output controls
    private bool createCopy;
    private string copyNameInput = string.Empty;

    // Item / Emote picker popup state
    private string pickerSearch = string.Empty;
    private bool focusPickerSearch;
    private bool openGearPickerPopup;
    private bool openEmotePickerPopup;
    private EquipSlotKind pickerSlotCategory = EquipSlotKind.Unknown;
    private int pickerEmoteFilter; // 0 = All, 1 = Looping, 2 = One-shot
    private DetectedGearItem? activeGearRow;
    private DetectedAnimGroup? activeAnimRow;
    private List<GameItemEntry> filteredPickerItems = [];
    private List<GameEmoteEntry> filteredPickerEmotes = [];
    private string lastPickerQuery = "\0";
    private EquipSlotKind lastPickerSlot = EquipSlotKind.Unknown;
    private int lastPickerEmoteFilter = -1;

    private static readonly (EquipSlotKind Slot, string Label, bool SeparatorAfter)[] SlotCategories =
    [
        (EquipSlotKind.Unknown, "All Items", true),
        (EquipSlotKind.Head, "Head", false),
        (EquipSlotKind.Body, "Body", false),
        (EquipSlotKind.Hands, "Hands", false),
        (EquipSlotKind.Legs, "Legs", false),
        (EquipSlotKind.Feet, "Feet", true),
        (EquipSlotKind.Ears, "Ears", false),
        (EquipSlotKind.Neck, "Neck", false),
        (EquipSlotKind.Wrists, "Wrists", false),
        (EquipSlotKind.RFinger, "Right Ring", false),
        (EquipSlotKind.LFinger, "Left Ring", true),
        (EquipSlotKind.MainHand, "Main Hand", false),
        (EquipSlotKind.OffHand, "Off Hand", false),
    ];

    // Status banner
    private string statusMessage = string.Empty;
    private bool statusIsError;
    private string statusModDir = string.Empty;
    private GameEmoteEntry? statusPlayEmote;
    private List<string> statusWarnings = [];

    public MainWindow(
        Configuration config,
        GameDataService gameData,
        PenumbraIpcService penumbra,
        ModScannerService scanner,
        ModSwapService swapper,
        AnimationPreviewService preview,
        ITextureProvider textureProvider)
        : base($"Swapperino v{GetVersionString()}###SwapperinoMain")
    {
        this.config = config;
        this.gameData = gameData;
        this.penumbra = penumbra;
        this.scanner = scanner;
        this.swapper = swapper;
        this.preview = preview;
        this.textureProvider = textureProvider;

        createCopy = config.CreateCopyByDefault;

        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(780, 500),
            MaximumSize = new Vector2(1800, 1200),
        };
        Size = new Vector2(960, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public void OpenTab(ActiveTab tab)
    {
        SwitchTab(tab);
        IsOpen = true;
        if (mods.Count == 0)
            RefreshModList();
    }

    private void SwitchTab(ActiveTab tab)
    {
        if (currentTab == tab) return;
        currentTab = tab;

        if (currentScan != null && !string.IsNullOrEmpty(selectedModDir))
        {
            var match = mods.FirstOrDefault(m => m.DirectoryName.Equals(selectedModDir, StringComparison.OrdinalIgnoreCase));
            if (match != null && !ModBelongsToTab(match, currentTab))
            {
                selectedModDir = string.Empty;
                currentScan = null;
                ClearStatus();
            }
        }
    }

    private static bool ModBelongsToTab(ModSummary mod, ActiveTab tab)
    {
        if (!mod.IsClassified)
            return tab == ActiveTab.Gear;

        return tab switch
        {
            ActiveTab.Emotes => mod.HasAnims,
            ActiveTab.Gear => !mod.HasAnims || mod.HasGear,
            _ => true,
        };
    }

    public override void OnOpen()
    {
        RefreshModList();
    }

    private void RefreshModList()
    {
        var fresh = penumbra.GetMods();
        mods = fresh;

        var gen = ++classifyGeneration;
        isClassifyingMods = true;
        _ = Task.Run(() =>
        {
            var builder = new ModUsageIndex.Builder();
            foreach (var mod in fresh)
            {
                if (gen != classifyGeneration)
                    return;

                var (hasGear, hasAnims) = scanner.IndexMod(mod, builder);
                mod.HasGear = hasGear;
                mod.HasAnims = hasAnims;
                mod.IsClassified = true;
            }

            if (gen == classifyGeneration)
            {
                modUsageIndex = builder.Build();
                isClassifyingMods = false;
            }
        });

        if (!string.IsNullOrEmpty(selectedModDir))
        {
            var match = mods.FirstOrDefault(m => m.DirectoryName.Equals(selectedModDir, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                SelectMod(match);
        }
    }

    private void SelectMod(ModSummary mod)
    {
        selectedModDir = mod.DirectoryName;
        currentScan = scanner.ScanMod(mod);
        copyNameInput = $"{mod.DisplayName} (Swapped)";
        ClearStatus();
    }

    private void ClearStatus()
    {
        statusMessage = string.Empty;
        statusIsError = false;
        statusModDir = string.Empty;
        statusPlayEmote = null;
        statusWarnings = [];
    }

    public override void Draw()
    {
        DrawTopBar();
        ImGui.Separator();

        if (currentTab == ActiveTab.Settings)
        {
            DrawSettingsTab();
            return;
        }

        if (!penumbra.IsAvailable)
        {
            DrawPenumbraMissingBanner();
            return;
        }

        if (currentTab == ActiveTab.History)
        {
            DrawHistoryTab();
            return;
        }

        var avail = ImGui.GetContentRegionAvail();
        var sidebarWidth = Math.Clamp(avail.X * 0.27f, 210f, 290f);

        using (var left = ImRaii.Child("##ModSidebar", new Vector2(sidebarWidth, avail.Y), true))
        {
            if (left) DrawModSidebar();
        }

        ImGui.SameLine();

        using (var right = ImRaii.Child("##MainContent", new Vector2(0, avail.Y), false))
        {
            if (right)
            {
                if (currentTab == ActiveTab.Gear)
                    DrawGearPane();
                else
                    DrawEmotesPane();
            }
        }
    }

    private void DrawTopBar()
    {
        DrawTabButton("Gear & Items", ActiveTab.Gear);
        ImGui.SameLine();
        DrawTabButton("Emotes & Anims", ActiveTab.Emotes);
        ImGui.SameLine();
        DrawTabButton($"History ({config.History.Count})", ActiveTab.History);
        ImGui.SameLine();
        DrawTabButton("Settings", ActiveTab.Settings);

        var rightBtnWidth = 175f;
        var cursorX = ImGui.GetWindowContentRegionMax().X - rightBtnWidth;
        if (cursorX > ImGui.GetCursorPosX() + 10f)
        {
            ImGui.SameLine(cursorX);
            if (ImGui.Button("Redraw Me"))
                penumbra.RedrawSelf();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Reloads your character in-game");

            ImGui.SameLine();
            if (ImGui.Button("Refresh Mods"))
                RefreshModList();
        }
    }

    private void DrawTabButton(string label, ActiveTab tab)
    {
        var active = currentTab == tab;
        using var col = ImRaii.PushColor(ImGuiCol.Button, active ? PrimaryBtn : new Vector4(0.18f, 0.18f, 0.22f, 0.9f));
        using var colH = ImRaii.PushColor(ImGuiCol.ButtonHovered, active ? PrimaryBtnHover : new Vector4(0.24f, 0.24f, 0.30f, 1.0f));
        if (ImGui.Button(label))
            SwitchTab(tab);
    }

    private void DrawPenumbraMissingBanner()
    {
        ImGui.Spacing();
        ImGui.TextColored(Red, penumbra.StatusError);
        ImGui.TextColored(Muted, "Make sure Penumbra is installed and enabled, then try again.");
        ImGui.Spacing();
        if (ImGui.Button("Check Penumbra Again"))
            RefreshModList();
    }

    private void DrawModSidebar()
    {
        var tabMods = mods.Where(m => ModBelongsToTab(m, currentTab)).ToList();
        var headerLabel = currentTab == ActiveTab.Emotes
            ? $"Emote & anim mods ({tabMods.Count})"
            : $"Gear & other mods ({tabMods.Count})";

        ImGui.TextColored(Muted, isClassifyingMods ? $"{headerLabel} (sorting...)" : headerLabel);
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##ModSearch", "Search mods...", ref modSearch, 128);
        ImGui.Spacing();

        var query = modSearch.Trim().ToLowerInvariant();
        using var list = ImRaii.Child("##ModListScroll", new Vector2(0, 0), false);
        if (!list) return;

        if (tabMods.Count == 0)
        {
            ImGui.TextColored(Muted, isClassifyingMods
                ? "Sorting mods..."
                : (currentTab == ActiveTab.Emotes ? "No emote or animation mods found." : "No gear mods found."));
            return;
        }

        foreach (var mod in tabMods)
        {
            if (!string.IsNullOrEmpty(query) && !mod.SearchKey.Contains(query, StringComparison.Ordinal))
                continue;

            var isSelected = mod.DirectoryName.Equals(selectedModDir, StringComparison.OrdinalIgnoreCase);
            if (ImGui.Selectable($"{mod.DisplayName}##{mod.DirectoryName}", isSelected))
                SelectMod(mod);
        }
    }

    private void DrawGearPane()
    {
        if (currentScan == null)
        {
            ImGui.Spacing();
            ImGui.TextColored(Muted, "Pick a mod on the left.");
            return;
        }

        if (!string.IsNullOrEmpty(currentScan.ErrorMessage))
        {
            ImGui.TextColored(Red, currentScan.ErrorMessage);
            return;
        }

        // Header
        ImGui.TextUnformatted(currentScan.ModDisplayName);
        ImGui.SameLine();
        ImGui.TextColored(Muted, $"({currentScan.GearItems.Count} item{(currentScan.GearItems.Count == 1 ? "" : "s")})");

        ImGui.SameLine();
        if (ImGui.SmallButton("Open in Penumbra"))
            penumbra.OpenModInPenumbra(currentScan.ModDirectory, currentScan.ModDisplayName);

        if (currentScan.GearItems.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Muted, "No gear or weapons in this mod.");
            if (currentScan.AnimGroups.Count > 0)
            {
                ImGui.TextColored(Blue, $"Found {currentScan.AnimGroups.Count} animation(s) instead.");
                if (ImGui.Button("Go to Emotes & Anims"))
                    currentTab = ActiveTab.Emotes;
            }
            return;
        }

        // Quick actions row
        ImGui.Spacing();
        if (ImGui.Button("Use Equipped"))
            FillGearFromEquipped();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Fills each slot from what you're wearing");

        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            foreach (var item in currentScan.GearItems)
                item.TargetItem = null;
        }

        ImGui.Spacing();

        // Reserve space for footer
        var footerHeight = string.IsNullOrEmpty(statusMessage) ? 105f : 155f;
        var tableHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y - footerHeight);

        using (var table = ImRaii.Table("##GearSwapTable", 4,
                   ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                   new Vector2(0, tableHeight)))
        {
            if (table)
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Slot", ImGuiTableColumnFlags.WidthFixed, 84f);
                ImGui.TableSetupColumn("Mod replaces", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 22f);
                ImGui.TableSetupColumn("Swap to", ImGuiTableColumnFlags.WidthStretch, 1.15f);
                ImGui.TableHeadersRow();

                for (var i = 0; i < currentScan.GearItems.Count; i++)
                {
                    var row = currentScan.GearItems[i];
                    using var id = ImRaii.PushId(i);
                    ImGui.TableNextRow();

                    // Col 0: Slot
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(Blue, row.Slot.ToDisplayName());

                    // Col 1: Source item
                    ImGui.TableNextColumn();
                    DrawGameIcon(row.MatchedItem?.IconId ?? 0, 22f);
                    ImGui.SameLine(0, 6f);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(row.DisplayName);
                    if (ImGui.IsItemHovered())
                    {
                        var opts = row.OptionNames.Count > 0 ? string.Join(", ", row.OptionNames.Take(4)) : "Default";
                        ImGui.SetTooltip($"{row.ModelCode}\nIn: {opts}");
                    }

                    // Col 2: Arrow
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(row.TargetItem != null ? Green : Muted, "->");

                    // Col 3: Target picker
                    ImGui.TableNextColumn();
                    var clearWidth = row.TargetItem != null ? 28f : 0f;
                    var btnWidth = Math.Max(120f, ImGui.GetContentRegionAvail().X - clearWidth - 4f);

                    if (row.TargetItem != null)
                    {
                        DrawGameIcon(row.TargetItem.IconId, 22f);
                        ImGui.SameLine(0, 6f);
                        btnWidth = Math.Max(100f, ImGui.GetContentRegionAvail().X - clearWidth - 4f);
                    }

                    var btnLabel = row.TargetItem != null ? row.TargetItem.Name : "Pick item...";
                    if (ImGui.Button($"{btnLabel}##PickGear", new Vector2(btnWidth, 0)))
                    {
                        activeGearRow = row;
                        pickerSlotCategory = row.Slot;
                        pickerSearch = string.Empty;
                        lastPickerQuery = "\0";
                        focusPickerSearch = true;
                        openGearPickerPopup = true;
                    }

                    if (row.TargetItem != null)
                    {
                        ImGui.SameLine(0, 4f);
                        if (ImGui.Button("x##ClearGear", new Vector2(24f, 0)))
                            row.TargetItem = null;
                    }
                }
            }
        }

        if (openGearPickerPopup)
        {
            openGearPickerPopup = false;
            ImGui.OpenPopup("##GearItemPickerPopup");
        }
        DrawGearPickerPopup();
        ImGui.Separator();
        DrawSwapFooter(
            selectedCount: currentScan.GearItems.Count(g => g.TargetItem != null),
            noun: "item",
            onApply: ApplyCurrentGearSwaps);
    }

    private void DrawEmotesPane()
    {
        if (currentScan == null)
        {
            ImGui.Spacing();
            ImGui.TextColored(Muted, "Pick a mod on the left.");
            return;
        }

        if (!string.IsNullOrEmpty(currentScan.ErrorMessage))
        {
            ImGui.TextColored(Red, currentScan.ErrorMessage);
            return;
        }

        ImGui.TextUnformatted(currentScan.ModDisplayName);
        ImGui.SameLine();
        ImGui.TextColored(Muted, $"({currentScan.AnimGroups.Count} animation{(currentScan.AnimGroups.Count == 1 ? "" : "s")})");

        ImGui.SameLine();
        if (ImGui.SmallButton("Open in Penumbra"))
            penumbra.OpenModInPenumbra(currentScan.ModDirectory, currentScan.ModDisplayName);

        if (currentScan.AnimGroups.Count == 0)
        {
            ImGui.Spacing();
            ImGui.TextColored(Muted, "No emotes or animations in this mod.");
            if (currentScan.GearItems.Count > 0)
            {
                ImGui.TextColored(Blue, $"Found {currentScan.GearItems.Count} gear item(s) instead.");
                if (ImGui.Button("Go to Gear & Items"))
                    currentTab = ActiveTab.Gear;
            }
            return;
        }

        ImGui.Spacing();
        var preferLoop = config.PreferLoopingEmotes;
        if (ImGui.Checkbox("Match looping emotes", ref preferLoop))
        {
            config.PreferLoopingEmotes = preferLoop;
            config.Save();
        }
        ImGui.SameLine();
        if (ImGui.Button("Clear"))
        {
            foreach (var a in currentScan.AnimGroups)
            {
                a.TargetEmote = null;
                a.SkipIntro = false;
            }
        }

        ImGui.Spacing();

        var footerHeight = string.IsNullOrEmpty(statusMessage) ? 105f : 155f;
        var tableHeight = Math.Max(140f, ImGui.GetContentRegionAvail().Y - footerHeight);

        using (var table = ImRaii.Table("##AnimSwapTable", 5,
                   ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp,
                   new Vector2(0, tableHeight)))
        {
            if (table)
            {
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthFixed, 56f);
                ImGui.TableSetupColumn("Mod replaces", ImGuiTableColumnFlags.WidthStretch, 0.95f);
                ImGui.TableSetupColumn("", ImGuiTableColumnFlags.WidthFixed, 22f);
                ImGui.TableSetupColumn("Swap to emote", ImGuiTableColumnFlags.WidthStretch, 1.1f);
                ImGui.TableSetupColumn("Options", ImGuiTableColumnFlags.WidthFixed, 140f);
                ImGui.TableHeadersRow();

                for (var i = 0; i < currentScan.AnimGroups.Count; i++)
                {
                    var row = currentScan.AnimGroups[i];
                    using var id = ImRaii.PushId(i);
                    ImGui.TableNextRow();

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    var typeLabel = row.MatchedEmote?.IsPose == true ? "Pose" : (row.IsLooping ? "Loop" : "Once");
                    ImGui.TextColored(row.IsLooping ? Blue : Muted, typeLabel);

                    ImGui.TableNextColumn();
                    DrawGameIcon(row.MatchedEmote?.IconId ?? 0, 22f);
                    ImGui.SameLine(0, 6f);
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(row.DisplayName);
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip(
                            $"{row.PapGamePaths.Count} .pap, {row.TmbGamePaths.Count} .tmb\n" +
                            $"Skeletons: {(row.SkeletonIds.Count > 0 ? string.Join(", ", row.SkeletonIds.Take(6)) : "any")}\n" +
                            $"Keys: {string.Join(", ", row.TimelineKeys.Take(4))}");
                    }

                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextColored(row.TargetEmote != null ? Green : Muted, "->");

                    ImGui.TableNextColumn();
                    var clearWidth = row.TargetEmote != null ? 28f : 0f;
                    if (row.TargetEmote != null)
                    {
                        DrawGameIcon(row.TargetEmote.IconId, 22f);
                        ImGui.SameLine(0, 6f);
                    }

                    var btnWidth = Math.Max(110f, ImGui.GetContentRegionAvail().X - clearWidth - 4f);
                    var btnLabel = row.TargetEmote != null
                        ? (row.TargetEmote.IsPose || string.IsNullOrEmpty(row.TargetEmote.SlashCommand)
                            ? row.TargetEmote.Name
                            : $"{row.TargetEmote.Name} ({row.TargetEmote.SlashCommand})")
                        : "Pick emote...";

                    if (ImGui.Button($"{btnLabel}##PickEmote", new Vector2(btnWidth, 0)))
                    {
                        activeAnimRow = row;
                        pickerEmoteFilter = row.MatchedEmote?.IsPose == true
                            ? 3
                            : (config.PreferLoopingEmotes && row.IsLooping ? 1 : 0);
                        pickerSearch = string.Empty;
                        lastPickerQuery = "\0";
                        lastPickerEmoteFilter = -1;
                        focusPickerSearch = true;
                        openEmotePickerPopup = true;
                    }

                    if (row.TargetEmote != null)
                    {
                        ImGui.SameLine(0, 4f);
                        if (ImGui.Button("x##ClearEmote", new Vector2(24f, 0)))
                        {
                            row.TargetEmote = null;
                            row.SkipIntro = false;
                        }
                    }

                    // Col 4: Play preview + Skip intro
                    ImGui.TableNextColumn();
                    var playTarget = row.TargetEmote ?? row.MatchedEmote;
                    using (ImRaii.Disabled(playTarget == null))
                    {
                        if (ImGui.SmallButton("Play##PlayRow") && playTarget != null)
                            PreviewEmote(playTarget);
                    }
                    if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && playTarget != null)
                        ImGui.SetTooltip($"Play {playTarget.Name} on your character");

                    if (row.TargetEmote is { HasAnimatedIntro: true })
                    {
                        ImGui.SameLine(0, 6f);
                        var skip = row.SkipIntro;
                        if (ImGui.Checkbox("Skip intro", ref skip))
                            row.SkipIntro = skip;
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip("Skips the opening animation and goes straight to the loop");
                    }
                }
            }
        }

        if (openEmotePickerPopup)
        {
            openEmotePickerPopup = false;
            ImGui.OpenPopup("##EmotePickerPopup");
        }
        DrawEmotePickerPopup();
        ImGui.Separator();
        DrawSwapFooter(
            selectedCount: currentScan.AnimGroups.Count(a => a.TargetEmote != null),
            noun: "emote",
            onApply: ApplyCurrentAnimSwaps);
    }

    private void DrawSwapFooter(int selectedCount, string noun, Action onApply)
    {
        ImGui.Spacing();

        if (ImGui.RadioButton("Save as new mod", createCopy))
        {
            createCopy = true;
            config.CreateCopyByDefault = true;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keeps your original mod untouched");

        ImGui.SameLine();
        if (ImGui.RadioButton("Edit this mod", !createCopy))
        {
            createCopy = false;
            config.CreateCopyByDefault = false;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Saves a backup so you can undo in History");

        ImGui.SameLine();
        var autoRedraw = config.AutoRedrawAfterSwap;
        if (ImGui.Checkbox("Redraw me after swap", ref autoRedraw))
        {
            config.AutoRedrawAfterSwap = autoRedraw;
            config.Save();
        }

        ImGui.SameLine();
        var notifySync = config.NotifySyncPlugins;
        if (ImGui.Checkbox("Notify sync plugins", ref notifySync))
        {
            config.NotifySyncPlugins = notifySync;
            config.Save();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Toggles an enabled mod off and on after editing so sync plugins pick up the change");

        if (createCopy)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Muted, "New mod name:");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(Math.Max(200f, ImGui.GetContentRegionAvail().X - 180f));
            ImGui.InputText("##NewModName", ref copyNameInput, 128);
            ImGui.SameLine();
        }

        using (var dis = ImRaii.Disabled(selectedCount == 0))
        using (var col = ImRaii.PushColor(ImGuiCol.Button, PrimaryBtn))
        using (var colH = ImRaii.PushColor(ImGuiCol.ButtonHovered, PrimaryBtnHover))
        {
            var label = selectedCount > 0
                ? $"Swap {selectedCount} {noun}{(selectedCount == 1 ? "" : "s")}"
                : $"Pick {(noun == "item" ? "an item" : "an emote")} first";
            if (ImGui.Button(label, new Vector2(170f, 0)))
                onApply();
        }

        if (!string.IsNullOrEmpty(statusMessage))
        {
            ImGui.Spacing();
            ImGui.TextColored(statusIsError ? Red : Green, statusMessage);
            if (!statusIsError && !string.IsNullOrEmpty(statusModDir))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Open in Penumbra##StatusOpen"))
                    penumbra.OpenModInPenumbra(statusModDir, statusModDir);
            }

            if (!statusIsError && statusPlayEmote != null)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"Play {statusPlayEmote.Name}##StatusPlay"))
                    PreviewEmote(statusPlayEmote);
            }

            foreach (var warn in statusWarnings.Take(2))
                ImGui.TextColored(Amber, warn);
        }
    }

    private void DrawGearPickerPopup()
    {
        ImGui.SetNextWindowSize(new Vector2(580, 460), ImGuiCond.Appearing);
        using var popup = ImRaii.Popup("##GearItemPickerPopup");
        if (!popup || activeGearRow == null) return;

        // Left: slot category list
        using (var catCol = ImRaii.Child("##GearCatCol", new Vector2(130, 430), true))
        {
            if (catCol)
            {
                ImGui.TextColored(Muted, "Category");
                ImGui.Separator();
                foreach (var (slot, label, sepAfter) in SlotCategories)
                {
                    var selected = pickerSlotCategory == slot;
                    var isOriginalSlot = slot == activeGearRow.Slot && slot != EquipSlotKind.Unknown;
                    if (isOriginalSlot && !selected)
                        ImGui.PushStyleColor(ImGuiCol.Text, Amber);

                    if (ImGui.Selectable($"{label}##Cat{(int)slot}", selected))
                    {
                        pickerSlotCategory = slot;
                        lastPickerQuery = "\0";
                    }

                    if (isOriginalSlot && !selected)
                        ImGui.PopStyleColor();

                    if (sepAfter)
                        ImGui.Separator();
                }
            }
        }

        ImGui.SameLine();

        // Right: search + equipped shortcut + item list
        using (var listCol = ImRaii.Child("##GearListCol", new Vector2(0, 430), false))
        {
            if (!listCol) return;

            var activeSlot = pickerSlotCategory;
            var usage = modUsageIndex;
            var highlightMode = config.UsedItemHighlight;
            var heading = activeSlot == EquipSlotKind.Unknown
                ? "All items"
                : $"{activeSlot.ToDisplayName()} items";
            ImGui.TextColored(Muted, heading);

            // Equipped shortcut for the selected category (or original slot when viewing All)
            var shortcutSlot = activeSlot != EquipSlotKind.Unknown ? activeSlot : activeGearRow.Slot;
            var equipped = gameData.GetCurrentlyEquippedItems();
            if (equipped.TryGetValue(shortcutSlot, out var worn))
            {
                var wornUsed = highlightMode != UsedItemHighlightMode.Off
                    && usage.HasOtherModUsing(worn, selectedModDir);

                ImGui.SameLine();
                using var wornCol = wornUsed
                    ? ImRaii.PushColor(ImGuiCol.Text, highlightMode == UsedItemHighlightMode.Red ? Red : GreyedOut)
                    : null;
                if (ImGui.SmallButton($"Use equipped ({worn.Name})"))
                {
                    activeGearRow.TargetItem = worn;
                    ImGui.CloseCurrentPopup();
                    return;
                }
                if (wornUsed && ImGui.IsItemHovered())
                    DrawUsedByTooltip(usage.GetOtherModsUsing(worn, selectedModDir));
            }

            if (focusPickerSearch)
            {
                ImGui.SetKeyboardFocusHere();
                focusPickerSearch = false;
            }
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##GearPickerSearch", "Search items...", ref pickerSearch, 128);

            var query = pickerSearch.Trim().ToLowerInvariant();
            if (query != lastPickerQuery || activeSlot != lastPickerSlot)
            {
                lastPickerQuery = query;
                lastPickerSlot = activeSlot;

                var pool = activeSlot == EquipSlotKind.Unknown
                    ? gameData.AllItems
                    : gameData.GetItemsForSlot(activeSlot);
                if (string.IsNullOrEmpty(query))
                {
                    filteredPickerItems = pool.ToList();
                }
                else
                {
                    var parts = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    filteredPickerItems = pool.Where(item =>
                        parts.All(p => item.SearchKey.Contains(p, StringComparison.Ordinal))).ToList();
                }
            }

            ImGui.Separator();

            using var child = ImRaii.Child("##GearPickerList", new Vector2(0, 0), false);
            if (!child) return;

            if (filteredPickerItems.Count == 0)
            {
                ImGui.TextColored(Muted, "No matching items.");
                return;
            }

            var clipper = new ImGuiListClipper();
            clipper.Begin(filteredPickerItems.Count, 26f);
            while (clipper.Step())
            {
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var item = filteredPickerItems[i];
                    var isUsed = highlightMode != UsedItemHighlightMode.Off
                        && usage.HasOtherModUsing(item, selectedModDir);

                    using var id = ImRaii.PushId((int)item.RowId);
                    DrawGameIcon(item.IconId, 20f, isUsed && highlightMode == UsedItemHighlightMode.GreyOut ? GreyedOutIconTint : null);
                    ImGui.SameLine(0, 6f);

                    using var textCol = isUsed
                        ? ImRaii.PushColor(ImGuiCol.Text, highlightMode == UsedItemHighlightMode.Red ? Red : GreyedOut)
                        : null;
                    var label = activeSlot == EquipSlotKind.Unknown
                        ? $"{item.Name}  [{item.Slot.ToDisplayName()}]"
                        : item.Name;
                    if (ImGui.Selectable(label, false, ImGuiSelectableFlags.None, new Vector2(0, 22f)))
                    {
                        activeGearRow.TargetItem = item;
                        ImGui.CloseCurrentPopup();
                    }
                    if (isUsed && ImGui.IsItemHovered())
                        DrawUsedByTooltip(usage.GetOtherModsUsing(item, selectedModDir));
                }
            }
            clipper.End();
        }
    }

    private void DrawEmotePickerPopup()
    {
        ImGui.SetNextWindowSize(new Vector2(440, 440), ImGuiCond.Appearing);
        using var popup = ImRaii.Popup("##EmotePickerPopup");
        if (!popup || activeAnimRow == null) return;

        // Filter pills
        if (ImGui.RadioButton("All##EmoteAll", pickerEmoteFilter == 0)) pickerEmoteFilter = 0;
        ImGui.SameLine();
        if (ImGui.RadioButton("Looping##EmoteLoop", pickerEmoteFilter == 1)) pickerEmoteFilter = 1;
        ImGui.SameLine();
        if (ImGui.RadioButton("One-shot##EmoteOnce", pickerEmoteFilter == 2)) pickerEmoteFilter = 2;
        ImGui.SameLine();
        if (ImGui.RadioButton("Poses##EmotePoses", pickerEmoteFilter == 3)) pickerEmoteFilter = 3;

        if (focusPickerSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusPickerSearch = false;
        }
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##EmotePickerSearch", "Search emotes or poses...", ref pickerSearch, 128);

        var query = pickerSearch.Trim().ToLowerInvariant();
        if (query != lastPickerQuery || pickerEmoteFilter != lastPickerEmoteFilter)
        {
            lastPickerQuery = query;
            lastPickerEmoteFilter = pickerEmoteFilter;

            IEnumerable<GameEmoteEntry> pool = pickerEmoteFilter switch
            {
                1 => gameData.AllEmotes.Where(e => e.IsLooping && !e.IsPose),
                2 => gameData.AllEmotes.Where(e => !e.IsLooping && !e.IsPose),
                3 => gameData.AllEmotes.Where(e => e.IsPose),
                _ => gameData.AllEmotes,
            };
            if (string.IsNullOrEmpty(query))
            {
                filteredPickerEmotes = pool.ToList();
            }
            else
            {
                var parts = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                filteredPickerEmotes = pool.Where(e =>
                    parts.All(p => e.SearchKey.Contains(p, StringComparison.Ordinal))).ToList();
            }
        }

        ImGui.Separator();

        using var child = ImRaii.Child("##EmotePickerList", new Vector2(0, 320), false);
        if (!child) return;

        var usage = modUsageIndex;
        var highlightMode = config.UsedItemHighlight;
        var clipper = new ImGuiListClipper();
        clipper.Begin(filteredPickerEmotes.Count, 26f);
        while (clipper.Step())
        {
            for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
            {
                var emote = filteredPickerEmotes[i];
                var isUsed = highlightMode != UsedItemHighlightMode.Off
                    && usage.HasOtherModUsing(emote, selectedModDir);

                using var id = ImRaii.PushId((int)emote.RowId);
                DrawGameIcon(emote.IconId, 20f, isUsed && highlightMode == UsedItemHighlightMode.GreyOut ? GreyedOutIconTint : null);
                ImGui.SameLine(0, 6f);

                using var textCol = isUsed
                    ? ImRaii.PushColor(ImGuiCol.Text, highlightMode == UsedItemHighlightMode.Red ? Red : GreyedOut)
                    : null;
                var label = emote.IsPose || string.IsNullOrEmpty(emote.SlashCommand)
                    ? emote.Name
                    : $"{emote.Name}  ({emote.SlashCommand})";
                if (ImGui.Selectable(label, false, ImGuiSelectableFlags.None, new Vector2(0, 22f)))
                {
                    activeAnimRow.TargetEmote = emote;
                    if (!emote.HasAnimatedIntro)
                        activeAnimRow.SkipIntro = false;
                    ImGui.CloseCurrentPopup();
                }
                if (isUsed && ImGui.IsItemHovered())
                    DrawUsedByTooltip(usage.GetOtherModsUsing(emote, selectedModDir));
            }
        }
        clipper.End();
    }

    private void DrawHistoryTab()
    {
        ImGui.Spacing();
        if (config.History.Count == 0)
        {
            ImGui.TextColored(Muted, "No swaps yet.");
            return;
        }

        if (!string.IsNullOrEmpty(statusMessage))
        {
            ImGui.TextColored(statusIsError ? Red : Green, statusMessage);
            ImGui.Spacing();
        }

        using var table = ImRaii.Table("##HistoryTable", 4,
            ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingStretchProp);
        if (!table) return;

        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("When", ImGuiTableColumnFlags.WidthFixed, 125f);
        ImGui.TableSetupColumn("Type", ImGuiTableColumnFlags.WidthFixed, 64f);
        ImGui.TableSetupColumn("Details", ImGuiTableColumnFlags.WidthStretch, 1.0f);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 185f);
        ImGui.TableHeadersRow();

        for (var i = 0; i < config.History.Count; i++)
        {
            var entry = config.History[i];
            using var id = ImRaii.PushId(i);
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            ImGui.TextColored(Muted, entry.Timestamp.ToString("MMM dd HH:mm"));

            ImGui.TableNextColumn();
            ImGui.TextColored(entry.Kind == "Gear" ? Blue : Green, entry.Kind);

            ImGui.TableNextColumn();
            ImGui.TextWrapped($"{entry.TargetModDir}: {entry.Summary}");

            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Open in Penumbra"))
                penumbra.OpenModInPenumbra(entry.TargetModDir, entry.TargetModDir);

            if (entry.WasInPlace && !string.IsNullOrEmpty(entry.BackupDir) && Directory.Exists(entry.BackupDir))
            {
                ImGui.SameLine();
                using var col = ImRaii.PushColor(ImGuiCol.Button, DangerBtn);
                if (ImGui.SmallButton("Undo"))
                {
                    var ok = swapper.TryRevertBackup(entry, out var msg);
                    statusMessage = msg;
                    statusIsError = !ok;
                    statusModDir = entry.TargetModDir;
                    statusWarnings = [];
                    if (ok)
                        RefreshModList();
                }
            }
        }
    }

    private void DrawSettingsTab()
    {
        ImGui.Spacing();
        ImGui.TextUnformatted("Items used by other mods");
        ImGui.TextColored(Muted, "Marks items and emotes already changed by other Penumbra mods when picking a swap target.");
        ImGui.Spacing();

        var mode = config.UsedItemHighlight;
        if (ImGui.RadioButton("Highlight in red", mode == UsedItemHighlightMode.Red))
        {
            config.UsedItemHighlight = UsedItemHighlightMode.Red;
            config.Save();
        }
        ImGui.SameLine();
        if (ImGui.RadioButton("Grey out", mode == UsedItemHighlightMode.GreyOut))
        {
            config.UsedItemHighlight = UsedItemHighlightMode.GreyOut;
            config.Save();
        }
        ImGui.SameLine();
        if (ImGui.RadioButton("Off", mode == UsedItemHighlightMode.Off))
        {
            config.UsedItemHighlight = UsedItemHighlightMode.Off;
            config.Save();
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        ImGui.TextUnformatted("Swap defaults");
        ImGui.Spacing();

        var copyByDefault = config.CreateCopyByDefault;
        if (ImGui.Checkbox("Save as new mod by default", ref copyByDefault))
        {
            config.CreateCopyByDefault = copyByDefault;
            createCopy = copyByDefault;
            config.Save();
        }

        var autoRedraw = config.AutoRedrawAfterSwap;
        if (ImGui.Checkbox("Redraw me after swap", ref autoRedraw))
        {
            config.AutoRedrawAfterSwap = autoRedraw;
            config.Save();
        }

        var notifySync = config.NotifySyncPlugins;
        if (ImGui.Checkbox("Notify sync plugins after edit", ref notifySync))
        {
            config.NotifySyncPlugins = notifySync;
            config.Save();
        }

        var preferLoop = config.PreferLoopingEmotes;
        if (ImGui.Checkbox("Match looping emotes", ref preferLoop))
        {
            config.PreferLoopingEmotes = preferLoop;
            config.Save();
        }
    }

    private static void DrawUsedByTooltip(List<string> otherMods)
    {
        if (otherMods.Count == 0)
            return;

        var previewList = string.Join("\n", otherMods.Take(6).Select(m => $"  {m}"));
        var extra = otherMods.Count > 6 ? $"\n  +{otherMods.Count - 6} more" : string.Empty;
        ImGui.SetTooltip($"Used by {otherMods.Count} other mod{(otherMods.Count == 1 ? "" : "s")}:\n{previewList}{extra}");
    }

    private void FillGearFromEquipped()
    {
        if (currentScan == null) return;
        var equipped = gameData.GetCurrentlyEquippedItems();
        var filled = 0;
        foreach (var row in currentScan.GearItems)
        {
            if (equipped.TryGetValue(row.Slot, out var worn))
            {
                row.TargetItem = worn;
                filled++;
            }
        }

        statusMessage = filled > 0
            ? $"Filled {filled} slot{(filled == 1 ? "" : "s")} from your equipped gear."
            : "Couldn't match any equipped gear to this mod's slots.";
        statusIsError = filled == 0;
        statusModDir = string.Empty;
        statusWarnings = [];
    }

    private void PreviewEmote(GameEmoteEntry entry)
    {
        var err = preview.Play(entry);
        if (err != null)
        {
            statusMessage = err;
            statusIsError = true;
            statusModDir = string.Empty;
            statusPlayEmote = null;
            statusWarnings = [];
        }
    }

    private void ApplyCurrentGearSwaps()
    {
        if (currentScan == null) return;
        var active = currentScan.GearItems.Where(g => g.TargetItem != null).ToList();
        var res = swapper.ApplyGearSwaps(currentScan, active, createCopy, copyNameInput, config.AutoRedrawAfterSwap, config.NotifySyncPlugins);

        statusMessage = res.Message;
        statusIsError = !res.Success;
        statusModDir = res.TargetModDir;
        statusPlayEmote = null;
        statusWarnings = res.Warnings;

        if (res.Success)
        {
            var summary = string.Join(", ", active.Take(3).Select(a => $"{a.DisplayName} -> {a.TargetItem!.Name}"));
            if (active.Count > 3) summary += $" (+{active.Count - 3} more)";
            config.AddHistory(new SwapHistoryEntry
            {
                Timestamp = DateTime.Now,
                Kind = "Gear",
                SourceModDir = currentScan.ModDirectory,
                TargetModDir = res.TargetModDir,
                Summary = summary,
                BackupDir = res.BackupDir,
                WasInPlace = !createCopy,
            });
            RefreshModList();
        }
    }

    private void ApplyCurrentAnimSwaps()
    {
        if (currentScan == null) return;
        var active = currentScan.AnimGroups.Where(a => a.TargetEmote != null).ToList();
        var res = swapper.ApplyAnimSwaps(currentScan, active, createCopy, copyNameInput, config.AutoRedrawAfterSwap, config.NotifySyncPlugins);

        statusMessage = res.Message;
        statusIsError = !res.Success;
        statusModDir = res.TargetModDir;
        statusPlayEmote = res.Success ? active.FirstOrDefault()?.TargetEmote : null;
        statusWarnings = res.Warnings;

        if (res.Success)
        {
            var summary = string.Join(", ", active.Take(3).Select(a => $"{a.DisplayName} -> {a.TargetEmote!.Name}"));
            if (active.Count > 3) summary += $" (+{active.Count - 3} more)";
            config.AddHistory(new SwapHistoryEntry
            {
                Timestamp = DateTime.Now,
                Kind = "Emote",
                SourceModDir = currentScan.ModDirectory,
                TargetModDir = res.TargetModDir,
                Summary = summary,
                BackupDir = res.BackupDir,
                WasInPlace = !createCopy,
            });
            RefreshModList();
        }
    }

    private void DrawGameIcon(uint iconId, float size, Vector4? tint = null)
    {
        if (iconId == 0 || missingIcons.Contains(iconId))
        {
            ImGui.Dummy(new Vector2(size, size));
            return;
        }

        try
        {
            if (textureProvider.TryGetFromGameIcon(new GameIconLookup(iconId), out var shared)
                || textureProvider.TryGetFromGameIcon(new GameIconLookup(iconId, hiRes: false), out shared))
            {
                var tex = shared.GetWrapOrDefault();
                if (tex != null)
                {
                    if (tint.HasValue)
                        ImGui.Image(tex.Handle, new Vector2(size, size), Vector2.Zero, Vector2.One, tint.Value);
                    else
                        ImGui.Image(tex.Handle, new Vector2(size, size));
                    return;
                }
            }
            else
            {
                missingIcons.Add(iconId);
            }
        }
        catch
        {
            missingIcons.Add(iconId);
        }

        ImGui.Dummy(new Vector2(size, size));
    }

    private static string GetVersionString()
    {
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        return ver != null ? $"{ver.Major}.{ver.Minor}.{ver.Build}" : "0.1.0";
    }
}
