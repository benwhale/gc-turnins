using System;
using System.Linq;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using GcTurnins.Data;

namespace GcTurnins.Planning;

/// <summary>Passes work to other plugins and game windows. Nothing here buys, crafts or gathers by itself.</summary>
public static class Handoff
{
    public static bool ArtisanLoaded => IsLoaded("Artisan");

    /// <summary>GatherBuddy (or a fork of it) is loaded if its /gather command exists.</summary>
    public static bool GatherBuddyLoaded => Plugin.CommandManager.Commands.ContainsKey("/gather");

    private static bool IsLoaded(string internalName) =>
        Plugin.PluginInterface.InstalledPlugins.Any(p => p.InternalName == internalName && p.IsLoaded);

    /// <summary>Artisan is crafting (or getting ready to). False if it isn't loaded.</summary>
    public static bool ArtisanBusy
    {
        get
        {
            try
            {
                return Plugin.PluginInterface.GetIpcSubscriber<bool>("Artisan.IsBusy").InvokeFunc();
            }
            catch
            {
                return false;
            }
        }
    }

    /// <summary>Asks Artisan to craft a recipe this many times. Artisan handles the rest (and stops if you're missing materials).</summary>
    public static bool Craft(RecipeInfo recipe, int crafts)
    {
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<ushort, int, object>("Artisan.CraftItem").InvokeAction((ushort)recipe.RecipeId, crafts);
            return true;
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Couldn't reach Artisan");
            Plugin.Chat.PrintError("[GC Turn-ins] Couldn't reach Artisan. Is it installed and enabled?");
            return false;
        }
    }

    /// <summary>Opens the game's crafting log at this recipe.</summary>
    public static unsafe void OpenRecipe(RecipeInfo recipe)
    {
        var agent = AgentRecipeNote.Instance();
        if (agent != null) agent->OpenRecipeByRecipeIdInternal(recipe.RecipeId + 0x10000);
    }

    /// <summary>Asks GatherBuddy to find the item: it marks the nearest node or fishing hole and can teleport you there.</summary>
    public static void Gather(uint itemId)
    {
        var name = GameData.ItemName(itemId);
        var command = GameData.GatherKindOf(itemId) == GatherKind.Fishing ? "/gatherfish" : "/gather";
        if (!Plugin.CommandManager.ProcessCommand($"{command} {name}"))
            Plugin.Chat.PrintError("[GC Turn-ins] GatherBuddy isn't loaded.");
    }

    /// <summary>
    /// Puts the item's name on the clipboard and an item link in chat. Right-click the link and choose
    /// "Search for Item" at a market board, or paste the name into its search box.
    /// </summary>
    public static void Market(uint itemId, bool hq)
    {
        var name = GameData.ItemName(itemId);
        ImGui.SetClipboardText(name);
        var msg = new SeStringBuilder()
            .AddText("[GC Turn-ins] ")
            .AddItemLink(itemId, hq)
            .AddText(" (name copied: paste it into the market board search, or right-click the link and choose Search for Item)")
            .Build();
        Plugin.Chat.Print(msg);
    }
}
