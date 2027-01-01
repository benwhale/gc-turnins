using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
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

    public static Result Resolve(IEnumerable<(RecipeInfo Recipe, int Crafts)> targets)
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
    public static void Start(IEnumerable<(RecipeInfo Recipe, int Crafts)> targets)
    {
        var r = Resolve(targets);
        if (r.Crafts.Count == 0) return;
        var list = string.Join(", ", r.Crafts.Select(c => $"{GameData.ItemName(c.Recipe.ItemId)} x{c.Crafts}"));
        Plugin.Chat.Print($"[GC Turn-ins] Asking Artisan to craft, in order: {list}.");
        if (r.Missing.Count > 0)
            Plugin.Chat.PrintError("[GC Turn-ins] Missing (buy or gather these, or Artisan will stop): "
                + string.Join(", ", r.Missing.Select(m => $"{GameData.ItemName(m.Key)} x{m.Value}")) + ".");
        CraftQueue.Start(r.Crafts);
    }
}
