using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using GcTurnins.Data;
using GcTurnins.Planning;

namespace GcTurnins.Windows;

public sealed class MainWindow : Window
{
    private readonly Plugin plugin;

    public MainWindow(Plugin plugin) : base("GC Turn-ins###GcTurninsMain")
    {
        this.plugin = plugin;
        Size = new Vector2(780, 480);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen() => plugin.Refresh();

    public override void Draw()
    {
        if (plugin.Character() is not { } ch)
        {
            ImGui.TextWrapped("Log in to a character to see your Grand Company turn-ins.");
            return;
        }

        DrawStatus(ch);
        if (plugin.Plan is not { } plan) return;

        using var tabs = ImRaii.TabBar("tabs");
        if (!tabs) return;
        using (var tab = ImRaii.TabItem("Today's missions"))
            if (tab) DrawMissions(plan);
        using (var tab = ImRaii.TabItem($"Shopping list ({plan.Shopping.Count + plan.FromStorage.Count})###shop"))
            if (tab) DrawShopping(plan);
        using (var tab = ImRaii.TabItem($"To craft ({plan.Crafting.Count})###craft"))
            if (tab) DrawCrafting(plan);
        using (var tab = ImRaii.TabItem($"To gather ({plan.Gathering.Count})###gather"))
            if (tab) DrawGathering(plan);
    }

    private void DrawStatus(CharacterData ch)
    {
        var now = DateTime.UtcNow;
        if (ch.Missions.Count == 0)
        {
            ImGui.TextWrapped("No list yet. Open the Timers window (Duty > Timers), then Grand Company Supply/Provisioning Missions, "
                + "or talk to your Grand Company's personnel officer. The list is remembered until the daily reset.");
            return;
        }

        if (!plugin.HasTodaysList(ch))
            ImGui.TextColored(ImGuiColors.DalamudYellow, "This is yesterday's list: open the Timers window or the personnel officer to get today's.");
        else
        {
            var left = ch.MissionsValidUntilUtc - now;
            ImGui.TextDisabled($"From the {ch.MissionsSource}. New list in {(int)left.TotalHours}h {left.Minutes}m.");
        }
        DrawTopButtons();

        if (!ch.Missions.Any(m => m.IsProvisioning))
            ImGui.TextColored(ImGuiColors.DalamudGrey,
                "Provisioning (gatherer) items show up once you've opened the supply list at the personnel officer.");

        var scope = plugin.PriceScope();
        var where = scope == "" ? "unknown world"
            : plugin.Configuration.PriceScope == PriceScope.DataCenter ? $"every world on {scope}" : $"{scope} only";
        using (ImRaii.PushColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]))
            ImGui.TextWrapped($"Prices: {where}, from Universalis and any item you open at a market board, buying whole listings with tax{(plugin.Prices.IsBusy ? ", updating..." : "")}");
        if (plugin.Prices.LastError is { } err)
            ImGui.TextColored(ImGuiColors.DalamudRed, err);

