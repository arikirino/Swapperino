using Dalamud.Configuration;
using Dalamud.Plugin;
using Swapperino.Models;

namespace Swapperino;

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    /// <summary>When true, swaps write to a new mod copy instead of editing the original.</summary>
    public bool CreateCopyByDefault { get; set; } = true;

    /// <summary>Automatically redraw the local player after a swap finishes.</summary>
    public bool AutoRedrawAfterSwap { get; set; } = true;

    /// <summary>Briefly toggle an enabled mod off and on after a swap so sync plugins pick up the edit.</summary>
    public bool NotifySyncPlugins { get; set; } = true;

    /// <summary>Only show looping emotes by default when swapping a looping emote.</summary>
    public bool PreferLoopingEmotes { get; set; } = true;

    /// <summary>Allow picking gear from a different equipment slot.</summary>
    public bool AllowCrossSlotSwaps { get; set; } = false;

    /// <summary>How items/emotes already modified by other Penumbra mods are shown in pickers.</summary>
    public UsedItemHighlightMode UsedItemHighlight { get; set; } = UsedItemHighlightMode.Red;

    /// <summary>Recent swap operations for quick reference and in-place undo.</summary>
    public List<SwapHistoryEntry> History { get; set; } = [];

    [NonSerialized]
    private IDalamudPluginInterface? pluginInterface;

    public void Initialize(IDalamudPluginInterface pi)
    {
        pluginInterface = pi;
    }

    public void AddHistory(SwapHistoryEntry entry)
    {
        History.Insert(0, entry);
        if (History.Count > 30)
            History.RemoveRange(30, History.Count - 30);
        Save();
    }

    public void Save()
    {
        pluginInterface?.SavePluginConfig(this);
    }
}
