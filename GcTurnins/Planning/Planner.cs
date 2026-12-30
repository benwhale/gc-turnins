using System;
using System.Collections.Generic;
using System.Linq;
using GcTurnins.Data;

namespace GcTurnins.Planning;

public enum Verdict { Have, Craft, Gather, Buy, Unknown }

public enum StepKind { Use, Buy, Gather, Craft }

/// <summary>One thing to do to get an item: use some you hold, buy, gather or craft it.</summary>
/// <param name="Purchase">For a Buy step: the listings to buy (whole stacks), what you end up with and what it costs.</param>
public sealed record Step(StepKind Kind, uint ItemId, int Quantity, Purchase? Purchase = null, RecipeInfo? Recipe = null);

public sealed class MissionPlan
{
    public required Mission Mission { get; init; }
    public int Held { get; init; }
    public int HeldHq { get; init; }
    public int Needed { get; init; }

    public RecipeInfo? Recipe { get; init; }
    public int JobLevel { get; init; }

    /// <summary>Gil to buy the finished items, or null if there are none listed (or it can't be traded).</summary>
    public int? BuyCost { get; init; }

    /// <summary>Gil for the materials you'd need to buy to craft it, or null if you can't craft it or a price is missing.</summary>
    public int? CraftCost { get; init; }

    public bool CanCraft { get; init; }
    public bool CanGather { get; init; }

    public Verdict Verdict { get; init; }
    public string Why { get; init; } = "";

    /// <summary>The steps for the chosen route, materials included.</summary>
    public List<Step> Steps { get; init; } = new();

    /// <summary>What the chosen route costs in gil.</summary>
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
public sealed record ShoppingLine(uint ItemId, int Quantity, Purchase? Purchase, bool Hq, bool YouCanGather);

public sealed record GatherLine(uint ItemId, int Quantity, GatherKind Kind);

public sealed class Plan
{
    public List<MissionPlan> Missions { get; } = new();
    public List<ShoppingLine> Shopping { get; } = new();
    public List<GatherLine> Gathering { get; } = new();

    public int ShoppingTotal => Shopping.Sum(s => s.Purchase?.Cost ?? 0);
}

/// <summary>
/// Works out the cheapest way to fill each mission. Missions are planned in order against one shared pool of
/// what you hold, so two missions never count the same items, and the shopping list adds up.
/// </summary>
public sealed class Planner
{
    private const int MaxDepth = 4;

    private readonly Configuration config;
    private readonly CharacterData ch;
    private readonly Func<uint, Price?> price;
    private readonly Dictionary<uint, int> pool = new();

    public Planner(Configuration config, CharacterData ch, Func<uint, Price?> price)
    {
        this.config = config;
        this.ch = ch;
        this.price = price;
    }

    /// <summary>Every item whose price the plan could use: the missions' items and everything that goes into them.</summary>
    public static HashSet<uint> ItemsToPrice(IEnumerable<Mission> missions)
    {
        var result = new HashSet<uint>();
        void Walk(uint itemId, int depth)
        {
            if (!result.Add(itemId) || depth >= MaxDepth) return;
            foreach (var r in GameData.RecipesFor(itemId))
                foreach (var (ing, _) in r.Ingredients)
                    Walk(ing, depth + 1);
        }
        foreach (var m in missions) Walk(m.ItemId, 0);
        return result;
    }

    public Plan Build(IEnumerable<Mission> missions)
    {
        var plan = new Plan();
        foreach (var m in missions.OrderBy(m => m.ClassJobId))
            plan.Missions.Add(PlanMission(m));

        // Add up what to buy and gather across every mission.
        var buy = new Dictionary<(uint, bool), int>();
        var gather = new Dictionary<uint, int>();
        foreach (var s in plan.Missions.SelectMany(p => p.Steps))
        {
            switch (s.Kind)
            {
                case StepKind.Buy:
                    var hq = plan.Missions.Any(p => p.Mission.ItemId == s.ItemId && p.Verdict == Verdict.Buy && WantsHq(p.Mission));
                    var key = (s.ItemId, hq);
                    buy[key] = buy.GetValueOrDefault(key) + s.Quantity;
                    break;
                case StepKind.Gather:
                    gather[s.ItemId] = gather.GetValueOrDefault(s.ItemId) + s.Quantity;
                    break;
            }
        }
        // One purchase per item for everything the missions need, so one stack can cover several missions.
        var lines = buy.Select(b => new ShoppingLine(b.Key.Item1, b.Value, price(b.Key.Item1)?.Buy(b.Value, b.Key.Item2), b.Key.Item2, YouCanGather(b.Key.Item1)));
        plan.Shopping.AddRange(lines.OrderByDescending(l => l.Purchase?.Cost ?? 0));
        foreach (var (id, qty) in gather.OrderBy(g => GameData.GatherKindOf(g.Key)))
            plan.Gathering.Add(new GatherLine(id, qty, GameData.GatherKindOf(id)));
        return plan;
    }

    private bool WantsHq(Mission m) => config.PreferHq && !m.IsProvisioning && GameData.CanBeHq(m.ItemId);

    private int Available(uint itemId)
    {
        if (!pool.TryGetValue(itemId, out var n))
        {
            var (nq, hq) = Holdings.Count(itemId, ch, config.CountRetainers);
            pool[itemId] = n = nq + hq;
        }
        return n;
    }

    private bool YouCanGather(uint itemId)
    {
        var kind = GameData.GatherKindOf(itemId);
        return kind != GatherKind.None && GameData.JobLevel(GameData.GathererJob(kind)) > 0;
    }

