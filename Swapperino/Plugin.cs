using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Swapperino.Services;
using Swapperino.Windows;

namespace Swapperino;

public sealed class Plugin : IDalamudPlugin
{
    private const string PrimaryCommand = "/swap";
    private const string AliasCommand = "/swapperino";

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commandManager;
    private readonly WindowSystem windowSystem = new("Swapperino");

    private readonly Configuration config;
    private readonly GameDataService gameData;
    private readonly PenumbraIpcService penumbra;
    private readonly ModScannerService scanner;
    private readonly ModSwapService swapper;
    private readonly AnimationPreviewService preview;
    private readonly MainWindow mainWindow;

    public Plugin(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IDataManager dataManager,
        ITextureProvider textureProvider,
        IObjectTable objectTable,
        IFramework framework,
        IPluginLog pluginLog)
    {
        this.pluginInterface = pluginInterface;
        this.commandManager = commandManager;

        var configDir = pluginInterface.GetPluginConfigDirectory();
        config = pluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Initialize(pluginInterface);

        gameData = new GameDataService(dataManager, pluginLog);
        penumbra = new PenumbraIpcService(pluginInterface, pluginLog);
        scanner = new ModScannerService(gameData, pluginLog);
        swapper = new ModSwapService(penumbra, gameData, pluginLog, configDir);
        preview = new AnimationPreviewService(objectTable, framework, penumbra, pluginLog);
        mainWindow = new MainWindow(config, gameData, penumbra, scanner, swapper, preview, textureProvider);

        windowSystem.AddWindow(mainWindow);

        var cmdInfo = new CommandInfo(OnCommand)
        {
            HelpMessage = "Open Swapperino. Subcommands: /swap gear, /swap emote, /swap history, /swap settings, /swap redraw",
        };
        commandManager.AddHandler(PrimaryCommand, cmdInfo);
        commandManager.AddHandler(AliasCommand, cmdInfo);

        pluginInterface.UiBuilder.Draw += DrawUI;
        pluginInterface.UiBuilder.OpenConfigUi += OpenSettingsUi;
        pluginInterface.UiBuilder.OpenMainUi += OpenMainUi;
    }

    private void OnCommand(string command, string args)
    {
        var arg = args.Trim().ToLowerInvariant();
        switch (arg)
        {
            case "gear":
            case "item":
            case "items":
                mainWindow.OpenTab(MainWindow.ActiveTab.Gear);
                break;
            case "emote":
            case "emotes":
            case "anim":
            case "anims":
                mainWindow.OpenTab(MainWindow.ActiveTab.Emotes);
                break;
            case "history":
            case "undo":
                mainWindow.OpenTab(MainWindow.ActiveTab.History);
                break;
            case "settings":
            case "config":
                mainWindow.OpenTab(MainWindow.ActiveTab.Settings);
                break;
            case "redraw":
                penumbra.RedrawSelf();
                break;
            default:
                mainWindow.IsOpen = !mainWindow.IsOpen;
                break;
        }
    }

    private void DrawUI() => windowSystem.Draw();

    private void OpenMainUi() => mainWindow.IsOpen = true;

    private void OpenSettingsUi() => mainWindow.OpenTab(MainWindow.ActiveTab.Settings);

    public void Dispose()
    {
        pluginInterface.UiBuilder.Draw -= DrawUI;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenSettingsUi;
        pluginInterface.UiBuilder.OpenMainUi -= OpenMainUi;

        commandManager.RemoveHandler(PrimaryCommand);
        commandManager.RemoveHandler(AliasCommand);

        preview.Dispose();
        windowSystem.RemoveAllWindows();
    }
}
