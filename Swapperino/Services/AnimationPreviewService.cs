using System.Diagnostics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using Swapperino.Models;

namespace Swapperino.Services;

/// <summary>
/// Plays emotes and poses on the local player character for quick previewing,
/// automatically cycling /changepose to reach a specific pose index.
/// </summary>
public sealed unsafe class AnimationPreviewService : IDisposable
{
    private const double PoseStepSeconds = 0.45;
    private const int MaxPoseTries = 8;

    private readonly IObjectTable objectTable;
    private readonly IFramework framework;
    private readonly PenumbraIpcService penumbra;
    private readonly IPluginLog log;
    private readonly Stopwatch clock = Stopwatch.StartNew();

    private (PoseKind Kind, int Index, int Tries, double NextAt)? pendingPose;

    public AnimationPreviewService(
        IObjectTable objectTable,
        IFramework framework,
        PenumbraIpcService penumbra,
        IPluginLog log)
    {
        this.objectTable = objectTable;
        this.framework = framework;
        this.penumbra = penumbra;
        this.log = log;

        framework.Update += OnFrameworkUpdate;
    }

    /// <summary>
    /// Attempts to play the given emote or pose on the local character.
    /// Returns null on success, or a short user-facing message explaining what's needed.
    /// </summary>
    public string? Play(GameEmoteEntry entry)
    {
        pendingPose = null;

        var me = GetLocalCharacter();
        if (me == null)
            return "Log in with your character first.";

        var posture = GetPosture(me);

        if (!entry.IsPose)
        {
            if (string.IsNullOrWhiteSpace(entry.SlashCommand))
                return "This emote doesn't have a slash command.";
            if (!IsEmoteUnlocked(entry.RowId))
                return $"You haven't unlocked {entry.Name} yet.";
            if (posture != PoseKind.Standing)
                return $"Stand up to play {entry.Name}.";

            return TryRunCommand($"{entry.SlashCommand} motion");
        }

        if (entry.PoseKind != posture)
        {
            if (entry.PoseKind == PoseKind.Ground && posture == PoseKind.Standing)
            {
                var err = TryRunCommand("/groundsit motion");
                if (err != null) return err;
                if (entry.PoseIndex > 0)
                    pendingPose = (entry.PoseKind, entry.PoseIndex, 0, clock.Elapsed.TotalSeconds + 1.6);
                return null;
            }

            return entry.PoseKind switch
            {
                PoseKind.Standing => "Stand up to preview this pose.",
                PoseKind.Chair => "Sit on a chair to preview this pose.",
                PoseKind.Ground => "Sit on the ground to preview this pose.",
                PoseKind.Sleep => "Lie down in a bed to preview this pose.",
                _ => "Can't preview this pose right now.",
            };
        }

        // If already in the target pose, redraw so the game reloads the updated .pap
        if (GetCurrentPoseIndex(entry.PoseKind) == entry.PoseIndex)
        {
            penumbra.RedrawSelf();
            return null;
        }

        pendingPose = (entry.PoseKind, entry.PoseIndex, 0, clock.Elapsed.TotalSeconds);
        return null;
    }

    private void OnFrameworkUpdate(IFramework _)
    {
        if (pendingPose is not { } job)
            return;

        if (clock.Elapsed.TotalSeconds < job.NextAt)
            return;

        var me = GetLocalCharacter();
        if (me == null || GetPosture(me) != job.Kind || GetCurrentPoseIndex(job.Kind) == job.Index || job.Tries >= MaxPoseTries)
        {
            pendingPose = null;
            return;
        }

        var err = TryRunCommand("/changepose");
        if (err != null)
        {
            pendingPose = null;
            return;
        }

        pendingPose = (job.Kind, job.Index, job.Tries + 1, clock.Elapsed.TotalSeconds + PoseStepSeconds);
    }

    private Character* GetLocalCharacter()
        => objectTable.LocalPlayer is { Address: not 0 } lp ? (Character*)lp.Address : null;

    private static PoseKind GetPosture(Character* me) => me->EmoteController.GetPosture() switch
    {
        EmoteController.Posture.Normal => PoseKind.Standing,
        EmoteController.Posture.SittingInChair => PoseKind.Chair,
        EmoteController.Posture.SittingOnGround => PoseKind.Ground,
        EmoteController.Posture.Dozing => PoseKind.Sleep,
        _ => PoseKind.None,
    };

    private static int GetCurrentPoseIndex(PoseKind kind)
    {
        var state = PlayerState.Instance();
        if (state == null) return 0;

        return state->CurrentPose(kind switch
        {
            PoseKind.Chair => EmoteController.PoseType.Sit,
            PoseKind.Ground => EmoteController.PoseType.GroundSit,
            PoseKind.Sleep => EmoteController.PoseType.Doze,
            _ => EmoteController.PoseType.Idle,
        });
    }

    private static bool IsEmoteUnlocked(uint emoteRowId)
    {
        var state = UIState.Instance();
        return state == null || emoteRowId > ushort.MaxValue || state->IsEmoteUnlocked((ushort)emoteRowId);
    }

    private string? TryRunCommand(string command)
    {
        try
        {
            if (!command.StartsWith('/'))
                return "Invalid emote command.";

            var ui = UIModule.Instance();
            var shell = ui == null ? null : ui->GetRaptureShellModule();
            if (shell == null)
                return "The game isn't ready yet.";

            var text = Utf8String.FromString(command);
            try
            {
                shell->ExecuteCommandInner(text, ui);
                return null;
            }
            finally
            {
                text->Dtor(true);
            }
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Failed to run preview command {Command}.", command);
            return "Couldn't play that animation right now.";
        }
    }

    public void Dispose()
    {
        pendingPose = null;
        framework.Update -= OnFrameworkUpdate;
    }
}