    private MissionPlan PlanMission(Mission m)
    {
        var (nq, hq) = Holdings.Count(m.ItemId, ch, config.CountRetainers);
        var available = Available(m.ItemId);
        var use = Math.Min(available, m.Quantity);
        pool[m.ItemId] = available - use;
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

        var wantsHq = WantsHq(m);
        var purchase = GameData.IsTradable(m.ItemId) ? price(m.ItemId)?.Buy(needed, wantsHq) : null;
        int? buyCost = purchase?.Cost;

        if (m.IsProvisioning)
        {
            var canGather = jobLevel > 0 && GameData.GatherKindOf(m.ItemId) != GatherKind.None;
            Verdict verdict;
            string why;
            if (buyCost != null && (buyCost <= config.CheapBuyThreshold || !canGather))
            {
                verdict = Verdict.Buy;
                why = canGather ? $"Cheap: {buyCost:N0} gil is less than gathering it is worth your time." : "You can't gather it.";
                AddBuy(steps, m.ItemId, purchase!);
            }
            else if (canGather)
            {
                verdict = Verdict.Gather;
                why = buyCost == null ? "Nobody is selling it." : $"Buying would cost {buyCost:N0} gil.";
                steps.Add(new Step(StepKind.Gather, m.ItemId, needed));
            }
            else
            {
                verdict = Verdict.Unknown;
                why = "You can't gather it and nobody is selling it.";
            }
            return new MissionPlan
            {
                Mission = m, Held = nq + hq, HeldHq = hq, Needed = needed, JobLevel = jobLevel,
                BuyCost = buyCost, CanGather = canGather, Verdict = verdict, Why = why, Steps = steps,
            };
        }

        // Supply: craft it with the mission's class, or buy it.
        var recipe = GameData.RecipeFor(m.ItemId, m.ClassJobId);
        var canCraft = recipe != null && jobLevel >= recipe.Level;
        int? craftCost = null;
        List<Step>? craftSteps = null;
        Dictionary<uint, int>? craftPool = null;
        if (canCraft)
        {
            var saved = new Dictionary<uint, int>(pool);
            craftSteps = new List<Step>();
            var crafts = (int)Math.Ceiling(needed / (double)recipe!.Yield);
            craftCost = CostOfIngredients(recipe, crafts, 1, craftSteps);
            craftSteps.Add(new Step(StepKind.Craft, m.ItemId, crafts, Recipe: recipe));
            craftPool = new Dictionary<uint, int>(pool);
            pool.Clear();
            foreach (var (k, v) in saved) pool[k] = v;
        }

        Verdict v2;
        string why2;
        if (canCraft && (buyCost == null || (craftCost != null && craftCost <= buyCost)))
        {
            v2 = Verdict.Craft;
            why2 = buyCost == null ? "Nobody is selling it." : craftCost == 0 ? "You have the materials." : $"Materials cost {craftCost:N0}, buying it costs {buyCost:N0}.";
            steps.AddRange(craftSteps!);
            pool.Clear();
            foreach (var (k, v) in craftPool!) pool[k] = v;
        }
        else if (buyCost != null)
        {
            v2 = Verdict.Buy;
            why2 = !canCraft
                ? recipe == null ? "There's no recipe for it." : $"You need {GameData.JobAbbreviation(m.ClassJobId)} level {recipe.Level} to craft it."
                : craftCost == null ? "Some materials have no price; buying is the sure option." : $"Cheaper than the materials ({craftCost:N0}).";
            AddBuy(steps, m.ItemId, purchase!);
        }
        else
        {
            v2 = Verdict.Unknown;
            why2 = "You can't craft it and nobody is selling it.";
        }

        return new MissionPlan
        {
            Mission = m, Held = nq + hq, HeldHq = hq, Needed = needed, JobLevel = jobLevel, Recipe = recipe,
            BuyCost = buyCost, CraftCost = craftCost, CanCraft = canCraft, Verdict = v2, Why = why2, Steps = steps,
        };
    }

    /// <summary>
    /// Adds a Buy step. Listings are bought whole, so any spare from a stack goes back into the pool for the
    /// missions planned after this one.
    /// </summary>
    private void AddBuy(List<Step> steps, uint itemId, Purchase purchase)
    {
        steps.Add(new Step(StepKind.Buy, itemId, purchase.Needed, purchase));
        if (purchase.Spare > 0) pool[itemId] = Available(itemId) + purchase.Spare;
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
        var available = Available(itemId);
        var use = Math.Min(available, quantity);
        pool[itemId] = available - use;
        var missing = quantity - use;
        if (missing <= 0) return 0;

        var purchase = GameData.IsTradable(itemId) ? price(itemId)?.Buy(missing, false) : null;
        int? buyCost = purchase?.Cost;

        // Try crafting it on a copy of the pool, and keep that only if it's cheaper.
        var recipe = depth < MaxDepth ? GameData.RecipeYouCanMake(itemId) : null;
        if (recipe != null && !GameData.IsCrystal(itemId))
        {
            var saved = new Dictionary<uint, int>(pool);
            var subSteps = new List<Step>();
            var crafts = (int)Math.Ceiling(missing / (double)recipe.Yield);
            var craftCost = CostOfIngredients(recipe, crafts, depth + 1, subSteps);
            if (craftCost != null && (buyCost == null || craftCost < buyCost))
            {
                steps.AddRange(subSteps);
                steps.Add(new Step(StepKind.Craft, itemId, crafts, Recipe: recipe));
                return craftCost;
            }
            pool.Clear();
            foreach (var (k, v) in saved) pool[k] = v;
        }

        if (purchase != null)
        {
            AddBuy(steps, itemId, purchase);
            return purchase.Cost;
        }
        if (YouCanGather(itemId) || GameData.IsCrystal(itemId))
        {
            steps.Add(new Step(StepKind.Gather, itemId, missing));
            return 0;
        }
        return null;
    }
}
