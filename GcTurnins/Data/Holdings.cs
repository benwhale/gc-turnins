using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace GcTurnins.Data;

/// <summary>
/// What you hold. Bags, crystals and the armoury chest are read live. Retainers and the saddlebag are only in memory
/// while they're open, so their contents are remembered from the last time you opened them.
/// </summary>
public static unsafe class Holdings
{
    /// <summary>Added to an item id in the remembered counts to mean the HQ version.</summary>
    public const uint HqOffset = 1_000_000;

    private static readonly InventoryType[] RetainerPages =
    [
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7, InventoryType.RetainerCrystals,
    ];

    private static readonly InventoryType[] SaddlebagPages =
    [
        InventoryType.SaddleBag1, InventoryType.SaddleBag2, InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2,
    ];

    /// <summary>How many you hold, NQ and HQ, including remembered retainers and saddlebag when <paramref name="withStorage"/>.</summary>
    public static (int Nq, int Hq) Count(uint itemId, CharacterData? ch, bool withStorage)
    {
        var im = InventoryManager.Instance();
        if (im == null) return (0, 0);

        // Gear you're wearing is left out: you can't hand it in while it's on.
        var nq = im->GetInventoryItemCount(itemId, false, false, true);
        var hq = im->GetInventoryItemCount(itemId, true, false, true);

        if (withStorage && ch != null)
        {
            foreach (var r in ch.Retainers.Values)
            {
                nq += r.GetValueOrDefault(itemId);
                hq += r.GetValueOrDefault(itemId + HqOffset);
            }
            nq += ch.Saddlebag.GetValueOrDefault(itemId);
            hq += ch.Saddlebag.GetValueOrDefault(itemId + HqOffset);
        }
        return (nq, hq);
    }

    /// <summary>Remembers what an open retainer or saddlebag holds. Cheap; called every few seconds.</summary>
    public static bool Remember(CharacterData ch)
    {
        var changed = false;

        var rm = RetainerManager.Instance();
        if (rm != null && rm->IsReady)
        {
            var r = rm->GetActiveRetainer();
            if (r != null && r->RetainerId != 0 && Read(RetainerPages) is { } held)
            {
                if (!ch.Retainers.TryGetValue(r->RetainerId, out var old) || !Same(old, held))
                {
                    ch.Retainers[r->RetainerId] = held;
                    changed = true;
                }
                var name = r->NameString;
                if (ch.RetainerNames.GetValueOrDefault(r->RetainerId) != name)
                {
                    ch.RetainerNames[r->RetainerId] = name;
                    changed = true;
                }
            }
        }

        if (Read(SaddlebagPages) is { } bag && !Same(ch.Saddlebag, bag))
        {
            ch.Saddlebag = bag;
            changed = true;
        }
        return changed;
    }

    /// <summary>Counts what's in the containers, or null if the first one isn't loaded (the window isn't open).</summary>
    private static Dictionary<uint, int>? Read(InventoryType[] types)
    {
        var im = InventoryManager.Instance();
        if (im == null) return null;
        var first = im->GetInventoryContainer(types[0]);
        if (first == null || !first->IsLoaded) return null;

        var result = new Dictionary<uint, int>();
        foreach (var type in types)
        {
            var c = im->GetInventoryContainer(type);
            if (c == null || !c->IsLoaded) continue;
            for (var s = 0; s < c->Size; s++)
            {
                var slot = c->GetInventorySlot(s);
                if (slot == null || slot->ItemId == 0) continue;
                var key = slot->ItemId + (slot->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) ? HqOffset : 0);
                result[key] = result.GetValueOrDefault(key) + (int)slot->Quantity;
            }
        }
        return result;
    }

    private static bool Same(Dictionary<uint, int> a, Dictionary<uint, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
            if (b.GetValueOrDefault(k) != v) return false;
        return true;
    }
}
