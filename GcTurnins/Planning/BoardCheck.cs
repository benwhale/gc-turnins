using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GcTurnins.Planning;

/// <summary>
/// "Check next": asks the market board you're standing at for one item's listings, the same request the game sends
/// when you click an item in the board's search results. One request per click, never on its own, and spaced out so
/// it can't trip the game's "please wait" limit. The listings come back through Dalamud like any other search, which
/// is how the plan picks them up.
/// </summary>
public static unsafe class BoardCheck
{
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(3);
    private static DateTime lastRequest = DateTime.MinValue;
    private static readonly Dictionary<uint, DateTime> asked = new();

    /// <summary>
    /// The next item to check: the first unchecked one not asked for in the last few minutes, so an item with no
    /// listings on this world (which never turns "checked") doesn't keep the button stuck on it.
    /// </summary>
    public static uint? Next(IEnumerable<uint> unchecked_)
    {
        var list = unchecked_.ToList();
        if (list.Count == 0) return null;
        var cutoff = DateTime.UtcNow - TimeSpan.FromMinutes(5);
        foreach (var id in list)
            if (!asked.TryGetValue(id, out var t) || t < cutoff) return id;
        return list.MinBy(id => asked[id]);
    }

    /// <summary>The market board's window is open.</summary>
    public static bool BoardOpen
    {
        get
        {
            var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("ItemSearch").Address;
            return addon != null && addon->IsVisible;
        }
    }

    /// <summary>Seconds until another check is allowed, or 0.</summary>
    public static double Wait
    {
        get
        {
            var left = Gap - (DateTime.UtcNow - lastRequest);
            if (left > TimeSpan.Zero) return left.TotalSeconds;
            var agent = AgentItemSearch.Instance();
            return agent != null && agent->InfoProxyItemSearch != null && agent->InfoProxyItemSearch->WaitingForListings ? 0.5 : 0;
        }
    }

    public static bool Request(uint itemId)
    {
        if (!BoardOpen || Wait > 0) return false;
        try
        {
            var agent = AgentItemSearch.Instance();
            if (agent == null || agent->InfoProxyItemSearch == null) return false;
            var proxy = agent->InfoProxyItemSearch;
            proxy->SearchItemId = itemId;
            lastRequest = DateTime.UtcNow;
            asked[itemId] = lastRequest;
            var sent = proxy->RequestData();
            if (!sent) Plugin.Log.Debug($"Market board didn't accept a request for item {itemId}");
            return sent;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Couldn't ask the market board");
            return false;
        }
    }
}
