using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using GcTurnins.Data;

namespace GcTurnins;

/// <summary>Which market boards to price against.</summary>
public enum PriceScope { World, DataCenter }

[Serializable]
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    /// <summary>Price against the world you're on (the market board you can use), or every world on your data centre.</summary>
    public PriceScope PriceScope { get; set; } = PriceScope.World;

    /// <summary>For provisioning (gatherer) items: suggest buying when it costs this much or less in total.</summary>
    public int CheapBuyThreshold { get; set; } = 1500;

    /// <summary>Count HQ items as the ones to hand in, and price HQ when buying a finished supply item.</summary>
    public bool PreferHq { get; set; } = true;

    /// <summary>Each day's new list starts with nothing ticked, for picking just a few.</summary>
    public bool StartUnticked { get; set; }

    /// <summary>Count items in retainers and the saddlebag (remembered from the last time you opened them).</summary>
    public bool CountRetainers { get; set; } = true;

    /// <summary>How long a market price is kept before asking Universalis again.</summary>
    public int PriceCacheMinutes { get; set; } = 30;

    /// <summary>Data kept for each character, by content id.</summary>
    public Dictionary<ulong, CharacterData> Characters { get; set; } = new();

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}

[Serializable]
public class CharacterData
{
    public string Name { get; set; } = "";

    /// <summary>Today's missions, or an older list until it's replaced.</summary>
    public List<Mission> Missions { get; set; } = new();

    /// <summary>When the stored list stops being valid (the next 20:00 UTC after it was read).</summary>
    public DateTime MissionsValidUntilUtc { get; set; }

    /// <summary>Where the list came from, for the window's status line.</summary>
    public string MissionsSource { get; set; } = "";

    /// <summary>Item counts held by each retainer, by retainer id. Keys are item ids; HQ adds <see cref="Holdings.HqOffset"/>.</summary>
    public Dictionary<ulong, Dictionary<uint, int>> Retainers { get; set; } = new();

    public Dictionary<ulong, string> RetainerNames { get; set; } = new();

    /// <summary>Item counts in the chocobo saddlebag, from the last time it was open.</summary>
    public Dictionary<uint, int> Saddlebag { get; set; } = new();
}
