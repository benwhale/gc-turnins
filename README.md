<img align="left" src="images/icon.png" width="80" height="80" alt="GC Turn-ins icon"/>

# GC Turn-ins

Today's Grand Company supply and provisioning missions, and the cheapest way to fill them.
<br clear="left"/>

A Dalamud plugin that remembers your daily Grand Company supply (crafter) and provisioning (gatherer) list. For each item it checks what you already hold, looks up market prices on [Universalis](https://universalis.app), and tells you whether to craft, gather or buy it. It hands the crafting and gathering over to Artisan and GatherBuddy, and gathers up a shopping list of the materials worth buying.

It never buys anything for you, and it never crafts or gathers anything by itself.

## Install

This plugin isn't on the official Dalamud plugin list. It's available from [benwhale's plugin repository](https://github.com/benwhale/dalamud-plugins): add that to Dalamud once, and after that this plugin installs and updates like any other.

You need [XIVLauncher](https://goatcorp.github.io/) with Dalamud (in-game plugins) enabled.

1. In game, type `/xlsettings` and open the **Experimental** tab.
2. Scroll past **Dev Plugin Locations** to **Custom Plugin Repositories**. If there's a warning, read it and accept it.
3. Paste this URL into the empty box, click **+**, and make sure **Enabled** is ticked:
   ```
   https://raw.githubusercontent.com/benwhale/dalamud-plugins/main/repo.json
   ```
4. Click **Save and Close**.
5. Type `/xlplugins`, search for **GC Turn-ins** and click **Install**.

[Artisan](https://github.com/PunishXIV/Artisan) and [GatherBuddy](https://github.com/Ottermandias/GatherBuddy) are optional. Without them, the Craft and Gather buttons are greyed out, and everything else still works.

## Using it

Type `/gcturnins`.

**Getting today's list.** The game only sends the list when you look at it, so do one of these once a day:

- Open **Timers** (Duty menu, or the hourglass on the server info bar), then **Grand Company Supply/Provisioning Missions**. This gives the eight supply items.
- Talk to your Grand Company's **personnel officer** and open the supply list. This gives the supply *and* the three provisioning items, with their seal and exp rewards.

The list is remembered until it changes, at 20:00 UTC each day.

**Today's missions** has one row per item. Untick the ones you're not doing today, and everything else only counts the ticked ones: the shopping list, the to-craft and to-gather lists, and the totals. Click an item to open up what to do for it, as a tree. Each craft has its materials indented beneath it, and each material says whether you use what you have, buy it (and what that adds to the shopping list), gather it or craft it. At the top is a one-line "To buy for this one" list.

| Column | What it shows |
| --- | --- |
| (tick) | Whether you're doing it today |
| Job | The class the mission is for and your level in it |
| Item | The item and how many are wanted. A ★ means a bonus item: extra rewards today |
| Have | How many you hold: bags, armoury chest, and (if turned on) retainers and the saddlebag |
| Buy it | What buying the missing ones costs on the market board, as whole listings with tax (live listings if you've opened the item at a board) |
| Mats | What the materials you're missing cost, if you can craft it. A blue **+2** means it includes making 2 of the materials yourself, because that's cheaper than buying them |
| Do | **Have it**, **Craft**, **Gather**, **Buy** or **Buy (cheap)**. Hover it for the reason and the full list of steps |

The buttons:

- **Craft** asks Artisan to make the item, including any materials the plan has you craft yourself. It makes them first, one recipe at a time, waiting for each to finish. Buy or gather the rest first.
- **Recipe** opens the game's crafting log at the recipe.
- **Gather** asks GatherBuddy where to find the item (`/gather`, or `/gatherfish` for fish).
- **Market** copies the item's name to your clipboard and posts a link in chat. Paste the name into the market board's search, or right-click the link and choose **Search for Item**.

At the bottom it adds up what doing every mission would cost, and how much gil per seal that works out to.

**Shopping list** adds up everything worth buying across all of today's missions: finished items to buy and materials for the ones you'll craft, minus what you already hold. For each item it shows how many you need, exactly which listings to buy (how many in each, the price each and, when pricing a whole data centre, the world) with any spare, and the cost. Items you could gather yourself are marked **or gather**.

**To craft** lists everything to make, materials first and then the mission items, with a button to have Artisan make the lot from top to bottom.

**To gather** lists the materials and items that nobody's selling but you can gather.

`/gcturnins config` opens the settings.

## How it decides

- **Supply (crafter) items:** if you can craft it with the mission's class, it adds up the materials you don't have. For a material it uses the cheaper of buying it or crafting it from its own materials with any crafter you've levelled (up to four levels down). Extra items from a craft that makes several count towards later missions. It then picks crafting if that's no dearer than buying the finished item. When buying finished items, it prices HQ (double seals and exp) unless you turn that off.
- **Provisioning (gatherer) items:** gather it, unless buying costs no more than your "cheap" limit (1,500 gil by default), or you can't gather it.
- Everything you hold is counted once across the whole list, so two missions never both count the same items.
- Market board listings can only be bought whole, so it prices the real purchase. It looks at the 20 cheapest listings on the world you're on (or every world on your data centre, in the settings), plus the 20 cheapest HQ listings for items you'd buy HQ, and finds the cheapest set that adds up to what you need. A small stack at a higher price can beat a big cheap one. It adds 5% tax, the most any city charges, and refreshes every 30 minutes.
- The shopping list buys each item once for the whole day's list. A mission's cost is what it adds to that list, so a stack bought for one mission can cover the next for nothing, and the missions' costs add up to the list's total.
- If those 20 listings don't add up to enough, it says **not enough listed** rather than guessing.

### Live prices at the market board

Universalis is only as fresh as the last person who uploaded to it. When you're at a market board, open the items on the shopping list that are marked **check**. Each time the game shows you an item's listings, GC Turn-ins uses them instead of Universalis and works the whole plan out again. That covers the shopping list, craft or buy, and which sub-materials to make. Those listings are what you can buy right there, with the board's own tax, and the item is then marked **board** with how long ago you looked. They're used for 30 minutes, or until you change world. If you price a whole data centre, the other worlds' listings still come from Universalis. A listing you buy is dropped, so the plan won't tell you to buy it again. An item with nothing listed at the board can't be confirmed this way: one you haven't opened before stays marked **check**, and one that has since sold out keeps the listings you last saw until they're 30 minutes old (press **Refresh prices** to drop them).

The plugin only listens to what the game shows you. It never sends a market board search or buys anything itself.

## Limits

- Retainers and the saddlebag are only readable while they're open, so their contents are remembered from the last time you opened each one.
- Provisioning items only show up after you've opened the supply list at the personnel officer; the Timers window doesn't show them in a way the plugin can read yet. `/gcturnins dump` writes the Timers window's values to `/xllog`, which helps work out where they are.
- Expert deliveries aren't included.

## Disclaimer

Using any third-party plugin is against the FINAL FANTASY XIV Terms of Service, and Square Enix has said that accounts using them can be suspended or banned. **You use these plugins at your own risk.**
