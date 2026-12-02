# Gil-Banking – gil and sales tracker for FFXIV (Dalamud)

A **tracking plugin** that only reads and analyses. There is **no automation**
(no auto-posting, no auto-buying, no simulated input).
Languages: English, Deutsch, Français (automatic from Dalamud's language, changeable in the settings).

## Features

- **Overview:** gil, retainer gil, total wealth, session plus/minus, revenue, expenses, profit,
  profit-per-day chart, wealth history
- **Sales:** searchable table of all sales/purchases, manual entries
- **Items:** per-item statistics (revenue, quantity, average prices, profit)
- **Retainers:** one card per retainer with gil, income in the chosen period and last income.
  Sale notices supply item names, quantities, and reported prices. When a recent balance increase matches the
  notices, the ledger counts the net payout once. Balance increases with no matching notices stay unitemized.
- **Retainer Market:** active listings and sale history in one tab. Select a retainer at the summoning bell
  to scan its listings; if the inventory is not ready, open the sell list. The first complete scan sets a baseline.
  Later scans can identify offline sales from missing listings and a uniquely matching net payout.
- **Universalis access:** one shared, throttled client for tooltips and deals (max. 2 requests at a time,
  pause after HTTP 429). Home-world prices use the light `aggregated` endpoint.
- **Deals:** finds items that are cheaper on another world than on your home world (Universalis), with profit
  after 5 % tax, margin and sales per day. Manual reload with a cooldown, only a few requests per scan.
- **Watchlist (in the Deals tab):** search items by name, set a wish price and quality; every reload checks the cheapest
  matching listing in your search range and highlights hits.
- **Offline price cache:** Universalis prices are also saved to a file; if Universalis is down, the last values are shown
  and marked as outdated. Storage folder and retention are selectable.
- **Own market board reading (Alpha, off by default):** while you browse a market board search, the visible price list is read
  (read-only, nothing clicked or uploaded) and the lowest price is stored with a time stamp. The tooltip shows whether your own
  observation is newer than Universalis. Storage folder selectable. Tip: also run the official Universalis plugin.
- **NPC shops and market board purchases:** game logs identify the items and quantities. NPC logs also provide
  the total; market board totals come from gil deductions. When individual prices can't be matched, the market
  purchases share one total, with the items shown in the row's tooltip. NPC sales still use gil changes and chat.
- **Expenses & other:** repairs, paid teleports, and other gil changes (quests, mail, trades, items …).
  Teleport tracking works without the Teleport window and records the gil actually deducted.
  Moves to/from retainers are recognised and ignored. Other gil is not part of revenue/profit.
- **Today:** the daily gil change survives relogs (it only resets on a new day).
- **Market price tooltip:** hovering an item shows prices from [Universalis](https://universalis.app)
  (lowest price NQ/HQ, averages, sales per day) or "Not tradable", plus your own average sale price.
  Price source selectable: own world, own data center, all of Europe or a custom world/DC/region.
  The home world is fixed (setting, or your character's home world) and does not change when you visit another world.
  For other sources it adds a block for your home world (NQ and HQ separately) and compares the quality of the
  hovered item: cheaper elsewhere, resale margin, or "you'd be the only seller".
  Results cached for 5 minutes.
- **Data protection:** option to never delete sales data (on by default) plus a daily backup of `ledger.json`.
- **Multiple characters:** filter per character or "All"
- **CSV export**
- Commands: `/gil`, `/gilbanking`, `/gilbanking settings`


## Install

In-game, open Dalamud settings (`/xlsettings`) → **Experimental** → **Custom Plugin Repositories**, then add:

https://raw.githubusercontent.com/Available5673/GilBanking/refs/heads/main/repo.json

Save, then open the plugin installer (`/xlplugins`) and search for **Gil-Banking**.

## Project layout

- `Tracking/` – reading the game: `GilTracker`, `ChatTracker`, `GilMessages`, `MarketReader`, `SalePricing`
- `Data/` – `Ledger`, `Models`, `Configuration` (stays in namespace `GilBanking`, Dalamud stores its type name), `MarketStore` (price cache, own market data)
- `Market/` – `Universalis` (shared client), `Deals`, `Worlds`, `Items`
- `Windows/` code lives in `Ui/` – `MainWindow`, `ItemTooltip`, `Ui`, `Loc`
- `Plugin.cs`, `GlobalUsings.cs` in the root
