using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GcTurnins.Planning;

/// <summary>
/// "Check next": steps through the unchecked items on the shopping list while the market board is open. Each press
/// copies the next item's name so you can paste it into the board's search and open it; the listings you open are
/// what the plan picks up. The plugin doesn't send market board requests itself: a bare listings request skips the
/// history request the game's own UI sends, which throws Dalamud's Universalis upload out of step and can upload
/// one item's prices under another's name.
/// </summary>
public static unsafe class BoardCheck
{
    private static readonly Dictionary<uint, DateTime> asked = new();

    /// <summary>The market board's window is open.</summary>
    public static bool BoardOpen
    {
        get
        {
            var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("ItemSearch").Address;
            return addon != null && addon->IsVisible;
        }
    }

    /// <summary>
    /// The next item to check: the first unchecked one not picked in the last few minutes, so an item with no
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

    public static void Pick(uint itemId)
    {
        asked[itemId] = DateTime.UtcNow;
        Handoff.Market(itemId, false);
    }
}