        if (CraftQueue.IsRunning)
        {
            ImGui.TextColored(ImGuiColors.TankBlue, CraftQueue.Status == "" ? "Artisan is crafting..." : CraftQueue.Status);
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop after this")) CraftQueue.Stop();
        }
        ImGui.Spacing();
    }

    /// <summary>Refresh prices and Settings, right-aligned on the line above, so they never cover text or run off the edge.</summary>
    private void DrawTopButtons()
    {
        var style = ImGui.GetStyle();
        var width = ImGui.CalcTextSize("Refresh prices").X + ImGui.CalcTextSize("Settings").X
                    + style.FramePadding.X * 4 + style.ItemSpacing.X;
        var right = ImGui.GetWindowContentRegionMax().X;
        var start = ImGui.GetCursorPosX();
        ImGui.SameLine();
        if (ImGui.GetCursorPosX() + width > right)
        {
            ImGui.NewLine(); // too narrow to share the line
            ImGui.SetCursorPosX(Math.Max(start, right - width));
        }
        else
            ImGui.SetCursorPosX(right - width);
        if (ImGui.SmallButton("Refresh prices"))
        {
            plugin.Prices.Clear();
            plugin.Live.Clear();
            plugin.Refresh();
        }
        ImGui.SameLine();
        if (ImGui.SmallButton("Settings")) plugin.ConfigWindow.Toggle();
    }

    private static Vector4 VerdictColour(Verdict v) => v switch
    {
        Verdict.Have => ImGuiColors.HealerGreen,
        Verdict.Craft => ImGuiColors.TankBlue,
        Verdict.Gather => ImGuiColors.ParsedGold,
        Verdict.Buy => ImGuiColors.DalamudOrange,
        _ => ImGuiColors.DalamudGrey,
    };

    private static string VerdictText(MissionPlan p) => p.Verdict switch
    {
        Verdict.Have => "Have it",
        Verdict.Craft => "Craft",
        Verdict.Gather => "Gather",
        Verdict.Buy => p.Mission.IsProvisioning && p.CanGather ? "Buy (cheap)" : "Buy",
        Verdict.Skipped => p.Mission.Done ? "Handed in" : "Skipped",
        _ => "No route",
    };

    private static string Gil(int? g) => g == null ? "-" : $"{g:N0}";

    private const ImGuiTableFlags TableFlags =
        ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.ScrollY;

    /// <summary>Missions whose steps are shown under their row, by class.</summary>
    private readonly HashSet<uint> expanded = new();

    private void DrawMissions(Plan plan)
    {
        var ticked = plan.Missions.Count(p => p.Verdict != Verdict.Skipped);
        var open_ = plan.Missions.Count(p => !p.Mission.Done);
        expanded.RemoveWhere(job => !plan.Missions.Any(p => p.Mission.ClassJobId == job && p.Steps.Count > 0));
        if (ImGui.SmallButton("Tick all")) SetSkipped(plan, false);
        ImGui.SameLine();
        if (ImGui.SmallButton("Untick all")) SetSkipped(plan, true);
        ImGui.SameLine();
        if (ImGui.SmallButton(expanded.Count > 0 ? "Collapse all" : "Expand all"))
        {
            if (expanded.Count > 0) expanded.Clear();
            else foreach (var p in plan.Missions.Where(p => p.Steps.Count > 0)) expanded.Add(p.Mission.ClassJobId);
        }
        ImGui.SameLine();
        ImGui.TextDisabled($"Doing {ticked} of {open_}{(open_ < plan.Missions.Count ? $" left ({plan.Missions.Count - open_} handed in)" : "")}. Tick the ones you want; unticked ones show what they'd add. Click an item to see what to buy for it.");

        var height = ImGui.GetContentRegionAvail().Y - ImGui.GetTextLineHeightWithSpacing() * 2;
        using (var table = ImRaii.Table("missions", 8, TableFlags, new Vector2(0, height)))
        {
            if (!table) return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("##do");
            ImGui.TableSetupColumn("Job");
            ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Have");
            ImGui.TableSetupColumn("Buy it");
            ImGui.TableSetupColumn("Mats");
            ImGui.TableSetupColumn("Do");
            ImGui.TableSetupColumn("");
            ImGui.TableHeadersRow();

            foreach (var p in plan.Missions)
            {
                using var id = ImRaii.PushId((int)p.Mission.ClassJobId);
                var m = p.Mission;
                var skipped = p.Verdict == Verdict.Skipped;
                var q = skipped ? p.IfTicked ?? p : p; // unticked rows still show what they'd cost, greyed
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                if (m.Done)
                {
                    ImGui.TextColored(ImGuiColors.HealerGreen, "Done");
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Handed in: it's gone from the game's list. Right-click if it isn't.");
                }
                else
                {
                    var doIt = !skipped;
                    if (ImGui.Checkbox("##tick", ref doIt))
                    {
                        m.Skipped = !doIt;
                        plugin.Configuration.Save();
                        plugin.Refresh();
                    }
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip((doIt ? "Doing this one. Untick to leave it out." : "Skipping this one. Tick to plan it.") + " Right-click to mark it handed in.");
                }
                using (var popup = ImRaii.ContextPopupItem("donemenu"))
                    if (popup.Success && ImGui.Selectable(m.Done ? "Not handed in yet" : "Mark as handed in"))
                    {
                        m.Done = !m.Done;
                        m.DoneOverridden = !m.Done;
                        plugin.Configuration.Save();
                        plugin.Refresh();
                    }

                var dim = ImRaii.PushColor(ImGuiCol.Text, ImGuiColors.DalamudGrey3, skipped);

                ImGui.TableNextColumn();
                var level = p.JobLevel > 0 ? p.JobLevel.ToString() : "locked";
                ImGui.TextUnformatted($"{GameData.JobAbbreviation(m.ClassJobId)} {level}");

                ImGui.TableNextColumn();
                var open = expanded.Contains(m.ClassJobId);
                var hasSteps = p.Steps.Count > 0 && !skipped;
                var label = $"{(hasSteps ? open ? "v " : "> " : "  ")}{GameData.ItemName(m.ItemId)} x{m.Quantity}";
                if (ImGui.Selectable(label, false, ImGuiSelectableFlags.None, new Vector2(ImGui.CalcTextSize(label).X, 0)) && hasSteps)
                {
                    if (open) expanded.Remove(m.ClassJobId);
                    else expanded.Add(m.ClassJobId);
                }
                if (ImGui.IsItemHovered())
                {
                    var tip = hasSteps ? "Click to show or hide what to do for it." : "";
                    if (m.Seals > 0) tip += (tip == "" ? "" : "\n") + $"{m.Seals:N0} seals, {m.Exp:N0} exp each (double for HQ)";
                    if (tip != "") ImGui.SetTooltip(tip);
                }
                if (m.Bonus)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudYellow, "★");
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Bonus: extra rewards today.");
                }

                ImGui.TableNextColumn();
                var haveColour = p.Held >= m.Quantity ? ImGuiColors.HealerGreen : ImGuiColors.DalamudWhite;
                if (!m.Done) ImGui.TextColored(skipped ? ImGuiColors.DalamudGrey3 : haveColour, $"{p.Held}/{m.Quantity}");
                if (p.HeldHq > 0 && ImGui.IsItemHovered()) ImGui.SetTooltip($"{p.HeldHq} HQ");

                ImGui.TableNextColumn();
                if (q.Needed > 0 && !m.Done)
                {
                    ImGui.TextUnformatted(Gil(q.BuyCost) + (q.BuyIsNq ? " NQ" : ""));
                    if (q.BuyIsNq && ImGui.IsItemHovered()) ImGui.SetTooltip("Not enough HQ is listed, so this is the price for NQ.");
                }

                ImGui.TableNextColumn();
                if (q.Needed > 0 && q.CanCraft && !m.Done)
                {
                    ImGui.TextUnformatted(Gil(q.CraftCost));
                    if (q.SubCrafts > 0)
                    {
                        ImGui.SameLine(0, 2);
                        ImGui.TextColored(skipped ? ImGuiColors.DalamudGrey3 : ImGuiColors.TankBlue, $"+{q.SubCrafts}");
                        if (ImGui.IsItemHovered())
                            ImGui.SetTooltip($"Includes making {q.SubCrafts} of the materials yourself, where that's cheaper than buying them." + (skipped ? "" : " Click the item to see them."));
                    }
                }

                ImGui.TableNextColumn();
                if (skipped && p.IfTicked is { } t)
                {
                    ImGui.TextColored(ImGuiColors.DalamudGrey3, $"Would {VerdictText(t).ToLowerInvariant()}" + (t.Cost is > 0 ? $", +{Gil(t.Cost)}" : ""));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Unticked. Tick it to add it: this is what it would add on top of the ones you've ticked.");
                }
                else
                {
                    ImGui.TextColored(skipped ? ImGuiColors.DalamudGrey3 : VerdictColour(p.Verdict), VerdictText(p));
                    if (ImGui.IsItemHovered()) DrawPlanTooltip(p);
                }

                ImGui.TableNextColumn();
                if (!skipped) DrawActions(p);

                dim.Dispose();
                if (open && hasSteps) DrawStepRows(p);
            }
        }

        var doing = plan.Missions.Where(p => p.Verdict != Verdict.Skipped).ToList();
        var cost = doing.Sum(p => p.Cost ?? 0);
        var seals = doing.Where(p => p.Mission.Seals > 0).Sum(p => p.Mission.Seals);
        var perSeal = seals > 0 && cost > 0 ? $", about {cost / (double)seals:N1} gil per seal" : "";
        ImGui.TextUnformatted($"The ticked missions cost about {cost:N0} gil{(seals > 0 ? $" for {seals:N0} seals" : "")}{perSeal}.");
    }

    private void SetSkipped(Plan plan, bool skipped)
    {
        foreach (var p in plan.Missions) p.Mission.Skipped = skipped;
        plugin.Configuration.Save();
        plugin.Refresh();
    }

    /// <summary>
    /// The mission's steps as a tree under its row: each craft with its materials indented beneath it, and for
    /// each material whether you use what you have, buy it (and what that adds to the shopping list), gather or craft it.
    /// </summary>
    private static void DrawStepRows(MissionPlan p)
    {
        var buys = p.Steps.Where(s => s.Kind == StepKind.Buy).ToList();
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(2);
        ImGui.TextColored(ImGuiColors.DalamudOrange, buys.Count == 0
            ? "    Nothing to buy for this one."
            : $"    To buy for this one: {string.Join(", ", buys.GroupBy(b => b.ItemId).Select(g => $"{GameData.ItemName(g.Key)} x{g.Sum(b => b.Quantity)}"))}");

        var i = 0;
        foreach (var s in p.Steps)
        {
            using var id = ImRaii.PushId($"step{i++}");
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(2);
            var indent = new string(' ', 4 + s.Depth * 4);
            var name = GameData.ItemName(s.ItemId);
            var (text, colour) = s.Kind switch
            {
                StepKind.Craft => ($"{indent}Craft {name} x{s.Quantity} ({GameData.JobAbbreviation(s.Recipe!.ClassJobId)})", ImGuiColors.TankBlue),
                StepKind.Buy => ($"{indent}Buy {name} x{s.Quantity}{(s.Hq ? " (HQ)" : "")}", ImGuiColors.DalamudOrange),
                StepKind.Gather => ($"{indent}Gather {name} x{s.Quantity}", ImGuiColors.ParsedGold),
                _ => ($"{indent}Use {s.Quantity} {name} you have", ImGuiColors.HealerGreen),
            };
            ImGui.TextColored(colour, text);

            if (s.Kind == StepKind.Buy)
            {
                ImGui.TableSetColumnIndex(4);
                ImGui.TextUnformatted(s.Cost == 0 ? "shared" : Gil(s.Cost));
                if (s.Cost == 0 && ImGui.IsItemHovered()) ImGui.SetTooltip("Covered by a stack another mission already buys.");
                ImGui.TableSetColumnIndex(7);
                if (ImGui.SmallButton("Market")) Handoff.Market(s.ItemId, s.Hq);
            }
            else if (s.Kind == StepKind.Gather && Handoff.GatherBuddyLoaded)
            {
                ImGui.TableSetColumnIndex(7);
                if (ImGui.SmallButton("Gather")) Handoff.Gather(s.ItemId);
            }
        }
    }

    private static void DrawPlanTooltip(MissionPlan p)
    {
        using var tip = ImRaii.Tooltip();
        ImGui.TextUnformatted(p.Why);
        if (p.Steps.Count == 0) return;
        ImGui.Separator();
        foreach (var s in p.Steps)
        {
            var name = GameData.ItemName(s.ItemId);
            ImGui.TextUnformatted(s.Kind switch
            {
                StepKind.Use => $"Use {s.Quantity} {name} you have",
                StepKind.Buy when s.Cost == 0 => $"Buy {s.Quantity} {name}: covered by a stack on the shopping list",
                StepKind.Buy => $"Buy {s.Quantity} {name}{(s.Hq ? " (HQ)" : "")}: {Gil(s.Cost)} gil",
                StepKind.Gather => $"Gather {s.Quantity} {name}",
                StepKind.Craft => $"Craft {name} x{s.Quantity} ({GameData.JobAbbreviation(s.Recipe!.ClassJobId)})",
                _ => name,
            });
        }
    }

    private void DrawActions(MissionPlan p)
    {
        var m = p.Mission;
        if (p.Verdict == Verdict.Have) return;

        if (p.Verdict == Verdict.Craft && p.Recipe != null)
        {
            var crafts = (int)Math.Ceiling(p.Needed / (double)p.Recipe.Yield);
            using (ImRaii.Disabled(!Handoff.ArtisanLoaded))
                if (ImGui.SmallButton("Craft")) CraftFromBags.Start([(p.Recipe, crafts)], plugin.Plan!, StorageFor());
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(!Handoff.ArtisanLoaded ? "Needs Artisan."
                    : "Ask Artisan to make it. Any material you're short of that you can craft is made first, from what's in your bags. "
                      + "Chat says what it'll make and anything still missing.");
            ImGui.SameLine();
            if (ImGui.SmallButton("Recipe")) Handoff.OpenRecipe(p.Recipe);
            ImGui.SameLine();
        }

        if (p.Verdict == Verdict.Gather || (m.IsProvisioning && p.CanGather))
        {
            using (ImRaii.Disabled(!Handoff.GatherBuddyLoaded))
                if (ImGui.SmallButton("Gather")) Handoff.Gather(m.ItemId);
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(Handoff.GatherBuddyLoaded ? "Ask GatherBuddy where to find it." : "Needs GatherBuddy.");
            ImGui.SameLine();
        }

        if (GameData.IsMarketable(m.ItemId))
        {
            if (ImGui.SmallButton("Market")) Handoff.Market(m.ItemId, !m.IsProvisioning && GameData.CanBeHq(m.ItemId));
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Copy the name and post a link in chat, for the market board.");
        }
    }

    /// <summary>"99 at 50 (Phoenix)" for each listing, cheapest first.</summary>
    private static string Listings(Purchase p) =>
        string.Join(", ", p.Listings.OrderBy(l => l.PricePerUnit).Select(l => l.World == Price.VendorWorld
            ? $"{l.Quantity} from an NPC vendor at {l.PricePerUnit:N0} each"
            : $"{l.Quantity}{(l.Hq ? " HQ" : "")} at {l.PricePerUnit:N0}{(l.World == "" ? "" : $" ({l.World})")}"));

    private void DrawShopping(Plan plan)
    {
        if (plan.FromStorage.Count > 0)
        {
            ImGui.TextColored(ImGuiColors.DalamudOrange, "Take these out first (crafting and turn-ins only use your bags):");
            using (ImRaii.PushIndent())
                foreach (var s in plan.FromStorage)
                    ImGui.TextUnformatted($"{GameData.ItemName(s.ItemId)} x{s.Quantity}" + (s.Where == "" ? "" : $": {s.Where}"));
            ImGui.Spacing();
        }
        if (plan.Shopping.Count == 0)
        {
            ImGui.TextWrapped("Nothing to buy.");
            return;
        }

        var open = plan.Missions.Count(p => !p.Mission.Done);
        var skipped = plan.Missions.Count(p => p.Mission.Skipped && !p.Mission.Done);
        if (skipped > 0)
            ImGui.TextDisabled($"Only for the missions you've ticked ({open - skipped} of the {open} left).");
        var toCheck = plan.Shopping.Count(s => !s.Live);
        if (toCheck > 0 && BoardCheck.BoardOpen)
        {
            var next = BoardCheck.Next(plan.Shopping.Where(s => !s.Live).Select(s => s.ItemId))!.Value;
            if (ImGui.Button($"Check next: {GameData.ItemName(next)}###checknext"))
                BoardCheck.Pick(next);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Copies the name: paste it into the board's search (Ctrl+V) and open the item. The plan redoes itself from its listings.");
            ImGui.SameLine();
            ImGui.TextColored(ImGuiColors.DalamudYellow, $"{toCheck} left to check");
        }
        else if (toCheck > 0)
            ImGui.TextColored(ImGuiColors.DalamudYellow,
                $"At a market board? Open it and use Check next ({toCheck} left): the plan redoes itself from the board's own listings.");
        else
            ImGui.TextColored(ImGuiColors.HealerGreen, "Every price is checked (at the market board, or a fixed vendor price).");

        var height = ImGui.GetContentRegionAvail().Y - ImGui.GetTextLineHeightWithSpacing() * 2;
        using (var table = ImRaii.Table("shopping", 6, TableFlags, new Vector2(0, height)))
        {
            if (!table) return;
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn("Item");
            ImGui.TableSetupColumn("Need");
            ImGui.TableSetupColumn("Buy these listings", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("Cost");
            ImGui.TableSetupColumn("Prices");
            ImGui.TableSetupColumn("");
            ImGui.TableHeadersRow();

            var i = 0;
            foreach (var s in plan.Shopping)
            {
                using var id = ImRaii.PushId(i++);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(GameData.ItemName(s.ItemId) + (s.Hq ? " (HQ)" : ""));
                if (s.YouCanGather)
                {
                    ImGui.SameLine();
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "or gather");
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(s.Quantity.ToString());
                ImGui.TableNextColumn();
                if (s.Purchase is { } p)
                    ImGui.TextWrapped(Listings(p) + (p.Spare > 0 ? $"  ({p.Spare} spare)" : ""));
                else
                    ImGui.TextColored(ImGuiColors.DalamudGrey, "not enough listed");
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(Gil(s.Purchase?.Cost));
                ImGui.TableNextColumn();
                if (s.Purchase is { Listings.Count: > 0 } vp && vp.Listings.All(l => l.World == Price.VendorWorld))
                    ImGui.TextColored(ImGuiColors.HealerGreen, "vendor");
                else if (s.Live)
                {
                    var ago = Math.Max(0, (int)(DateTime.UtcNow - s.PricedUtc).TotalMinutes);
                    ImGui.TextColored(ImGuiColors.HealerGreen, ago == 0 ? "board, now" : $"board, {ago}m ago");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(plugin.Configuration.PriceScope == PriceScope.DataCenter
                            ? "Your world's listings are from the market board, with its own tax. Other worlds' are from Universalis."
                            : "From the listings you opened at the market board, with its own tax.");
                }
                else
                {
                    ImGui.TextColored(ImGuiColors.DalamudYellow, "check");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("From Universalis, which can be out of date. Open this item at a market board to use its live listings. "
                            + "(If the board has none listed, it stays marked check.)");
                }
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("Market")) Handoff.Market(s.ItemId, s.Hq);
                if (s.YouCanGather && Handoff.GatherBuddyLoaded)
                {
                    ImGui.SameLine();
                    if (ImGui.SmallButton("Gather")) Handoff.Gather(s.ItemId);
                }
            }
        }
        ImGui.TextUnformatted($"Total: {plan.ShoppingTotal:N0} gil with tax. Listings are bought whole: each shows how many, at what price each.");
    }

    private CharacterData? StorageFor() => plugin.Configuration.CountRetainers ? plugin.Character() : null;

    private void DrawCrafting(Plan plan)
    {
        if (plan.Crafting.Count == 0)
        {
            ImGui.TextWrapped("Nothing to craft.");
            return;
        }

        using (ImRaii.Disabled(!Handoff.ArtisanLoaded))
            if (ImGui.Button("Craft everything with Artisan"))
                CraftFromBags.Start(plan.Crafting.Where(c => c.ForMission).Select(c => (c.Recipe, c.Crafts)), plan, StorageFor());
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(Handoff.ArtisanLoaded
                ? "Makes every mission item, crafting any material you're short of first, from what's in your bags. Buy and gather the rest first."
                : "Needs Artisan.");
        ImGui.TextDisabled("Materials first, then the mission items.");

        var i = 0;
        foreach (var c in plan.Crafting)
        {
            using var id = ImRaii.PushId(i++);
            using (ImRaii.Disabled(!Handoff.ArtisanLoaded))
                if (ImGui.SmallButton("Craft")) CraftFromBags.Start([(c.Recipe, c.Crafts)], plan, StorageFor());
            ImGui.SameLine();
            if (ImGui.SmallButton("Recipe")) Handoff.OpenRecipe(c.Recipe);
            ImGui.SameLine();
            var yield = c.Recipe.Yield > 1 ? $" (makes {c.Crafts * c.Recipe.Yield})" : "";
            ImGui.TextUnformatted($"{GameData.ItemName(c.Recipe.ItemId)} x{c.Crafts}{yield}, {GameData.JobAbbreviation(c.Recipe.ClassJobId)}{(c.ForMission ? "" : "  (material)")}");
        }
    }

    private static void DrawGathering(Plan plan)
    {
        if (plan.Gathering.Count == 0)
        {
            ImGui.TextWrapped("Nothing to gather.");
            return;
        }

        var i = 0;
        foreach (var g in plan.Gathering)
        {
            using var id = ImRaii.PushId(i++);
            using (ImRaii.Disabled(!Handoff.GatherBuddyLoaded))
                if (ImGui.SmallButton("Gather")) Handoff.Gather(g.ItemId);
            ImGui.SameLine();
            var job = g.Kind == GatherKind.None ? "" : $" ({GameData.JobAbbreviation(GameData.GathererJob(g.Kind))})";
            ImGui.TextUnformatted($"{GameData.ItemName(g.ItemId)} x{g.Quantity}{job}");
        }
    }
}
