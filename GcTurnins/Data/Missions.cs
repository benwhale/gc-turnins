using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GcTurnins.Data;

/// <summary>One item on today's supply (crafter) or provisioning (gatherer) list.</summary>
[Serializable]
public class Mission
{
    public uint ItemId { get; set; }
    public int Quantity { get; set; }

    /// <summary>The class the mission is for: 8 (Carpenter) to 15 (Culinarian), 16 to 18 for gatherers.</summary>
    public uint ClassJobId { get; set; }

    /// <summary>The game marks a few items each day with a star: they give extra rewards.</summary>
    public bool Bonus { get; set; }

    public int Seals { get; set; }
    public int Exp { get; set; }

    /// <summary>You've unticked it: it's left out of the plan, the shopping list and the totals.</summary>
    public bool Skipped { get; set; }

    /// <summary>Handed in: it's gone from the game's list since the day's list was first read.</summary>
    public bool Done { get; set; }

    /// <summary>You marked it not handed in: reads of the game's list won't mark it done again today.</summary>
    public bool DoneOverridden { get; set; }

    /// <summary>Left out of the plan: unticked or handed in.</summary>
    [Newtonsoft.Json.JsonIgnore]
    public bool Excluded => Skipped || Done;

    public bool IsProvisioning => ClassJobId is >= 16 and <= 18;
}

/// <summary>
/// Reads today's list from the game. It's only in memory once you've looked at it, either in the
/// Timers window (Grand Company Supply/Provisioning Missions) or at your Grand Company's personnel officer.
/// </summary>
public static unsafe class MissionReader
{
    /// <summary>Supply and provisioning missions change every day at 20:00 UTC.</summary>
    public static DateTime NextReset(DateTime utcNow)
    {
        var reset = utcNow.Date.AddHours(20);
        return utcNow < reset ? reset : reset.AddDays(1);
    }

    /// <summary>
    /// From the officer's supply window. The agent holds all eight supply items and the three provisioning items,
    /// and the list of the tab you're looking at has the bonus stars.
    /// </summary>
    public static List<Mission>? FromAgent()
    {
        var agent = AgentGrandCompanySupply.Instance();
        if (agent == null || agent->SupplyProvisioningData == null) return null;

        var data = agent->SupplyProvisioningData;
        var result = new List<Mission>();
        for (var i = 0; i < data->SupplyData.Length; i++)
        {
            ref var s = ref data->SupplyData[i];
            if (s.ItemId == 0) continue;
            result.Add(new Mission { ItemId = s.ItemId, Quantity = s.NumRequested, ClassJobId = (uint)(8 + i), Seals = s.SealReward, Exp = s.ExpReward });
        }
        for (var i = 0; i < data->ProvisioningData.Length; i++)
        {
            ref var p = ref data->ProvisioningData[i];
            if (p.ItemId == 0) continue;
            result.Add(new Mission { ItemId = p.ItemId, Quantity = p.NumRequested, ClassJobId = (uint)(16 + i), Seals = p.SealReward, Exp = p.ExpReward });
        }

        // Bonus stars are only on the item list for the tab that's showing.
        if (agent->ItemArray != null)
        {
            foreach (var item in agent->ItemArraySpan)
            {
                if (!item.IsBonusReward) continue;
                foreach (var m in result.Where(m => m.ItemId == item.ItemId && (item.ClassJobId == 0 || m.ClassJobId == item.ClassJobId)))
                    m.Bonus = true;
            }
        }

        return result.Count > 0 ? result : null;
    }

    /// <summary>
    /// From the Timers window's detail page. Its values hold the eight supply items; the layout is the one Artisan
    /// reads (item ids at 233-240, job icons 8 further on, quantities 16 further on, bonus stars 40 further on).
    /// Provisioning items aren't at a known place there, so they're taken from the agent when its supply items
    /// match (which shows the agent's copy is today's).
    /// </summary>
    public static List<Mission>? FromTimers(AtkUnitBase* addon)
    {
        const int first = 233, last = 240;
        if (addon == null || addon->AtkValuesCount <= last + 40) return null;
        var values = addon->AtkValues;
        if (values[first].Type != AtkValueType.Int && values[first].Type != AtkValueType.UInt) return null;

        var result = new List<Mission>();
        for (var i = first; i <= last; i++)
        {
            if (values[i].Type == 0) continue;
            var itemId = values[i].UInt;
            if (itemId == 0) continue;
            // Other Timers pages reuse these values: only trust the row if its job icon is a crafter's.
            var icon = values[i + 8].Int;
            if (icon is < 62008 or > 62015 || !Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Item>().HasRow(itemId)) return null;
            var job = (uint)(icon - 62000);
            result.Add(new Mission
            {
                ItemId = itemId,
                Quantity = values[i + 16].Int,
                ClassJobId = job,
                Bonus = values[i + 40].Byte == 1,
            });
        }
        if (result.Count == 0) return null;

        // The agent's buffers are only safe to read while the officer's supply window has it open.
        var agent = AgentGrandCompanySupply.Instance();
        var agentList = agent != null && agent->IsAgentActive() ? FromAgent() : null;
        if (agentList != null)
        {
            var agentSupply = agentList.Where(m => !m.IsProvisioning).ToList();
            var sameDay = result.All(r => agentSupply.Any(a => a.ItemId == r.ItemId && a.ClassJobId == r.ClassJobId));
            if (sameDay)
            {
                foreach (var r in result)
                {
                    var a = agentSupply.First(a => a.ItemId == r.ItemId && a.ClassJobId == r.ClassJobId);
                    r.Seals = a.Seals;
                    r.Exp = a.Exp;
                }
                result.AddRange(agentList.Where(m => m.IsProvisioning));
            }
        }
        return result;
    }

    /// <summary>Writes the Timers detail window's values to the log, to help find where provisioning items are kept.</summary>
    public static void Dump(AtkUnitBase* addon)
    {
        if (addon == null)
        {
            Plugin.Log.Info("Open the Grand Company supply/provisioning page of the Timers window first.");
            return;
        }
        for (var i = 0; i < addon->AtkValuesCount; i++)
        {
            var v = addon->AtkValues[i];
            var text = v.Type switch
            {
                AtkValueType.Int => v.Int.ToString(),
                AtkValueType.UInt => v.UInt.ToString(),
                AtkValueType.Bool => v.Byte.ToString(),
                AtkValueType.String or AtkValueType.ManagedString or AtkValueType.ConstString => v.String.ToString(),
                _ => "",
            };
            Plugin.Log.Info($"[{i}] {v.Type} {text}");
        }
    }
}
