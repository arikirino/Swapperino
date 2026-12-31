using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Swapperino.Models;

namespace Swapperino.Services;

public sealed class PenumbraIpcService
{
    private readonly IPluginLog log;

    private readonly ICallGateSubscriber<(int Breaking, int Feature)> apiVersion;
    private readonly ICallGateSubscriber<string> getModDirectory;
    private readonly ICallGateSubscriber<Dictionary<string, string>> getModList;
    private readonly ICallGateSubscriber<string, int> addMod;
    private readonly ICallGateSubscriber<string, string, int> reloadMod;
    private readonly ICallGateSubscriber<int, int, object?> redrawObject;
    private readonly ICallGateSubscriber<int, object?> redrawAll;
    private readonly ICallGateSubscriber<int, string, string, int> openMainWindow;

    public bool IsAvailable { get; private set; }
    public string ModDirectory { get; private set; } = string.Empty;
    public string StatusError { get; private set; } = string.Empty;

    public PenumbraIpcService(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.log = log;

        apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("Penumbra.ApiVersion.V5");
        getModDirectory = pluginInterface.GetIpcSubscriber<string>("Penumbra.GetModDirectory");
        getModList = pluginInterface.GetIpcSubscriber<Dictionary<string, string>>("Penumbra.GetModList");
        addMod = pluginInterface.GetIpcSubscriber<string, int>("Penumbra.AddMod.V5");
        reloadMod = pluginInterface.GetIpcSubscriber<string, string, int>("Penumbra.ReloadMod.V5");
        redrawObject = pluginInterface.GetIpcSubscriber<int, int, object?>("Penumbra.RedrawObject.V5");
        redrawAll = pluginInterface.GetIpcSubscriber<int, object?>("Penumbra.RedrawAll.V5");
        openMainWindow = pluginInterface.GetIpcSubscriber<int, string, string, int>("Penumbra.OpenMainWindow.V5");

        RefreshStatus();
    }

    public bool RefreshStatus()
    {
        try
        {
            var ver = apiVersion.InvokeFunc();
            if (ver.Breaking < 5)
            {
                IsAvailable = false;
                StatusError = $"Penumbra API v{ver.Breaking}.{ver.Feature} is too old. Update Penumbra.";
                return false;
            }

            ModDirectory = getModDirectory.InvokeFunc() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(ModDirectory) || !Directory.Exists(ModDirectory))
            {
                IsAvailable = false;
                StatusError = "Penumbra's mod folder isn't set yet. Set a root folder in Penumbra first.";
                return false;
            }

            IsAvailable = true;
            StatusError = string.Empty;
            return true;
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            StatusError = "Penumbra isn't running or isn't installed.";
            log.Debug(ex, "Penumbra IPC check failed.");
            return false;
        }
    }

    public List<ModSummary> GetMods()
    {
        var list = new List<ModSummary>();
        if (!RefreshStatus())
            return list;

        try
        {
            var raw = getModList.InvokeFunc();
            if (raw == null) return list;

            foreach (var (dirName, displayName) in raw)
            {
                var fullPath = Path.Combine(ModDirectory, dirName);
                var label = string.IsNullOrWhiteSpace(displayName) ? dirName : displayName;
                list.Add(new ModSummary
                {
                    DirectoryName = dirName,
                    DisplayName = label,
                    FullPath = fullPath,
                    SearchKey = $"{label.ToLowerInvariant()} {dirName.ToLowerInvariant()}",
                });
            }

            list.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to query Penumbra mod list.");
            StatusError = "Couldn't read the mod list from Penumbra.";
        }

        return list;
    }

    public bool TryAddMod(string modDirectoryName, out string? error)
    {
        error = null;
        try
        {
            var rc = addMod.InvokeFunc(modDirectoryName);
            if (rc == 0) return true;
            error = $"Penumbra returned code {rc} when adding '{modDirectoryName}'.";
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Penumbra AddMod IPC failed.");
            error = "Couldn't register the new mod in Penumbra. Hit 'Rediscover Mods' in Penumbra.";
            return false;
        }
    }

    public bool TryReloadMod(string modDirectoryName, string modDisplayName, out string? error)
    {
        error = null;
        try
        {
            var rc = reloadMod.InvokeFunc(modDirectoryName, modDisplayName);
            if (rc == 0) return true;
            error = $"Penumbra returned code {rc} when reloading '{modDisplayName}'.";
            return false;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Penumbra ReloadMod IPC failed.");
            error = "Couldn't reload the mod automatically. Reload it in Penumbra.";
            return false;
        }
    }

    public void RedrawSelf()
    {
        try
        {
            // Object index 0 = local player, RedrawType 0 = Redraw
            redrawObject.InvokeAction(0, 0);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Penumbra RedrawObject failed.");
        }
    }

    public void RedrawAll()
    {
        try
        {
            redrawAll.InvokeAction(0);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Penumbra RedrawAll failed.");
        }
    }

    public void OpenModInPenumbra(string modDirectoryName, string modDisplayName)
    {
        try
        {
            // TabType.Mods = 2 in Penumbra
            openMainWindow.InvokeFunc(2, modDirectoryName, modDisplayName);
        }
        catch (Exception ex)
        {
            log.Debug(ex, "Penumbra OpenMainWindow failed.");
        }
    }
}
