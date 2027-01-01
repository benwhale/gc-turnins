using System;
using System.Collections.Generic;
using System.Linq;
using GcTurnins.Data;

namespace GcTurnins.Planning;

public enum Verdict { Have, Craft, Gather, Buy, Unknown, Skipped }

public enum StepKind { Use, Buy, Gather, Craft }

/// <summary>One thing to do to get an item: use some you hold, buy, gather or craft it.</summary>
/// <param name="Cost">For a Buy step: the gil this adds to the shopping list. Listings are bought whole, so it can be 0
/// when an earlier purchase's stack already covers it.</param>
/// <param name="Hq">For a Buy step: bought from HQ listings.</param>
/// <param name="Depth">0 for the mission's item, 1 for its materials, 2 for their materials, and so on. A Craft step
/// comes just before the steps for its materials.</param>
public sealed record Step(StepKind Kind, uint ItemId, int Quantity, int? Cost = null, RecipeInfo? Recipe = null, bool Hq = false, int Depth = 0);

public sealed class MissionPlan
{
    public required Mission Mission { get; init; }
    public int Held { get; init; }
    public int HeldHq { get; init; }
    public int Needed { get; init; }

    public RecipeInfo? Recipe { get; init; }
    public int JobLevel { get; init; }

    /// <summary>Gil to buy the finished items, or null if not enough are listed (or it can't be traded).</summary>
    public int? BuyCost { get; init; }

    /// <summary>Wanted HQ but not enough HQ is listed, so <see cref="BuyCost"/> is for NQ.</summary>
    public bool BuyIsNq { get; init; }

    /// <summary>Gil for the materials you'd need to buy to craft it, or null if you can't craft it or a price is missing.</summary>
    public int? CraftCost { get; init; }

    /// <summary>How many intermediate crafts (sub-materials you'd make yourself) the craft route includes.</summary>
    public int SubCrafts { get; init; }

    public bool CanCraft { get; init; }
    public bool CanGather { get; init; }

    public Verdict Verdict { get; init; }
    public string Why { get; init; } = "";

    /// <summary>For an unticked mission: what it would add if you ticked it (planned after the ticked ones).</summary>
    public MissionPlan? IfTicked { get; init; }

    /// <summary>The steps for the chosen route, materials included.</summary>
    public List<Step> Steps { get; init; } = new();

    /// <summary>What the chosen route adds to the shopping list, in gil.</summary>
    public int? Cost => Verdict switch
    {
        Verdict.Have or Verdict.Gather => 0,
        Verdict.Buy => BuyCost,
        Verdict.Craft => CraftCost,
        _ => null,
    };
}

/// <param name="Quantity">How many the missions need.</param>
/// <param name="Purchase">Buying that many as whole listings, or null if not enough are listed.</param>
/// <param name="Hq">Every listing in the purchase is HQ.</param>
/// <param name="Live">Priced from listings you opened at the market board in game, not Universalis.</param>
public sealed record ShoppingLine(uint ItemId, int Quantity, Purchase? Purchase, bool Hq, bool YouCanGather, bool Live, DateTime PricedUtc);

public sealed record GatherLine(uint ItemId, int Quantity, GatherKind Kind);

/// <param name="ForMission">This is a mission's item, not a material for one.</param>
public sealed record CraftLine(RecipeInfo Recipe, int Crafts, bool ForMission);

public sealed class Plan
{
    public List<MissionPlan> Missions { get; } = new();
    public List<ShoppingLine> Shopping { get; } = new();
    public List<GatherLine> Gathering { get; } = new();

    /// <summary>Everything to craft, materials first.</summary>
    public List<CraftLine> Crafting { get; } = new();

    /// <summary>
    /// Items the plan uses that aren't in your bags: they're with a retainer or in the saddlebag, and crafting and
    /// handing in only take from your bags, so take these out first.
    /// </summary>
    public List<StorageLine> FromStorage { get; } = new();

    public int ShoppingTotal => Shopping.Sum(s => s.Purchase?.Cost ?? 0);
}

