using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using GcTurnins.Data;

namespace GcTurnins.Windows;

public sealed class ConfigWindow : Window
{
    private readonly Plugin plugin;

    public ConfigWindow(Plugin plugin) : base("GC Turn-ins Settings###GcTurninsConfig")
    {
        this.plugin = plugin;
        Size = new Vector2(460, 300);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void Draw()
    {
        var c = plugin.Configuration;
        var changed = false;

        var dc = c.PriceScope == PriceScope.DataCenter;
        if (ImGui.Checkbox("Price against my whole data centre", ref dc))
        {
            c.PriceScope = dc ? PriceScope.DataCenter : PriceScope.World;
            plugin.Prices.Clear();
            changed = true;
        }
        ImGui.TextDisabled(dc ? "Cheapest listing on any world of your data centre." : "Only listings on the world you're on.");

        var cheap = c.CheapBuyThreshold;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("Buy gatherer items costing up to (gil)", ref cheap, 100, 1000))
        {
            c.CheapBuyThreshold = System.Math.Max(0, cheap);
            changed = true;
        }
        ImGui.TextDisabled("Below this, buying a provisioning item beats going out to gather it.");

        var hq = c.PreferHq;
        if (ImGui.Checkbox("Buy HQ supply items when buying them finished", ref hq))
        {
            c.PreferHq = hq;
            changed = true;
        }
        ImGui.TextDisabled("HQ turn-ins give double seals and exp.");

        var unticked = c.StartUnticked;
        if (ImGui.Checkbox("Start each day with no missions ticked", ref unticked))
        {
            c.StartUnticked = unticked;
            changed = true;
        }
        ImGui.TextDisabled("For when you only do a few: tick the ones you want.");

        var retainers = c.CountRetainers;
        if (ImGui.Checkbox("Count items in retainers and the saddlebag", ref retainers))
        {
            c.CountRetainers = retainers;
            changed = true;
        }
        ImGui.TextDisabled("Remembered from the last time you opened each one.");

        var minutes = c.PriceCacheMinutes;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("Keep prices for (minutes)", ref minutes, 5, 30))
        {
            c.PriceCacheMinutes = System.Math.Clamp(minutes, 1, 24 * 60);
            changed = true;
        }

        if (changed)
        {
            c.Save();
            plugin.Refresh();
        }
    }
}
