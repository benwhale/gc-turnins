using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace GcTurnins.Data;

/// <summary>Cheapest listing on the market board, NQ and HQ, or null when nothing is listed.</summary>
public sealed record Price(int? MinNq, int? MinHq, DateTime FetchedUtc)
{
    /// <summary>The cheapest listing, HQ when <paramref name="preferHq"/> (falling back to NQ when no HQ is listed).</summary>
    public int? Cheapest(bool preferHq) =>
        preferHq ? MinHq ?? MinNq : (MinNq, MinHq) switch
        {
            (null, var hq) => hq,
            (var nq, null) => nq,
            (var nq, var hq) => Math.Min(nq!.Value, hq!.Value),
        };
}

/// <summary>Looks up market prices on Universalis, a few items at a time, in the background.</summary>
public sealed class Prices : IDisposable
{
    private const int MaxPerRequest = 100;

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
            var url = $"{Uri.EscapeDataString(scope)}/{string.Join(',', ids)}?listings=0&entries=0&fields=itemID,minPriceNQ,minPriceHQ,items.itemID,items.minPriceNQ,items.minPriceHQ";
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
                cache.TryAdd((scope, id), new Price(null, null, now));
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

    private static Price Parse(JsonElement e, DateTime now) => new(Read(e, "minPriceNQ"), Read(e, "minPriceHQ"), now);

    private static int? Read(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) && n > 0 ? n : null;

    public void Dispose() => http.Dispose();
}
