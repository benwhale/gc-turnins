using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using GcTurnins.Data;
using GcTurnins.Planning;
using GcTurnins.Windows;

namespace GcTurnins;

public sealed class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] internal static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] internal static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static IClientState ClientState { get; private set; } = null!;
    [PluginService] internal static IPlayerState PlayerState { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IChatGui Chat { get; private set; } = null!;
    [PluginService] internal static IGameGui GameGui { get; private set; } = null!;
    [PluginService] internal static IAddonLifecycle AddonLifecycle { get; private set; } = null!;
    [PluginService] internal static IMarketBoard MarketBoard { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;

    private const string CommandName = "/gcturnins";
    private const string SupplyAddon = "GrandCompanySupplyList";
    private const string TimersAddon = "ContentsInfoDetail";
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RememberEvery = TimeSpan.FromSeconds(3);

    public Configuration Configuration { get; }
    public Prices Prices { get; } = new();
    public LiveListings Live { get; }

    public readonly WindowSystem WindowSystem = new("GcTurnins");
    public MainWindow MainWindow { get; }
    public ConfigWindow ConfigWindow { get; }

    /// <summary>The latest plan, or null when not logged in or there's no list yet.</summary>
    public Plan? Plan { get; private set; }

    private DateTime lastRefresh = DateTime.MinValue;
    private DateTime lastRemember = DateTime.MinValue;
    private volatile bool replanSoon;

    public Plugin()
    {
        Configuration = PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        if (Configuration.Version < 2)
        {
            // Prices now default to the world you're on, which is the market board you can use.
            Configuration.PriceScope = global::GcTurnins.PriceScope.World;
            Configuration.Version = 2;
            Configuration.Save();
        }

        Live = new LiveListings();
        Live.Changed += () => replanSoon = true;

        MainWindow = new MainWindow(this);
        ConfigWindow = new ConfigWindow(this);
        WindowSystem.AddWindow(MainWindow);
        WindowSystem.AddWindow(ConfigWindow);

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open GC Turn-ins. '/gcturnins config' opens settings.",
        });

        PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi += MainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi += ConfigWindow.Toggle;
        Framework.Update += OnUpdate;
        Framework.Update += CraftQueue.OnUpdate;

        var addons = new[] { SupplyAddon, TimersAddon };
        AddonLifecycle.RegisterListener(AddonEvent.PostSetup, addons, OnListAddon);
        AddonLifecycle.RegisterListener(AddonEvent.PostRefresh, addons, OnListAddon);
        AddonLifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, addons, OnListAddon);
    }

    public void Dispose()
    {
        AddonLifecycle.UnregisterListener(OnListAddon);
        Framework.Update -= CraftQueue.OnUpdate;
        Framework.Update -= OnUpdate;
        PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        PluginInterface.UiBuilder.OpenMainUi -= MainWindow.Toggle;
        PluginInterface.UiBuilder.OpenConfigUi -= ConfigWindow.Toggle;
        WindowSystem.RemoveAllWindows();
        CommandManager.RemoveHandler(CommandName);
        Live.Dispose();
        Prices.Dispose();
    }

    /// <summary>The logged-in character's stored data, or null when not logged in.</summary>
    public CharacterData? Character()
    {
        if (!PlayerState.IsLoaded || PlayerState.ContentId == 0) return null;
        if (!Configuration.Characters.TryGetValue(PlayerState.ContentId, out var ch))
            Configuration.Characters[PlayerState.ContentId] = ch = new CharacterData();
        ch.Name = PlayerState.CharacterName;
        return ch;
    }

    /// <summary>What to ask Universalis for: your current world, or its data centre.</summary>
    public string PriceScope()
    {
        if (!PlayerState.IsLoaded || !PlayerState.CurrentWorld.IsValid) return "";
        var world = PlayerState.CurrentWorld.Value;
        return Configuration.PriceScope == global::GcTurnins.PriceScope.DataCenter && world.DataCenter.IsValid
            ? world.DataCenter.Value.Name.ToString()
            : world.Name.ToString();
    }

    public bool HasTodaysList(CharacterData ch) => ch.Missions.Count > 0 && DateTime.UtcNow < ch.MissionsValidUntilUtc;

    /// <summary>Re-reads holdings and prices and re-plans. Cheap enough to run every couple of seconds.</summary>
    public void Refresh()
    {
        lastRefresh = DateTime.UtcNow;
        try
        {
            var ch = Character();
            if (ch == null || ch.Missions.Count == 0)
            {
                Plan = null;
                return;
            }

            var scope = PriceScope();
            var (all, hq) = Planner.ItemsToPrice(ch.Missions.Where(m => !m.Done), Configuration.PreferHq);
            Prices.Request(scope, all, hq, TimeSpan.FromMinutes(Math.Max(1, Configuration.PriceCacheMinutes)));
            // What you've looked at on the board in game beats Universalis: it's your world, now, with the board's own tax.
            var worldId = PlayerState.IsLoaded ? PlayerState.CurrentWorld.RowId : 0;
            // Pricing a whole data centre, the other worlds' listings still come from Universalis.
            var dc = Configuration.PriceScope == global::GcTurnins.PriceScope.DataCenter;
            Plan = new Planner(Configuration, ch, id =>
            {
                var universalis = Prices.Get(scope, id);
                var p = Live.Get(id, worldId, dc ? universalis : null) ?? universalis;
                // An NPC shop (city vendors, housing material suppliers) can beat the board, or be the only source.
                return GameData.VendorPrice(id) is { } each ? (p ?? new Price([], DateTime.UtcNow)) with { VendorEach = each } : p;
            }).Build(ch.Missions);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't plan the turn-ins");
        }
    }

    private void OnUpdate(IFramework framework)
    {
        var now = DateTime.UtcNow;
        if (now - lastRemember >= RememberEvery)
        {
            lastRemember = now;
            try
            {
                if (Configuration.CountRetainers && Character() is { } ch && Holdings.Remember(ch))
                    Configuration.Save();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Couldn't remember retainer or saddlebag contents");
            }
        }

        if (MainWindow.IsOpen && (replanSoon || now - lastRefresh >= RefreshEvery))
        {
            replanSoon = false;
            Refresh();
        }
    }

    private unsafe void OnListAddon(AddonEvent type, AddonArgs args)
    {
        try
        {
            var addon = (AtkUnitBase*)args.Addon.Address;
            List<Mission>? missions;
            string source;
            if (args.AddonName == SupplyAddon)
            {
                missions = MissionReader.FromAgent();
                source = "personnel officer";
            }
            else
            {
                missions = MissionReader.FromTimers(addon);
                source = "Timers window";
            }
            if (missions == null || missions.Count == 0 || Character() is not { } ch) return;

            var now = DateTime.UtcNow;
            // Later the same day, the game's lists only show what's left: anything on today's list that's missing
            // from this read has been handed in. The Timers window's read has no provisioning items unless the
            // officer's copy matched it, so those are only judged when this read has some.
            if (HasTodaysList(ch) && SameSupply(ch.Missions, missions))
            {
                var hasProvisioning = missions.Any(m => m.IsProvisioning);
                var hasSupply = missions.Any(m => !m.IsProvisioning);
                var changed = false;
                foreach (var old in ch.Missions)
                {
                    // Fill in seals and exp a Timers read didn't have.
                    if (missions.Find(m => m.ClassJobId == old.ClassJobId && m.ItemId == old.ItemId) is { } fresh)
                    {
                        if (fresh.Seals > 0 && old.Seals != fresh.Seals) { old.Seals = fresh.Seals; changed = true; }
                        if (fresh.Exp > 0 && old.Exp != fresh.Exp) { old.Exp = fresh.Exp; changed = true; }
                        continue;
                    }
                    if (old.IsProvisioning ? !hasProvisioning : !hasSupply) continue;
                    // Only ever marked done here (right-click the row to undo): a handed-in mission can't come back the
                    // same day, and one source might still show it after the other has dropped it.
                    if (!old.Done && !old.DoneOverridden)
                    {
                        old.Done = true;
                        changed = true;
                    }
                }
                foreach (var m in missions.Where(m => !ch.Missions.Exists(o => o.ClassJobId == m.ClassJobId && o.ItemId == m.ItemId)))
                {
                    m.Skipped = Configuration.StartUnticked;
                    ch.Missions.Add(m);
                    changed = true;
                }
                if (changed)
                {
                    Configuration.Save();
                    lastRefresh = DateTime.MinValue;
                }
                return;
            }

            // Re-reading today's list (the officer's window refreshes often) keeps what you've unticked.
            // Missions already on today's list keep their tick; new ones (a new day, or gatherer items that only show
            // at the officer) start ticked, or unticked if you've asked for that.
            var today = HasTodaysList(ch);
            foreach (var m in missions)
            {
                var old = today ? ch.Missions.Find(o => o.ClassJobId == m.ClassJobId && o.ItemId == m.ItemId) : null;
                m.Skipped = old?.Skipped ?? Configuration.StartUnticked;
            }
            ch.Missions = missions;
            ch.MissionsValidUntilUtc = MissionReader.NextReset(now);
            ch.MissionsSource = source;
            Configuration.Save();
            lastRefresh = DateTime.MinValue;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Couldn't read the supply list");
        }
    }

    private static bool SameSupply(List<Mission> a, List<Mission> b)
    {
        foreach (var m in b)
            if (!m.IsProvisioning && !a.Exists(x => x.ItemId == m.ItemId && x.ClassJobId == m.ClassJobId))
                return false;
        return true;
    }

    private unsafe void OnCommand(string command, string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "config":
                ConfigWindow.Toggle();
                break;
            case "dump":
                var addon = GameGui.GetAddonByName(TimersAddon);
                MissionReader.Dump((AtkUnitBase*)addon.Address);
                foreach (var m in MissionReader.FromAgent() ?? [])
                    Log.Info($"Officer's list: job {m.ClassJobId} item {m.ItemId} x{m.Quantity} seals {m.Seals}");
                Chat.Print("[GC Turn-ins] Wrote the Timers window's values to the log (/xllog).");
                break;
            default:
                MainWindow.Toggle();
                break;
        }
    }
}
