using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Plugin.Services;
using GcTurnins.Data;

namespace GcTurnins.Planning;

/// <summary>
/// Hands Artisan a list of crafts one at a time, materials first, waiting for each to finish before starting the next.
/// Artisan's IPC takes one recipe at a time, so this is what lets one button make the sub-materials and then the item.
/// If a craft makes fewer than asked (Artisan stops quietly when a material is missing), it says so in chat and stops
/// the rest, since what follows would need it.
/// </summary>
public static class CraftQueue
{
    private enum Phase { Idle, Starting, Running }

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

    private static readonly Queue<(RecipeInfo Recipe, int Crafts)> queue = new();
    private static Phase phase = Phase.Idle;
    private static DateTime phaseSince;
    private static DateTime idleSince;
    private static string current = "";
    private static uint currentItem;
    private static int countBefore;
    private static int expected;

    public static bool IsRunning => phase != Phase.Idle || queue.Count > 0;

    /// <summary>What's being crafted now and how many crafts are left after it, for the window.</summary>
    public static string Status { get; private set; } = "";

    public static void Start(IEnumerable<(RecipeInfo Recipe, int Crafts)> crafts)
    {
        Stop();
        foreach (var c in crafts.Where(c => c.Crafts > 0)) queue.Enqueue(c);
    }

    public static void Stop()
    {
        queue.Clear();
        phase = Phase.Idle;
        Status = "";
    }

    private static unsafe int BagCount(uint itemId)
    {
        var im = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
        return im == null ? 0 : im->GetInventoryItemCount(itemId, false, false, true) + im->GetInventoryItemCount(itemId, true, false, true); // crafted gear can land in the armoury
    }

    private static void Failed()
    {
        var rest = queue.Count;
        Stop();
        Plugin.Chat.PrintError($"[GC Turn-ins] Artisan didn't craft {current}. That usually means a material is missing from your bags "
            + "(Artisan's own log says which)." + (rest > 0 ? $" Stopped the {rest} crafts after it." : ""));
    }

    internal static void OnUpdate(IFramework framework)
    {
        if (!IsRunning) return;
        var now = DateTime.UtcNow;
        var busy = Handoff.ArtisanBusy;

        switch (phase)
        {
            case Phase.Idle:
                if (busy) return; // wait for anything Artisan is already doing
                var (recipe, crafts) = queue.Dequeue();
                if (!Handoff.Craft(recipe, crafts))
                {
                    Stop();
                    return;
                }
                current = $"{GameData.ItemName(recipe.ItemId)} x{crafts}";
                currentItem = recipe.ItemId;
                countBefore = BagCount(recipe.ItemId);
                expected = crafts * recipe.Yield;
                Status = $"Crafting {current}" + (queue.Count > 0 ? $", then {queue.Count} more" : "");
                phase = Phase.Starting;
                phaseSince = now;
                break;

            case Phase.Starting:
                // Artisan takes a moment to open the recipe and switch jobs before it reports busy.
                if (busy)
                {
                    phase = Phase.Running;
                    idleSince = DateTime.MaxValue;
                }
                else if (now - phaseSince > StartTimeout)
                {
                    Failed();
                    return;
                }
                break;

            case Phase.Running:
                // Artisan can look idle for a moment between crafts, so wait for it to stay idle.
                if (busy)
                {
                    idleSince = DateTime.MaxValue;
                    return;
                }
                if (idleSince == DateTime.MaxValue) idleSince = now;
                if (now - idleSince < SettleTime) return;
                phase = Phase.Idle;
                var made = BagCount(currentItem) - countBefore;
                if (made < expected)
                {
                    if (made > 0)
                    {
                        var rest = queue.Count;
                        Stop();
                        Plugin.Chat.PrintError($"[GC Turn-ins] Artisan only made {made} of {expected} {GameData.ItemName(currentItem)} "
                            + "(out of materials, or a failed synth)." + (rest > 0 ? $" Stopped the {rest} crafts after it." : ""));
                        return;
                    }
                    // Artisan gives up quietly when a material is missing, before it even switches job. Everything
                    // after this in the queue would fail the same way, so stop here and say so.
                    Failed();
                    return;
                }
                if (queue.Count == 0) Status = "";
                break;
        }
    }
}