/// <param name="Where">Who holds them, such as "Retainer A (2), saddlebag (1)".</param>
public sealed record StorageLine(uint ItemId, int Quantity, string Where);

/// <summary>
/// Works out the cheapest way to fill each mission. Missions are planned in order against one shared pool of
/// what you hold, so two missions never count the same items. Purchases are priced against everything already on
/// the shopping list, so a stack bought for one mission covers the next for free, and the missions' costs add up
/// to the shopping list's total.
/// </summary>
public sealed class Planner
{
    private const int MaxDepth = 4;

    private readonly Configuration config;
    private readonly CharacterData ch;
    private readonly Func<uint, Price?> livePrice;

    /// <summary>Listings read once per item for this plan, so a price arriving mid-plan can't make parts disagree.</summary>
    private readonly Dictionary<uint, Price?> prices = new();

    /// <summary>What you hold and haven't planned to use yet.</summary>
    private Dictionary<uint, int> pool = new();

    /// <summary>Of <see cref="pool"/>, the spare output of planned crafts (used before what you hold).</summary>
    private Dictionary<uint, int> spare = new();

    /// <summary>What you held when planning started (bags, armoury, and storage when counted).</summary>
    private readonly Dictionary<uint, int> heldAtStart = new();

    /// <summary>How many of each item the shopping list buys so far.</summary>
    private Dictionary<uint, int> demand = new();

    /// <summary>
    /// Whether each item on the shopping list is bought HQ. One purchase per item: mission items wanted HQ are set
    /// up front (and bought HQ for any mission that uses them as a material too); anything else is set by its first use.
    /// </summary>
    private Dictionary<uint, bool> buyHq = new();

    public Planner(Configuration config, CharacterData ch, Func<uint, Price?> price)
    {
        this.config = config;
        this.ch = ch;
        livePrice = price;
    }

    private Price? price(uint itemId)
    {
        if (!prices.TryGetValue(itemId, out var p)) prices[itemId] = p = livePrice(itemId);
        return p;
    }

    /// <summary>
    /// Every item whose listings the plan could use: the missions' items and everything that goes into them,
    /// leaving out what can't be sold on the market board. The second set is the items worth asking HQ listings for.
    /// </summary>
    public static (HashSet<uint> All, HashSet<uint> Hq) ItemsToPrice(IEnumerable<Mission> missions, bool preferHq)
    {
        var shallowest = new Dictionary<uint, int>();
        void Walk(uint itemId, int depth)
        {
            // Walk again when reached nearer the top, so its own materials get priced too.
            if (shallowest.TryGetValue(itemId, out var seen) && seen <= depth) return;
            shallowest[itemId] = depth;
            if (depth >= MaxDepth) return;
            foreach (var r in GameData.RecipesFor(itemId))
                foreach (var (ing, _) in r.Ingredients)
                    Walk(ing, depth + 1);
        }
        var list = missions.ToList();
        foreach (var m in list) Walk(m.ItemId, 0);

        var all = shallowest.Keys.Where(GameData.IsMarketable).ToHashSet();
        var hq = list.Where(m => WantsHq(m, preferHq) && GameData.IsMarketable(m.ItemId)).Select(m => m.ItemId).ToHashSet();
        return (all, hq);
    }

