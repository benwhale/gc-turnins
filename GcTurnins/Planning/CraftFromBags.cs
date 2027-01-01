using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using GcTurnins.Data;

namespace GcTurnins.Planning;

/// <summary>
/// Works out, at the moment you press Craft, everything to make from what's in your bags now: any material you're
/// short of that one of your crafters can make is crafted first (and its materials before it), whatever the plan
/// said about buying it. What can't be made is listed as missing. Crafting only uses your bags and crystals, so
/// that's all this counts.
/// </summary>
public static unsafe class CraftFromBags
{
    private const int MaxDepth = 6;

    public sealed record Result(List<(RecipeInfo Recipe, int Crafts)> Crafts, Dictionary<uint, int> Missing);

    /// <param name="reserved">Items other ticked missions will hand in: crafting won't use these up.</param>
    public static Result Resolve(IEnumerable<(RecipeInfo Recipe, int Crafts)> targets, IReadOnlyDictionary<uint, int>? reserved = null)
    {
        var pool = new Dictionary<uint, int>();
        var order = new List<(RecipeInfo, int)>();
        var missing = new Dictionary<uint, int>();

        int Held(uint itemId)
        {
            if (!pool.TryGetValue(itemId, out var n))
            {
                var im = InventoryManager.Instance();
                n = im == null ? 0 : im->GetInventoryItemCount(itemId, false, false, false) + im->GetInventoryItemCount(itemId, true, false, false);
                n = Math.Max(0, n - (reserved?.GetValueOrDefault(itemId) ?? 0));
                pool[itemId] = n;
            }
            return n;
        }

        void Make(RecipeInfo recipe, int crafts, int depth)
        {
            foreach (var (itemId, amount) in recipe.Ingredients)
            {
                var need = amount * crafts;
                var held = Held(itemId);
                var use = Math.Min(held, need);
                pool[itemId] = held - use;
                var short_ = need - use;
                if (short_ <= 0) continue;

                var sub = depth < MaxDepth && !GameData.IsCrystal(itemId) ? GameData.RecipeYouCanMake(itemId) : null;
                if (sub == null)
                {
                    missing[itemId] = missing.GetValueOrDefault(itemId) + short_;
                    continue;
                }
                var subCrafts = (int)Math.Ceiling(short_ / (double)sub.Yield);
                Make(sub, subCrafts, depth + 1);
                pool[itemId] = Held(itemId) + subCrafts * sub.Yield - short_; // spare from a multi-yield craft
            }
            order.Add((recipe, crafts));
        }

        foreach (var (recipe, crafts) in targets.Where(t => t.Crafts > 0))
            Make(recipe, crafts, 0);
        return new Result(order, missing);
    }

    /// <summary>Resolves, tells you in chat what will be made and what's missing, and starts Artisan.</summary>
    /// <param name="ch">Pass null when retainers and saddlebag aren't counted.</param>
    public static void Start(IEnumerable<(RecipeInfo Recipe, int Crafts)> targets, Plan plan, CharacterData? ch)
    {
        var list_ = targets.ToList();
        var making = list_.Select(t => t.Recipe.ItemId).ToHashSet();
        // What each ticked mission will hand in from what you hold. A mission being crafted only keeps the copies the
        // plan already counted on (the crafts make the rest). Retainer and saddlebag copies are assumed to go first,
        // so only the part that has to come from your bags is held back.
        var taken = new Dictionary<uint, int>();
        foreach (var mp in plan.Missions)
        {
            if (mp.Verdict == Verdict.Skipped) continue;
            var id = mp.Mission.ItemId;
            var q = making.Contains(id) ? Math.Max(0, (int)mp.Mission.Quantity - mp.Needed) : (int)mp.Mission.Quantity;
            taken[id] = taken.GetValueOrDefault(id) + q;
        }
        var reserved = new Dictionary<uint, int>();
        foreach (var (id, q) in taken)
        {
            // Everywhere it counts (armoury, plus retainers and saddlebag when that's turned on) minus the bags.
            var (anq, ahq) = Holdings.Count(id, ch, true);
            var fromBags = Math.Max(0, q - (anq + ahq - BagCount(id)));
            if (fromBags > 0) reserved[id] = fromBags;
        }

        var r = Resolve(list_, reserved);
        if (r.Crafts.Count == 0) return;
        var noGearset = r.Crafts.Select(c => c.Recipe.ClassJobId).Distinct().Where(j => !HasGearset(j)).ToList();
        if (noGearset.Count > 0)
            Plugin.Chat.PrintError("[GC Turn-ins] Artisan switches job by equipping a saved gear set, and you have none for: "
                + string.Join(", ", noGearset.Select(GameData.JobName)) + ". Save one in the Gear Set list (Character > Gear Set), or switch yourself.");
        var list = string.Join(", ", r.Crafts.Select(c => $"{GameData.ItemName(c.Recipe.ItemId)} x{c.Crafts}"));
        Plugin.Chat.Print($"[GC Turn-ins] Asking Artisan to craft, in order: {list}.");
        if (r.Missing.Count > 0)
        {
            string Stored(uint id) => plan.FromStorage.Find(s => s.ItemId == id) is { Where: not "" } s ? $" (in {s.Where})" : "";
            Plugin.Chat.PrintError("[GC Turn-ins] Not in your bags (take out, buy or gather these, or Artisan will stop): "
                + string.Join(", ", r.Missing.Select(m => $"{GameData.ItemName(m.Key)} x{m.Value}{Stored(m.Key)}")) + ".");
        }
        CraftQueue.Start(r.Crafts);
    }

    private static int BagCount(uint itemId)
    {
        var im = InventoryManager.Instance();
        return im == null ? 0 : im->GetInventoryItemCount(itemId, false, false, false) + im->GetInventoryItemCount(itemId, true, false, false);
    }

    private static bool HasGearset(uint classJobId)
    {
        var gs = RaptureGearsetModule.Instance();
        if (gs == null) return true;
        foreach (ref var e in gs->Entries)
            if (gs->IsValidGearset(e.Id) && e.ClassJob == classJobId) return true;
        return false;
    }
}
