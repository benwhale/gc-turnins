using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Network.Structures;

namespace GcTurnins.Data;

/// <summary>
/// Listings you've looked at on the market board in game. The plugin only listens: the game sends an item's
/// listings when you open it at the board, ten at a time, and this collects them. It never asks the board for
/// anything itself. Live listings are exact (your world, the board's own tax) and replace Universalis for that item
/// until they're older than <see cref="MaxAge"/> or you change world.
/// </summary>
public sealed class LiveListings : IDisposable
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);

    /// <summary>A backstop: pages of one answer never arrive this far apart.</summary>
    private static readonly TimeSpan SameBatch = TimeSpan.FromSeconds(30);

    private readonly object gate = new();
    private readonly Dictionary<uint, Entry> items = new();

    private sealed class Entry
    {
        public required uint WorldId;
        public required string World;
        public required int RequestId;
        public DateTime UpdatedUtc;
        public readonly Dictionary<ulong, Listing> Listings = new();
    }

    /// <summary>Set when new listings arrive, so the plan is redone.</summary>
    public event Action? Changed;

    /// <summary>The listing you last asked to buy, until the game confirms it.</summary>
    private (uint ItemId, ulong ListingId, uint Quantity)? buying;

    public LiveListings()
    {
        Plugin.MarketBoard.OfferingsReceived += OnOfferings;
        Plugin.MarketBoard.PurchaseRequested += OnPurchaseRequested;
        Plugin.MarketBoard.ItemPurchased += OnItemPurchased;
    }

    public void Dispose()
    {
        Plugin.MarketBoard.OfferingsReceived -= OnOfferings;
        Plugin.MarketBoard.PurchaseRequested -= OnPurchaseRequested;
        Plugin.MarketBoard.ItemPurchased -= OnItemPurchased;
    }

    private void OnPurchaseRequested(IMarketBoardPurchaseHandler purchase)
    {
        lock (gate) buying = (purchase.CatalogId, purchase.ListingId, purchase.ItemQuantity);
    }

    /// <summary>A listing you've bought is gone from the board: drop it so the plan doesn't tell you to buy it again.</summary>
    private void OnItemPurchased(IMarketBoardPurchase purchase)
    {
        lock (gate)
        {
            // The game reports an HQ purchase as the item id plus 1,000,000. A failed purchase doesn't match the quantity.
            if (buying is not { } b) return;
            var sameItem = purchase.CatalogId == b.ItemId || purchase.CatalogId == b.ItemId + 1_000_000;
            if (!sameItem || purchase.ItemQuantity != b.Quantity) return;
            buying = null;
            if (!items.TryGetValue(b.ItemId, out var e) || !e.Listings.Remove(b.ListingId)) return;
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// Live listings for an item on the world you're on now, or null if you haven't looked recently. When pricing a
    /// whole data centre, <paramref name="otherWorlds"/> (Universalis) adds the listings on worlds other than this one.
    /// </summary>
    public Price? Get(uint itemId, uint worldId, Price? otherWorlds = null)
    {
        lock (gate)
        {
            if (!items.TryGetValue(itemId, out var e) || e.WorldId != worldId || DateTime.UtcNow - e.UpdatedUtc > MaxAge)
                return null;
            var listings = e.Listings.Values.AsEnumerable();
            if (otherWorlds != null)
                listings = listings.Concat(otherWorlds.Listings.Where(l => l.World != "" && l.World != e.World));
            return new Price(listings.OrderBy(l => l.PricePerUnit).ToList(), e.UpdatedUtc, Live: true);
        }
    }

    public void Clear()
    {
        lock (gate) items.Clear();
    }

    private void OnOfferings(IMarketBoardCurrentOfferings offerings)
    {
        try
        {
            var listings = offerings.ItemListings;
            if (listings.Count == 0) return;
            var itemId = listings[0].ItemId;
            if (itemId == 0) return;

            var player = Plugin.PlayerState;
            var worldId = player.IsLoaded ? player.CurrentWorld.RowId : 0;
            var world = player.IsLoaded && player.CurrentWorld.IsValid ? player.CurrentWorld.Value.Name.ToString() : "";
            var now = DateTime.UtcNow;

            lock (gate)
            {
                // A new look at the board (a new request) replaces what was seen before; later pages of the same answer add to it.
                if (!items.TryGetValue(itemId, out var e) || e.WorldId != worldId || e.RequestId != offerings.RequestId
                    || now - e.UpdatedUtc > SameBatch)
                    items[itemId] = e = new Entry { WorldId = worldId, World = world, RequestId = offerings.RequestId };
                e.UpdatedUtc = now;
                foreach (var l in listings)
                {
                    if (l.ItemId != itemId || l.PricePerUnit == 0 || l.ItemQuantity == 0) continue;
                    e.Listings[l.ListingId] = new Listing(
                        (int)Math.Min(int.MaxValue, l.PricePerUnit), (int)Math.Min(int.MaxValue, l.ItemQuantity),
                        l.IsHq, world, l.ListingId.ToString(), (int)Math.Min(int.MaxValue, l.TotalTax));
                }
            }
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Couldn't read market board listings");
        }
    }
}