    public Plan Build(IEnumerable<Mission> missions)
    {
        var plan = new Plan();
        var list = missions.OrderBy(m => m.ClassJobId).ToList();
        // A mission item wanted HQ is bought HQ even if an earlier mission also needs it as a material.
        foreach (var m in list.Where(m => !m.Excluded && WantsHq(m, config.PreferHq)))
            buyHq[m.ItemId] = true;
        var plans = new Dictionary<Mission, MissionPlan>();
        foreach (var m in list.Where(m => !m.Excluded))
            plans[m] = PlanMission(m);
        // Unticked ones are priced as if added on top of the ticked ones, then undone, so you can see what each
        // would cost before choosing it.
        foreach (var m in list.Where(m => m.Done))
            plans[m] = Skipped(m, null);
        foreach (var m in list.Where(m => m.Skipped && !m.Done))
        {
            var saved = Save();
            if (WantsHq(m, config.PreferHq)) buyHq[m.ItemId] = true;
            var trial = PlanMission(m);
            Restore(saved);
            plans[m] = Skipped(m, trial);
        }
        foreach (var m in list) plan.Missions.Add(plans[m]);

        // One purchase per item for everything the missions need.
        foreach (var (id, qty) in demand.Where(d => d.Value > 0))
        {
            var listings = price(id);
            var p = listings?.Buy(qty, buyHq.GetValueOrDefault(id));
            var allHq = p != null && p.Listings.Count > 0 && p.Listings.All(l => l.Hq);
            // A vendor buy needs no check at the board: its price is fixed.
            var fromVendor = p != null && p.Listings.Count > 0 && p.Listings.All(l => l.World == Price.VendorWorld);
            plan.Shopping.Add(new ShoppingLine(id, qty, p, allHq, YouCanGather(id), listings?.Live == true || fromVendor, listings?.FetchedUtc ?? default));
        }
        // By name, so rows stay put while prices come in (sorting by cost made them jump around).
        plan.Shopping.Sort((a, b) =>
        {
            var c = string.Compare(GameData.ItemName(a.ItemId), GameData.ItemName(b.ItemId), StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : a.ItemId.CompareTo(b.ItemId);
        });

        var gather = new Dictionary<uint, int>();
        var crafts = new List<CraftLine>();
        foreach (var p in plan.Missions)
        {
            foreach (var s in p.Steps)
            {
                if (s.Kind == StepKind.Gather)
                    gather[s.ItemId] = gather.GetValueOrDefault(s.ItemId) + s.Quantity;
                else if (s.Kind == StepKind.Craft)
                {
                    var forMission = s.ItemId == p.Mission.ItemId;
                    var i = crafts.FindIndex(c => c.Recipe.RecipeId == s.Recipe!.RecipeId && c.ForMission == forMission);
                    if (i >= 0) crafts[i] = crafts[i] with { Crafts = crafts[i].Crafts + s.Quantity };
                    else crafts.Add(new CraftLine(s.Recipe!, s.Quantity, forMission));
                }
            }
        }
        // What the plan uses from your holdings beyond what's in your bags (and armoury) has to come out of storage.
        if (config.CountRetainers && ch != null)
        {
            // Taken from what you hold = held at the start minus what's left (less spare craft output, which you'll make).
            foreach (var (id, start) in heldAtStart.OrderBy(u => GameData.ItemName(u.Key)))
            {
                if (!pool.TryGetValue(id, out var left)) continue; // only looked at in a trial that was undone
                var taken = start - (left - spare.GetValueOrDefault(id));
                var (nq, hq) = Holdings.Count(id, ch, false);
                var short_ = taken - nq - hq;
                if (short_ > 0) plan.FromStorage.Add(new StorageLine(id, short_, WhereStored(id)));
            }
        }

        foreach (var (id, qty) in gather.OrderBy(g => GameData.GatherKindOf(g.Key)))
            plan.Gathering.Add(new GatherLine(id, qty, GameData.GatherKindOf(id)));
        // Each craft after the crafts that make its materials, materials before mission items where either works.
        plan.Crafting.AddRange(MaterialsFirst(crafts.Where(c => !c.ForMission).Concat(crafts.Where(c => c.ForMission)).ToList()));
        return plan;
    }

    private string WhereStored(uint itemId)
    {
        var parts = new List<string>();
        foreach (var (rid, items) in ch!.Retainers)
        {
            var n = items.GetValueOrDefault(itemId) + items.GetValueOrDefault(itemId + Holdings.HqOffset);
            if (n > 0) parts.Add($"{ch.RetainerNames.GetValueOrDefault(rid, "a retainer")} ({n})");
        }
        var bag = ch.Saddlebag.GetValueOrDefault(itemId) + ch.Saddlebag.GetValueOrDefault(itemId + Holdings.HqOffset);
        if (bag > 0) parts.Add($"saddlebag ({bag})");
        return string.Join(", ", parts);
    }

    private static bool WantsHq(Mission m, bool preferHq) => preferHq && !m.IsProvisioning && GameData.CanBeHq(m.ItemId);

    private MissionPlan Skipped(Mission m, MissionPlan? ifTicked)
    {
        var (nq, hq) = Holdings.Count(m.ItemId, ch, config.CountRetainers);
        return new MissionPlan
        {
            Mission = m, Held = nq + hq, HeldHq = hq, Needed = Math.Max(0, m.Quantity - nq - hq),
            JobLevel = GameData.JobLevel(m.ClassJobId), Verdict = Verdict.Skipped, Why = m.Done ? "Handed in." : "Unticked: not in the plan.",
            IfTicked = ifTicked,
        };
    }

    /// <summary>A mission's crafts in the order to make them: materials first.</summary>
    public static List<(RecipeInfo Recipe, int Crafts)> CraftOrder(MissionPlan p) =>
        MaterialsFirst(p.Steps.Where(s => s.Kind == StepKind.Craft)
                .Select(s => new CraftLine(s.Recipe!, s.Quantity, s.ItemId == p.Mission.ItemId)).ToList())
            .Select(c => (c.Recipe, c.Crafts)).ToList();

    /// <summary>Orders crafts so none comes before a craft that makes one of its materials, otherwise keeping their order.</summary>
    private static List<CraftLine> MaterialsFirst(List<CraftLine> lines)
    {
        var result = new List<CraftLine>();
        var left = new List<CraftLine>(lines);
        while (left.Count > 0)
        {
            var made = left.Select(l => l.Recipe.ItemId).ToHashSet();
            var ready = left.FirstOrDefault(l => l.Recipe.Ingredients.All(i => !made.Contains(i.ItemId) || i.ItemId == l.Recipe.ItemId))
                        ?? left[0]; // a loop can't happen with real recipes, but never spin
            result.Add(ready);
            left.Remove(ready);
        }
        return result;
    }

    private sealed record State(Dictionary<uint, int> Pool, Dictionary<uint, int> Spare, Dictionary<uint, int> Demand, Dictionary<uint, bool> BuyHq);

    private State Save() => new(new(pool), new(spare), new(demand), new(buyHq));

    private void Restore(State saved)
    {
        pool = saved.Pool;
        spare = saved.Spare;
        demand = saved.Demand;
        buyHq = saved.BuyHq;
    }

    private int Available(uint itemId)
    {
        if (!pool.TryGetValue(itemId, out var n))
        {
            var (nq, hq) = Holdings.Count(itemId, ch, config.CountRetainers);
            pool[itemId] = n = nq + hq;
            heldAtStart[itemId] = n;
        }
        return n;
    }

    /// <summary>Takes up to <paramref name="quantity"/> from what you hold, and returns how many it took.</summary>
    private int Take(uint itemId, int quantity)
    {
        var available = Available(itemId);
        var use = Math.Min(available, quantity);
        pool[itemId] = available - use;
        spare[itemId] = Math.Max(0, spare.GetValueOrDefault(itemId) - use);
        return use;
    }

    private void Return(uint itemId, int quantity)
    {
        if (quantity <= 0) return;
        pool[itemId] = Available(itemId) + quantity;
        spare[itemId] = spare.GetValueOrDefault(itemId) + quantity;
    }

    private bool YouCanGather(uint itemId)
    {
        var kind = GameData.GatherKindOf(itemId);
        return kind != GatherKind.None && GameData.JobLevel(GameData.GathererJob(kind)) > 0;
    }

    /// <summary>
    /// What buying <paramref name="quantity"/> more adds to the shopping list, given what it already buys.
    /// Null if not enough is listed or it can't be bought. <paramref name="usedHq"/> is false when HQ was wanted
    /// but there isn't enough HQ listed.
    /// </summary>
    private int? Quote(uint itemId, int quantity, bool hq, out bool usedHq)
    {
        usedHq = false;
        if (price(itemId) is not { } p || (!GameData.IsMarketable(itemId) && p.VendorEach == null)) return null;
        hq = buyHq.TryGetValue(itemId, out var set) ? set : hq;
        var before = demand.GetValueOrDefault(itemId);
        var now = p.Buy(before, hq);
        var after = p.Buy(before + quantity, hq);
        if (now == null || after == null) return null;
        usedHq = hq && after.Listings.All(l => l.Hq);
        // Switching from HQ to NQ listings as the amount grows can make a bigger purchase cheaper.
        return Math.Max(0, after.Cost - now.Cost);
    }

    private void AddBuy(List<Step> steps, uint itemId, int quantity, bool hq, int cost, int depth = 0)
    {
        hq = buyHq.TryGetValue(itemId, out var set) ? set : hq;
        buyHq[itemId] = hq;
        demand[itemId] = demand.GetValueOrDefault(itemId) + quantity;
        steps.Add(new Step(StepKind.Buy, itemId, quantity, cost, Hq: hq, Depth: depth));
    }

    private MissionPlan PlanMission(Mission m)
    {
        var (nq, hq) = Holdings.Count(m.ItemId, ch, config.CountRetainers);
        var use = Take(m.ItemId, m.Quantity);
        var needed = m.Quantity - use;
        var jobLevel = GameData.JobLevel(m.ClassJobId);

        var steps = new List<Step>();
        if (use > 0) steps.Add(new Step(StepKind.Use, m.ItemId, use));

        if (needed <= 0)
            return new MissionPlan
            {
                Mission = m, Held = nq + hq, HeldHq = hq, Needed = 0, JobLevel = jobLevel,
                Verdict = Verdict.Have, Why = "You have enough.", Steps = steps,
            };

        var wantsHq = WantsHq(m, config.PreferHq);
        var buyCost = Quote(m.ItemId, needed, wantsHq, out var usedHq);
        var buyIsNq = wantsHq && buyCost != null && !usedHq;

        if (m.IsProvisioning)
        {
            var canGather = jobLevel > 0 && GameData.GatherKindOf(m.ItemId) != GatherKind.None;
            Verdict verdict;
            string why;
            if (buyCost != null && (buyCost <= config.CheapBuyThreshold || !canGather))
            {
                verdict = Verdict.Buy;
                why = canGather ? $"Cheap: {buyCost:N0} gil, under your {config.CheapBuyThreshold:N0} limit." : "You can't gather it.";
                AddBuy(steps, m.ItemId, needed, wantsHq, buyCost.Value);
            }
            else if (canGather)
            {
                verdict = Verdict.Gather;
                why = buyCost == null ? "Not enough is listed." : $"Buying would cost {buyCost:N0} gil.";
                steps.Add(new Step(StepKind.Gather, m.ItemId, needed));
            }
            else
            {
                verdict = Verdict.Unknown;
                why = "You can't gather it and not enough is listed.";
            }
            return new MissionPlan
            {
                Mission = m, Held = nq + hq, HeldHq = hq, Needed = needed, JobLevel = jobLevel,
                BuyCost = buyCost, CanGather = canGather, Verdict = verdict, Why = why, Steps = steps,
            };
        }

        // Supply: craft it with the mission's class, or buy it. Try crafting on a copy, keep it only if chosen.
        var recipe = GameData.RecipeFor(m.ItemId, m.ClassJobId);
        var canCraft = recipe != null && jobLevel >= recipe.Level;
        int? craftCost = null;
        List<Step>? craftSteps = null;
        State? afterCraft = null;
        if (canCraft)
        {
            var saved = Save();
            var crafts = (int)Math.Ceiling(needed / (double)recipe!.Yield);
            craftSteps = new List<Step> { new(StepKind.Craft, m.ItemId, crafts, Recipe: recipe) };
            craftCost = CostOfIngredients(recipe, crafts, 1, craftSteps);
            Return(m.ItemId, crafts * recipe.Yield - needed);
            afterCraft = Save();
            Restore(saved);
        }

        var subCrafts = craftSteps?.Count(s => s.Kind == StepKind.Craft && s.ItemId != m.ItemId) ?? 0;
        Verdict v2;
        string why2;
        if (canCraft && craftCost != null && (buyCost == null || craftCost <= buyCost))
        {
            v2 = Verdict.Craft;
            why2 = buyCost == null ? "Not enough is listed to buy it." : craftCost == 0 ? "You have the materials." : $"Materials cost {craftCost:N0}, buying it costs {buyCost:N0}.";
            if (subCrafts > 0) why2 += $" Includes making {subCrafts} of the materials yourself.";
            steps.AddRange(craftSteps!);
            Restore(afterCraft!);
        }
        else if (buyCost != null)
        {
            v2 = Verdict.Buy;
            why2 = !canCraft
                ? recipe == null ? "There's no recipe for it." : $"You need {GameData.JobAbbreviation(m.ClassJobId)} level {recipe.Level} to craft it."
                : craftCost == null ? "Some materials aren't listed in enough numbers; buying is the sure option." : $"Cheaper than the materials ({craftCost:N0}).";
            if (buyIsNq) why2 += " Not enough HQ is listed, so this is the NQ price.";
            AddBuy(steps, m.ItemId, needed, wantsHq, buyCost.Value);
        }
        else
        {
            v2 = Verdict.Unknown;
            why2 = canCraft ? "Some materials aren't listed in enough numbers, and nor is the item." : "You can't craft it and not enough is listed.";
        }

        return new MissionPlan
        {
            Mission = m, Held = nq + hq, HeldHq = hq, Needed = needed, JobLevel = jobLevel, Recipe = recipe,
            BuyCost = buyCost, BuyIsNq = buyIsNq, CraftCost = craftCost, SubCrafts = subCrafts, CanCraft = canCraft,
            Verdict = v2, Why = why2, Steps = steps,
        };
    }

    /// <summary>Gil to buy what's missing for <paramref name="crafts"/> crafts, adding steps. Null if a price is unknown.</summary>
    private int? CostOfIngredients(RecipeInfo recipe, int crafts, int depth, List<Step> steps)
    {
        int? total = 0;
        foreach (var (itemId, amount) in recipe.Ingredients)
        {
            var cost = CostToGet(itemId, amount * crafts, depth, steps);
            total = total == null || cost == null ? null : total + cost;
        }
        return total;
    }

    /// <summary>Uses what you hold, then the cheapest of buying, crafting (with your crafters) or gathering.</summary>
    private int? CostToGet(uint itemId, int quantity, int depth, List<Step> steps)
    {
        var use = Take(itemId, quantity);
        if (use > 0) steps.Add(new Step(StepKind.Use, itemId, use, Depth: depth));
        var missing = quantity - use;
        if (missing <= 0) return 0;

        var buyCost = Quote(itemId, missing, false, out _);

        // Try crafting it on a copy, and keep that only if it's cheaper.
        var recipe = depth < MaxDepth && !GameData.IsCrystal(itemId) ? GameData.RecipeYouCanMake(itemId) : null;
        if (recipe != null)
        {
            var saved = Save();
            var subSteps = new List<Step>();
            var crafts = (int)Math.Ceiling(missing / (double)recipe.Yield);
            var craftCost = CostOfIngredients(recipe, crafts, depth + 1, subSteps);
            if (craftCost != null && (buyCost == null || craftCost < buyCost))
            {
                steps.Add(new Step(StepKind.Craft, itemId, crafts, Recipe: recipe, Depth: depth));
                steps.AddRange(subSteps);
                Return(itemId, crafts * recipe.Yield - missing);
                return craftCost;
            }
            Restore(saved);
        }

        if (buyCost != null)
        {
            AddBuy(steps, itemId, missing, false, buyCost.Value, depth);
            return buyCost;
        }
        if (YouCanGather(itemId) || GameData.IsCrystal(itemId))
        {
            steps.Add(new Step(StepKind.Gather, itemId, missing, Depth: depth));
            return 0;
        }
        return null;
    }
}
