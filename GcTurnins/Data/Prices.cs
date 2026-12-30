using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace GcTurnins.Data;

/// <summary>One listing on the market board. It can only be bought whole.</summary>
public sealed record Listing(int PricePerUnit, int Quantity, bool Hq, string World);

/// <summary>What buying enough of an item takes: which listings, how many you end up with, and the gil, tax included.</summary>
public sealed record Purchase(int Needed, int Bought, int Cost, IReadOnlyList<Listing> Listings)
{
    public int Spare => Bought - Needed;
}

/// <summary>The cheapest listings for an item (up to <see cref="Prices.ListingsPerItem"/>), cheapest first.</summary>
public sealed record Price(IReadOnlyList<Listing> Listings, DateTime FetchedUtc)
{
    /// <summary>The market board adds up to 5% tax on top of the listed price, depending on the city.</summary>
    public const double Tax = 0.05;

    public int? MinNq => Listings.Where(l => !l.Hq).Select(l => (int?)l.PricePerUnit).FirstOrDefault();
    public int? MinHq => Listings.Where(l => l.Hq).Select(l => (int?)l.PricePerUnit).FirstOrDefault();

    /// <summary>
    /// The cheapest way to buy at least <paramref name="quantity"/>, buying whole listings. With
    /// <paramref name="preferHq"/> it uses only HQ listings when they're enough, and any listing otherwise.
    /// Null when the listings fetched don't add up to enough.
    /// </summary>
    public Purchase? Buy(int quantity, bool preferHq)
    {
        if (quantity <= 0) return new Purchase(0, 0, 0, []);
        if (preferHq)
        {
            var hq = Listings.Where(l => l.Hq).ToList();
            if (hq.Sum(l => l.Quantity) >= quantity) return Cheapest(hq, quantity);
        }
        return Cheapest(Listings, quantity);
    }

    /// <summary>
    /// A small knapsack: best[q] is the cheapest set of listings giving at least q items (more than
    /// <paramref name="quantity"/> counts as <paramref name="quantity"/>). Twenty listings and a few hundred items is instant.
    /// </summary>
    private static Purchase? Cheapest(IReadOnlyList<Listing> listings, int quantity)
    {
        if (listings.Sum(l => (long)l.Quantity) < quantity) return null;

        var cost = new long[quantity + 1];
        var got = new int[quantity + 1];
        var used = new List<int>?[quantity + 1];
        Array.Fill(cost, long.MaxValue);
        cost[0] = 0;
        used[0] = new List<int>();

        for (var i = 0; i < listings.Count; i++)
        {
            var l = listings[i];
            var price = (long)l.PricePerUnit * l.Quantity;
            // Downwards, so each listing is bought at most once.
            for (var q = quantity; q >= 0; q--)
            {
                if (cost[q] == long.MaxValue) continue;
                var to = Math.Min(quantity, q + l.Quantity);
                var c = cost[q] + price;
                if (c < cost[to] || (c == cost[to] && got[q] + l.Quantity < got[to]))
                {
                    cost[to] = c;
                    got[to] = got[q] + l.Quantity;
                    used[to] = new List<int>(used[q]!) { i };
                }
            }
        }
        if (cost[quantity] == long.MaxValue) return null;

        var bought = used[quantity]!.Select(i => listings[i]).ToList();
        var total = (int)Math.Min(int.MaxValue, Math.Ceiling(cost[quantity] * (1 + Tax)));
        return new Purchase(quantity, got[quantity], total, bought);
    }
}

/// <summary>Looks up market prices on Universalis, a few items at a time, in the background.</summary>
public sealed class Prices : IDisposable
{
    /// <summary>How many of the cheapest listings to fetch for each item.</summary>
    public const int ListingsPerItem = 20;

    private const int MaxPerRequest = 50;

    private readonly HttpClient http = new() { BaseAddress = new Uri("https://universalis.app/api/v2/"), Timeout = TimeSpan.FromSeconds(20) };
    private readonly ConcurrentDictionary<(string Scope, uint ItemId), Price> cache = new();
    private readonly ConcurrentDictionary<(string Scope, uint ItemId), byte> pending = new();

    /// <summary>The error from the last failed lookup, shown in the window.</summary>
    public string? LastError { get; private set; }

    public bool IsBusy => !pending.IsEmpty;

    public Prices() => http.DefaultRequestHeaders.UserAgent.ParseAdd("GcTurnins-DalamudPlugin/0.1");

    public Price? Get(string scope, uint itemId) => cache.GetValueOrDefault((scope, itemId));

    /// <summary>Asks Universalis for any of these items it doesn't have a fresh price for. Returns at once.</summary>
    public void Request(string scope, IEnumerable<uint> itemIds, TimeSpan maxAge)
    {
        if (string.IsNullOrEmpty(scope)) return;
        var now = DateTime.UtcNow;
        var wanted = itemIds.Distinct()
            .Where(id => !(cache.TryGetValue((scope, id), out var p) && now - p.FetchedUtc < maxAge))
            .Where(id => pending.TryAdd((scope, id), 0))
            .ToList();

        foreach (var chunk in wanted.Chunk(MaxPerRequest))
            _ = Task.Run(() => Fetch(scope, chunk));
    }

    public void Clear() => cache.Clear();

    private async Task Fetch(string scope, uint[] ids)
    {
        try
        {
            const string listing = "listings.pricePerUnit,listings.quantity,listings.hq,listings.worldName";
            var fields = $"itemID,{listing},items.itemID,{listing.Replace("listings.", "items.listings.")}";
            var url = $"{Uri.EscapeDataString(scope)}/{string.Join(',', ids)}?listings={ListingsPerItem}&entries=0&fields={fields}";
            using var response = await http.GetAsync(url).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream).ConfigureAwait(false);
            var now = DateTime.UtcNow;

            // One item comes back as the item itself, several as { "items": { "<id>": {...} } }.
            if (doc.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var prop in items.EnumerateObject())
                    if (uint.TryParse(prop.Name, out var id))
                        cache[(scope, id)] = Parse(prop.Value, now);
            }
            else if (ids.Length == 1)
            {
                cache[(scope, ids[0])] = Parse(doc.RootElement, now);
            }

            // Items Universalis doesn't know (untradable ones) still count as looked up, with no price.
            foreach (var id in ids)
                cache.TryAdd((scope, id), new Price([], now));
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = $"Couldn't reach Universalis: {ex.Message}";
            Plugin.Log.Warning(ex, "Universalis lookup failed");
        }
        finally
        {
            foreach (var id in ids) pending.TryRemove((scope, id), out _);
        }
    }

    private static Price Parse(JsonElement e, DateTime now)
    {
        var listings = new List<Listing>();
        if (e.TryGetProperty("listings", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in arr.EnumerateArray())
            {
                var unit = Read(l, "pricePerUnit");
                var qty = Read(l, "quantity");
                if (unit == null || qty == null) continue;
                var hq = l.TryGetProperty("hq", out var h) && h.ValueKind == JsonValueKind.True;
                var world = l.TryGetProperty("worldName", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() ?? "" : "";
                listings.Add(new Listing(unit.Value, qty.Value, hq, world));
            }
        }
        return new Price(listings.OrderBy(l => l.PricePerUnit).ToList(), now);
    }

    private static int? Read(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n > 0 ? n : null;

    public void Dispose() => http.Dispose();
}
