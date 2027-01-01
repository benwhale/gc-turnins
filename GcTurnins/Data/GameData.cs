using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace GcTurnins.Data;

/// <summary>A recipe, reduced to what the planner needs.</summary>
public sealed record RecipeInfo(uint RecipeId, uint ItemId, uint ClassJobId, int Level, int Yield, (uint ItemId, int Amount)[] Ingredients);

public enum GatherKind { None, Mining, Botany, Fishing }

/// <summary>Cached lookups into the game's sheets. Built on first use.</summary>
public static class GameData
{
    private static Dictionary<uint, List<RecipeInfo>>? recipesByItem;
    private static Dictionary<uint, GatherKind>? gatherable;

    public static string ItemName(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item) ? item.Name.ToString() : $"Item #{itemId}";

    public static string JobName(uint classJobId) =>
        Plugin.DataManager.GetExcelSheet<ClassJob>().TryGetRow(classJobId, out var job) ? job.Abbreviation.ToString() : $"job {classJobId}";

    public static uint ItemIcon(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item) ? (uint)item.Icon : 0;

    public static bool CanBeHq(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && item.CanBeHq;

    /// <summary>Untradable items can't be bought on the market board.</summary>
    public static bool IsTradable(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && !item.IsUntradable;

    /// <summary>Can be sold on the market board: tradable and in a market board category.</summary>
    public static bool IsMarketable(uint itemId) =>
        Plugin.DataManager.GetExcelSheet<Item>().TryGetRow(itemId, out var item) && !item.IsUntradable && item.ItemSearchCategory.RowId != 0;

    /// <summary>Crystals, shards and clusters: item ids 2 to 19.</summary>
    public static bool IsCrystal(uint itemId) => itemId is >= 2 and <= 19;

    public static string JobAbbreviation(uint classJobId) =>
        Plugin.DataManager.GetExcelSheet<ClassJob>().TryGetRow(classJobId, out var cj) ? cj.Abbreviation.ToString() : "?";

    /// <summary>Your level in a class, or 0 if you haven't unlocked it.</summary>
    public static unsafe int JobLevel(uint classJobId)
    {
        var ps = PlayerState.Instance();
        if (ps == null || !Plugin.DataManager.GetExcelSheet<ClassJob>().TryGetRow(classJobId, out var cj)) return 0;
        var index = cj.ExpArrayIndex;
        return index >= 0 && index < ps->ClassJobLevels.Length ? ps->ClassJobLevels[index] : 0;
    }

    public static IReadOnlyList<RecipeInfo> RecipesFor(uint itemId) =>
        (recipesByItem ??= BuildRecipes()).TryGetValue(itemId, out var list) ? list : [];

    /// <summary>The recipe a supply mission's class uses for this item, if there is one.</summary>
    public static RecipeInfo? RecipeFor(uint itemId, uint classJobId) =>
        RecipesFor(itemId).FirstOrDefault(r => r.ClassJobId == classJobId);

    /// <summary>The recipe for an item that one of your crafters can make, lowest level first.</summary>
    public static RecipeInfo? RecipeYouCanMake(uint itemId) =>
        RecipesFor(itemId).Where(r => JobLevel(r.ClassJobId) >= r.Level).OrderBy(r => r.Level).FirstOrDefault();

    private static Dictionary<uint, int>? vendorPrices;

    /// <summary>
    /// Gil each if an NPC shop sells it (any gil shop: city vendors, the housing wards' material suppliers and
    /// merchants), else null. Vendors never run out, so this is a flat price for any amount.
    /// </summary>
    public static int? VendorPrice(uint itemId) =>
        (vendorPrices ??= BuildVendorPrices()).TryGetValue(itemId, out var p) ? p : null;

    private static Dictionary<uint, int> BuildVendorPrices()
    {
        var result = new Dictionary<uint, int>();
        var items = Plugin.DataManager.GetExcelSheet<Item>();
        var shops = Plugin.DataManager.GetExcelSheet<GilShop>();
        foreach (var shop in Plugin.DataManager.GetSubrowExcelSheet<GilShopItem>())
            foreach (var row in shop)
            {
                // Leave out seasonal shops and stock locked behind a quest or achievement: you may not have them.
                if (shops.TryGetRow(row.RowId, out var gs) && (gs.FestivalId != 0 || gs.Quest.RowId != 0)) continue;
                if (row.AchievementRequired.RowId != 0 || row.QuestRequired.Any(q => q.RowId != 0)) continue;
                var id = row.Item.RowId;
                if (id == 0 || result.ContainsKey(id) || !items.TryGetRow(id, out var item) || item.PriceMid == 0) continue;
                result[id] = (int)item.PriceMid;
            }
        return result;
    }

    public static GatherKind GatherKindOf(uint itemId) =>
        (gatherable ??= BuildGatherable()).GetValueOrDefault(itemId);

    public static uint GathererJob(GatherKind kind) => kind switch
    {
        GatherKind.Mining => 16,
        GatherKind.Botany => 17,
        GatherKind.Fishing => 18,
        _ => 0,
    };

    private static Dictionary<uint, List<RecipeInfo>> BuildRecipes()
    {
        var result = new Dictionary<uint, List<RecipeInfo>>();
        foreach (var r in Plugin.DataManager.GetExcelSheet<Recipe>())
        {
            var itemId = r.ItemResult.RowId;
            if (itemId == 0) continue;
            var ingredients = new List<(uint, int)>();
            for (var i = 0; i < r.Ingredient.Count; i++)
            {
                var id = r.Ingredient[i].RowId;
                var amount = r.AmountIngredient[i];
                if (id != 0 && amount > 0) ingredients.Add((id, amount));
            }
            var level = r.RecipeLevelTable.IsValid ? r.RecipeLevelTable.Value.ClassJobLevel : 0;
            var info = new RecipeInfo(r.RowId, itemId, r.CraftType.RowId + 8, level, Math.Max(1, (int)r.AmountResult), ingredients.ToArray());
            if (!result.TryGetValue(itemId, out var list)) result[itemId] = list = new List<RecipeInfo>();
            list.Add(info);
        }
        return result;
    }

    private static Dictionary<uint, GatherKind> BuildGatherable()
    {
        var result = new Dictionary<uint, GatherKind>();
        var points = Plugin.DataManager.GetExcelSheet<GatheringPointBase>();
        var kindOfGatheringItem = new Dictionary<uint, GatherKind>();
        foreach (var p in points)
        {
            // GatheringType 0/1 are mining and quarrying, 2/3 logging and harvesting.
            var kind = p.GatheringType.RowId <= 1 ? GatherKind.Mining : p.GatheringType.RowId <= 3 ? GatherKind.Botany : GatherKind.None;
            if (kind == GatherKind.None) continue;
            foreach (var gi in p.Item)
                if (gi.RowId != 0) kindOfGatheringItem.TryAdd(gi.RowId, kind);
        }
        foreach (var gi in Plugin.DataManager.GetExcelSheet<GatheringItem>())
        {
            var itemId = gi.Item.RowId;
            if (itemId == 0) continue;
            result.TryAdd(itemId, kindOfGatheringItem.GetValueOrDefault(gi.RowId, GatherKind.Mining));
        }
        foreach (var f in Plugin.DataManager.GetExcelSheet<FishParameter>())
            if (f.Item.RowId != 0) result.TryAdd(f.Item.RowId, GatherKind.Fishing);
        foreach (var s in Plugin.DataManager.GetExcelSheet<SpearfishingItem>())
            if (s.Item.RowId != 0) result.TryAdd(s.Item.RowId, GatherKind.Fishing);
        return result;
    }
}
