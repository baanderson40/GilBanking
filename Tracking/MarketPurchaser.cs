using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace GilBanking.Tracking;

/// <summary>
/// Moves an alt to the main's world with Lifestream, finds the transfer's item on the Market Board, checks that the
/// listing belongs to one of the main's retainers, confirms the purchase and sends the alt home again.
/// The matching listing row is selected with the same ItemSearchResult callback GatherBuddyEvolved uses, and the
/// game's own prompt is confirmed (or cancelled) only after the live listing is verified again.
/// Window names and callback numbers were observed in the game client and are not documented.
/// Recheck them in game after each patch.
/// </summary>
internal sealed unsafe class MarketPurchaser : IDisposable
{
    private const string SearchAddon = "ItemSearch";
    private const string ResultAddon = "ItemSearchResult";
    private const string PromptAddon = "SelectYesno";
    private const int SearchRowCallback = 5; // ItemSearch: 5, row
    private const int ConfirmCallback = 0;   // SelectYesno: OK
    private const int CancelCallback = 1;    // SelectYesno: cancel
    private const int SelectListingCallback = 2; // ItemSearchResult: 2, row (opens the purchase prompt)
    private const int CloseCallback = -1;
    private const int MaxRows = 100;

    private enum Step { Idle, Travel, OpenBoard, Search, WaitResults, WaitClick, Settle, GoHome }

    private sealed record Job(GilTransfer Transfer, uint MainWorld, string MainWorldName, uint HomeWorld, HashSet<ulong> Retainers,
        HashSet<ulong> Owners);

    private readonly IFramework framework;
    private readonly IGameGui gui;
    private readonly ICondition condition;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IDataManager data;
    private readonly IObjectTable objects;
    private readonly Ledger ledger;
    private readonly Func<string?> currentCharacter;

    private Job? job;
    private Step step;
    private DateTime stepStarted;
    private DateTime nextAction;
    private bool actionSent;
    private string signature = "";
    private int stableSamples;
    private DateTime stableSince;
    private int scrolledRow = -1;
    private int selectedRow = -1;
    private long baselineGil;
    private int baselineItems;
    /// <summary>Gil the character must keep after a purchase. Set by the plugin from the keep settings.</summary>
    internal Func<string, long> KeepFloor { get; set; } = _ => 0;

    private ulong expectedCost;
    private ulong expectedPrice;
    private ulong expectedTax;

    public string Status { get; private set; } = "";
    public bool StatusOk { get; private set; }
    public bool Busy => job != null;

    /// <summary>Result of the last run: true when bought and back home, false when it stopped, null while running.</summary>
    public bool? LastSucceeded { get; private set; }

    /// <summary>True when the last run clicked buy but couldn't verify the result.</summary>
    public bool Uncertain { get; private set; }

    public MarketPurchaser(IFramework framework, IGameGui gui, ICondition condition, IDalamudPluginInterface pluginInterface,
        IDataManager data, IObjectTable objects, Ledger ledger, Func<string?> currentCharacter)
    {
        this.framework = framework;
        this.gui = gui;
        this.condition = condition;
        this.pluginInterface = pluginInterface;
        this.data = data;
        this.objects = objects;
        this.ledger = ledger;
        this.currentCharacter = currentCharacter;
        framework.Update += OnUpdate;
    }

    // ---------- Pure helpers (tested offline) ----------

    /// <summary>True when a board listing is the planned one: same item, quality, one unit, exact price and one of the main's.</summary>
    internal static bool ListingMatches(uint itemId, bool hq, uint quantity, uint unitPrice, ulong retainerId, ulong ownerId,
        GilTransfer transfer, IReadOnlySet<ulong> retainers, IReadOnlySet<ulong> owners)
    {
        if (itemId != transfer.ItemId || hq || quantity != transfer.Quantity || unitPrice != transfer.UnitPrice) return false;
        return retainerId != 0 && retainers.Contains(retainerId) || ownerId != 0 && owners.Contains(ownerId);
    }

    /// <summary>Total the board charges for a listing, including tax.</summary>
    internal static ulong Cost(uint unitPrice, uint quantity, uint tax) => (ulong)unitPrice * quantity + tax;

    /// <summary>True when the wallet and bag changes show exactly the planned purchase, with or without the listed tax.</summary>
    internal static bool Settled(long gilBefore, long gilNow, int itemsBefore, int itemsNow, ulong price, ulong tax, int quantity)
    {
        var spent = gilBefore - gilNow;
        return (spent == (long)price || spent == (long)(price + tax)) && itemsNow - itemsBefore == quantity;
    }

    /// <summary>Splits "Name@World" and returns the world part.</summary>
    internal static string? WorldOfKey(string? key)
    {
        var at = key?.LastIndexOf('@') ?? -1;
        return key != null && at > 0 && at < key.Length - 1 ? key[(at + 1)..] : null;
    }

    // ---------- Preconditions ----------

    /// <summary>Returns why the transfer can't be bought now, or null when it can.</summary>
    internal string? Check(GilTransfer transfer)
    {
        if (job != null) return L.T("buyer.busy");
        if (transfer.ListedUtc == null) return L.T("buyer.notListed");
        if (transfer.PurchaseEntryId != null) return L.T("buyer.alreadyBought");
        if (transfer.SaleEntryId != null) return L.T("lister.alreadySold");
        if (currentCharacter() != transfer.From) return L.F("buyer.notAlt", transfer.From);
        if (!Ready()) return L.T("buyer.notReady");
        if (Unit(SearchAddon) != null || Unit(ResultAddon) != null) return L.T("buyer.boardOpen");
        var (retainers, owners) = Sellers(transfer.To);
        if (retainers.Count == 0 && owners.Count == 0) return L.F("buyer.noRetainers", transfer.To);
        var mainWorld = WorldId(WorldOfKey(transfer.To));
        if (mainWorld == 0) return L.T("buyer.noWorld");
        var inventory = InventoryManager.Instance();
        if (inventory == null || (long)inventory->GetGil() < transfer.BuyerCost) return L.T("buyer.noGil");
        if (!LifestreamReady(out var problem)) return problem;
        if (objects.LocalPlayer?.CurrentWorld.RowId != mainWorld)
        {
            var name = WorldOfKey(transfer.To)!;
            var same = pluginInterface.GetIpcSubscriber<string, bool>("Lifestream.CanVisitSameDC");
            var cross = pluginInterface.GetIpcSubscriber<string, bool>("Lifestream.CanVisitCrossDC");
            if (!same.InvokeFunc(name) && !cross.InvokeFunc(name)) return L.F("buyer.cannotVisit", name);
        }
        return null;
    }

    private bool LifestreamReady(out string problem)
    {
        problem = "";
        try
        {
            var busy = pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy");
            var change = pluginInterface.GetIpcSubscriber<uint, bool>("Lifestream.ChangeWorldById");
            var same = pluginInterface.GetIpcSubscriber<string, bool>("Lifestream.CanVisitSameDC");
            var cross = pluginInterface.GetIpcSubscriber<string, bool>("Lifestream.CanVisitCrossDC");
            var command = pluginInterface.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand");
            var abort = pluginInterface.GetIpcSubscriber<object>("Lifestream.Abort");
            if (!busy.HasFunction || !change.HasFunction || !same.HasFunction || !cross.HasFunction ||
                !command.HasAction || !abort.HasAction)
            {
                problem = L.T("buyer.lifestreamMissing");
                return false;
            }
            if (busy.InvokeFunc())
            {
                problem = L.T("buyer.lifestreamBusy");
                return false;
            }
            return true;
        }
        catch
        {
            problem = L.T("buyer.lifestreamMissing");
            return false;
        }
    }

    private bool Ready() => objects.LocalPlayer != null && Unit(PromptAddon) == null;

    private (HashSet<ulong> Retainers, HashSet<ulong> Owners) Sellers(string main)
    {
        var retainers = new HashSet<ulong>();
        var owners = new HashSet<ulong>();
        foreach (var snapshot in ledger.RetainerMarketSnapshots().Where(s => s.Character == main))
        {
            if (snapshot.RetainerId != 0) retainers.Add(snapshot.RetainerId);
            if (snapshot.CharacterId != 0) owners.Add(snapshot.CharacterId);
        }
        return (retainers, owners);
    }

    private readonly Dictionary<string, uint> worldIds = new(StringComparer.OrdinalIgnoreCase);

    private uint WorldId(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return 0;
        if (worldIds.TryGetValue(name, out var cached)) return cached;
        var found = FindWorld(name);
        if (found != 0) worldIds[name] = found;
        return found;
    }

    private uint FindWorld(string name)
    {
        var sheet = data.GetExcelSheet<World>();
        if (sheet == null) return 0;
        foreach (var world in sheet)
            if (world.IsPublic && string.Equals(world.Name.ExtractText(), name, StringComparison.OrdinalIgnoreCase))
                return world.RowId;
        return 0;
    }

    // ---------- Run ----------

    public bool Start(GilTransfer transfer)
    {
        var problem = Check(transfer);
        if (problem != null)
        {
            Report(problem, false);
            return false;
        }

        var player = objects.LocalPlayer!;
        var (retainers, owners) = Sellers(transfer.To);
        job = new Job(transfer, WorldId(WorldOfKey(transfer.To)), WorldOfKey(transfer.To) ?? "", player.HomeWorld.RowId, retainers, owners);
        LastSucceeded = null;
        Uncertain = false;
        combinedSent = false;
        boardCommands = 0;
        lastBoardCommand = DateTime.MinValue;
        Begin(Step.Travel);
        Report(L.F("buyer.working", transfer.ItemName), true);
        return true;
    }

    public void Abort()
    {
        if (job == null) return;
        try { pluginInterface.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction(); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "GilBanking: Lifestream abort failed."); }
        Fail(L.T("lister.aborted"), closeBoard: true);
    }

    private void Begin(Step next)
    {
        Plugin.Log.Debug($"[Purchaser] step {step} -> {next}");
        step = next;
        stepStarted = DateTime.UtcNow;
        nextAction = DateTime.MinValue;
        actionSent = false;
        ResetStability();
    }

    private void ResetStability()
    {
        signature = "";
        stableSamples = 0;
        scrolledRow = -1;
    }

    private void OnUpdate(IFramework _)
    {
        if (job is not { } current) return;
        try
        {
            Tick(current);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "GilBanking: market purchase failed.");
            Fail(L.T("lister.error"), closeBoard: true);
        }
    }

    private TimeSpan Timeout() => step switch
    {
        Step.Travel => TimeSpan.FromMinutes(5),
        Step.GoHome => TimeSpan.FromMinutes(3),
        Step.OpenBoard => TimeSpan.FromSeconds(60),
        Step.WaitClick => TimeSpan.FromSeconds(15),
        Step.Settle => TimeSpan.FromSeconds(30),
        _ => TimeSpan.FromSeconds(20),
    };

    private void Tick(Job current)
    {
        var now = DateTime.UtcNow;
        var transfer = current.Transfer;
        if (objects.LocalPlayer == null) return; // loading screen, keep waiting
        if (currentCharacter() != transfer.From)
        {
            Fail(L.F("buyer.notAlt", transfer.From), closeBoard: false);
            return;
        }
        if (now - stepStarted > Timeout())
        {
            Uncertain = step == Step.Settle;
            Fail(L.T(step == Step.Settle ? "buyer.uncertain" : step == Step.WaitClick ? "buyer.noPrompt" : "lister.timeout"),
                closeBoard: step != Step.Settle);
            return;
        }
        if (now < nextAction) return;

        switch (step)
        {
            case Step.Travel: TickTravel(current, now); return;
            case Step.OpenBoard: TickOpenBoard(current, now); return;
            case Step.Search: TickSearch(current, now); return;
            case Step.WaitResults: TickResults(current, now); return;
            case Step.WaitClick: TickClick(current, now); return;
            case Step.Settle: TickSettle(current, now); return;
            case Step.GoHome: TickHome(current, now); return;
        }
    }

    private bool LifestreamBusy() => pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc();

    private bool combinedSent;
    private DateTime lastBoardCommand;
    private int boardCommands;

    private const int MaxBoardCommands = 3;
    private static readonly TimeSpan BoardCommandGap = TimeSpan.FromSeconds(10);

    /// <summary>True when the screen is loaded and the player is free, so a Lifestream shortcut can start.</summary>
    private bool PlayerFree()
    {
        if (objects.LocalPlayer == null) return false;
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return false;
        if (condition[ConditionFlag.Occupied] || condition[ConditionFlag.OccupiedInEvent] ||
            condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.OccupiedSummoningBell]) return false;
        return Unit("NowLoading") == null && Unit("FadeMiddle") == null;
    }

    private void SendLifestream(string command)
    {
        Plugin.Log.Information($"[Purchaser] Lifestream.ExecuteCommand(\"{command}\")");
        pluginInterface.GetIpcSubscriber<string, object>("Lifestream.ExecuteCommand").InvokeAction(command);
    }

    private void TickTravel(Job current, DateTime now)
    {
        var world = objects.LocalPlayer!.CurrentWorld.RowId;
        if (world == current.MainWorld && Unit(SearchAddon) != null)
        {
            Begin(Step.Search);
            return;
        }
        if (world == current.MainWorld)
        {
            // Arrived. The combined command opens the board itself once the screen is ready; wait for that first.
            if (LifestreamBusy()) return;
            Begin(Step.OpenBoard);
            lastBoardCommand = combinedSent ? now : DateTime.MinValue;
            boardCommands = 0;
            return;
        }
        if (LifestreamBusy() || actionSent) return;
        if (!PlayerFree()) return;

        // One command visits the world and then goes to the Market Board once the screen is ready (Lifestream: "<world> mb").
        SendLifestream($"{current.MainWorldName} mb");
        combinedSent = true;
        actionSent = true;
        Report(L.T("buyer.travelling"), true);
    }

    private void TickOpenBoard(Job current, DateTime now)
    {
        if (Unit(SearchAddon) != null)
        {
            Begin(Step.Search);
            return;
        }
        if (objects.LocalPlayer!.CurrentWorld.RowId != current.MainWorld)
        {
            Fail(L.T("buyer.worldChanged"), closeBoard: true);
            return;
        }
        if (LifestreamBusy())
        {
            lastBoardCommand = now; // Lifestream is working on it, so give it time
            return;
        }
        if (now - lastBoardCommand < BoardCommandGap || !PlayerFree()) return;
        if (boardCommands >= MaxBoardCommands) return; // the step timeout reports the failure

        // Lifestream ignores "mb" unless the player is interactable, so send it again if the board didn't open.
        boardCommands++;
        lastBoardCommand = now;
        Plugin.Log.Information($"[Purchaser] board didn't open; sending mb (attempt {boardCommands}/{MaxBoardCommands})");
        SendLifestream("mb");
        Report(L.T("buyer.toBoard"), true);
    }

    private void TickSearch(Job current, DateTime now)
    {
        var transfer = current.Transfer;
        if (objects.LocalPlayer!.CurrentWorld.RowId != current.MainWorld)
        {
            Fail(L.T("buyer.worldChanged"), closeBoard: true);
            return;
        }
        var unit = Unit(SearchAddon);
        if (unit == null) return;
        var search = (AddonItemSearch*)unit;
        if (search->SearchTextInput == null || search->ResultsList == null) return;
        var name = Items.NameOf(transfer.ItemId);
        if (string.IsNullOrWhiteSpace(name))
        {
            Fail(L.T("buyer.noName"), closeBoard: true);
            return;
        }

        var info = InfoModule.Instance();
        var catalog = (InfoProxyCatalogSearch*)(info == null ? null : info->GetInfoProxyById(InfoProxyId.CatalogSearch));
        if (catalog == null) return;
        if (!actionSent)
        {
            search->SearchTextInput->SetText(name);
            search->RunSearch();
            actionSent = true;
            nextAction = now + TimeSpan.FromMilliseconds(500);
            Report(L.F("buyer.searching", name), true);
            return;
        }

        if (!string.Equals(catalog->Query.ToString().Trim(), name, StringComparison.OrdinalIgnoreCase)) return;
        var list = search->ResultsList;
        var count = Math.Min((int)list->GetItemCount(), 20);
        if (count <= 0 || catalog->EntryCount == 0) return;

        var entries = (InfoProxyCatalogSearch.Entry*)((byte*)catalog + 0x90);
        var matching = new List<int>();
        for (var row = 0; row < count && row < catalog->EntryCount; row++)
        {
            var renderer = list->GetItemRenderer(row);
            if (renderer == null || renderer->ListItemIndex != row) return; // rows not all rendered yet
            if (entries[row].ItemId == transfer.ItemId) matching.Add(row);
        }
        if (matching.Count == 0) return;
        if (matching.Count > 1)
        {
            Fail(L.T("buyer.ambiguousItem"), closeBoard: true);
            return;
        }

        var key = $"{matching[0]}|{count}|{catalog->EntryCount}";
        if (!Stable(key, now, 3, TimeSpan.FromMilliseconds(250))) return;
        Fire(unit, SearchRowCallback, matching[0]);
        Begin(Step.WaitResults);
    }

    /// <summary>True once the same signature was seen the given number of times over the given time.</summary>
    private bool Stable(string value, DateTime now, int samples, TimeSpan time)
    {
        if (value != signature)
        {
            signature = value;
            stableSamples = 1;
            stableSince = now;
            return false;
        }
        stableSamples++;
        return stableSamples >= samples && now - stableSince >= time;
    }

    /// <summary>Reads the live listings of the open results window.</summary>
    private bool ReadListings(out MarketBoardListing* listings, out int rows, out AddonItemSearchResult* results, uint itemId)
    {
        listings = null;
        rows = 0;
        results = null;
        var unit = Unit(ResultAddon);
        if (unit == null) return false;
        results = (AddonItemSearchResult*)unit;
        if (results->Results == null) return false;
        var info = InfoModule.Instance();
        var proxy = (InfoProxyItemSearch*)(info == null ? null : info->GetInfoProxyById(InfoProxyId.ItemSearch));
        if (proxy == null || proxy->SearchItemId != itemId) return false;
        var count = (int)Math.Min(proxy->ListingCount, MaxRows);
        if (proxy->ListingCount > MaxRows || count <= 0) return false;
        rows = Math.Min((int)results->Results->GetItemCount(), count);
        if (rows < count) return false; // the list fills in batches; a partial list can't prove anything
        listings = (MarketBoardListing*)((byte*)proxy + 0x30);
        return true;
    }

    private void TickResults(Job current, DateTime now)
    {
        var transfer = current.Transfer;
        if (!ReadListings(out var listings, out var rows, out var results, transfer.ItemId)) return;

        var matches = new List<int>();
        var key = new System.Text.StringBuilder();
        for (var row = 0; row < rows; row++)
        {
            var listing = listings[row];
            if (listing.ListingId == 0 || listing.ItemId != transfer.ItemId || listing.Quantity == 0 || listing.UnitPrice == 0)
                return;
            key.Append(listing.ListingId).Append(':').Append(listing.UnitPrice).Append(';');
            if (ListingMatches(listing.ItemId, listing.IsHqItem, listing.Quantity, listing.UnitPrice, listing.RetainerId,
                    listing.ContentId, transfer, current.Retainers, current.Owners))
                matches.Add(row);
        }
        if (!Stable(key.ToString(), now, 3, TimeSpan.FromMilliseconds(250))) return;
        if (matches.Count == 0)
        {
            Fail(L.T("buyer.noListing"), closeBoard: true);
            return;
        }

        var target = matches[0];
        if (scrolledRow != target)
        {
            results->Results->ScrollToItem((short)target);
            scrolledRow = target;
            return; // give the list a frame to render the row
        }

        // Only select a row that is rendered and shows the same price and quantity as the live data.
        var renderer = results->Results->GetItemRenderer(target);
        var component = renderer == null || renderer->ComponentNode == null ? null : renderer->ComponentNode->Component;
        if (renderer == null || renderer->ListItemIndex != target || component == null) return;
        var chosen = listings[target];
        if (ParseDigits(ReadText(component->GetTextNodeById(5))) != chosen.UnitPrice ||
            ParseDigits(ReadText(component->GetTextNodeById(6))) != chosen.Quantity) return;

        Plugin.Log.Information($"[Purchaser] selecting row {target}: listing={chosen.ListingId} item={chosen.ItemId} " +
            $"qty={chosen.Quantity} unit={chosen.UnitPrice} tax={chosen.TotalTax} retainer={chosen.RetainerId} owner={chosen.ContentId} " +
            $"(rows={rows}, matches={matches.Count})");
        Report(L.F("buyer.selecting", transfer.ItemName, Ui.Gil(transfer.UnitPrice)), true);
        Fire((AtkUnitBase*)results, SelectListingCallback, target);
        Begin(Step.WaitClick);
        selectedRow = target;
    }

    private static uint ParseDigits(string? text)
    {
        ulong value = 0;
        foreach (var ch in text ?? "")
            if (ch is >= '0' and <= '9') value = Math.Min(uint.MaxValue, value * 10 + (ulong)(ch - '0'));
        return (uint)value;
    }

    private static string? ReadText(AtkTextNode* node)
    {
        if (node == null) return null;
        try { return node->NodeText.ToString(); }
        catch { return null; }
    }

    private void TickClick(Job current, DateTime now)
    {
        var transfer = current.Transfer;
        if (objects.LocalPlayer!.CurrentWorld.RowId != current.MainWorld)
        {
            Fail(L.T("buyer.worldChanged"), closeBoard: true);
            return;
        }
        if (Unit(ResultAddon) == null)
        {
            Fail(L.T("lister.windowClosed"), closeBoard: true);
            return;
        }
        var prompt = Unit(PromptAddon);
        if (prompt == null) return;

        var yesNo = (AddonSelectYesno*)prompt;
        if (yesNo->YesButton == null || !yesNo->YesButton->IsEnabled) return;
        if (!ReadListings(out var listings, out var rows, out var results, transfer.ItemId))
        {
            Fire(prompt, CancelCallback);
            Fail(L.T("buyer.refusedUnknown"), closeBoard: true);
            return;
        }

        var row = selectedRow; // the row this plugin selected, re-checked against the live data below
        var reason = row < 0 || row >= rows ? L.T("buyer.refusedUnknown") : null;
        MarketBoardListing live = default;
        if (reason == null)
        {
            live = listings[row];
            if (!ListingMatches(live.ItemId, live.IsHqItem, live.Quantity, live.UnitPrice, live.RetainerId, live.ContentId,
                    transfer, current.Retainers, current.Owners))
                reason = L.T("buyer.refusedSeller");
        }
        var cost = reason == null ? Cost(live.UnitPrice, live.Quantity, live.TotalTax) : 0;
        var inventory = InventoryManager.Instance();
        if (reason == null && (inventory == null || (ulong)inventory->GetGil() < cost)) reason = L.T("buyer.noGil");
        if (reason == null && (long)inventory->GetGil() - (long)cost < KeepFloor(transfer.From))
            reason = L.F("buyer.belowKeep", Ui.Gil(KeepFloor(transfer.From)));

        if (reason != null)
        {
            // Decline the prompt and stop. Nothing is retried.
            Fire(prompt, CancelCallback);
            Fail(reason, closeBoard: true);
            return;
        }

        Plugin.Log.Information($"[Purchaser] confirming purchase: row={row} listing={live.ListingId} cost={cost} gil={inventory->GetGil()}");
        baselineGil = inventory->GetGil();
        baselineItems = ItemCount(transfer.ItemId);
        expectedCost = cost;
        expectedPrice = (ulong)live.UnitPrice * live.Quantity;
        expectedTax = live.TotalTax;
        Fire(prompt, ConfirmCallback);
        Begin(Step.Settle);
        Report(L.T("buyer.confirming"), true);
    }

    private void TickSettle(Job current, DateTime now)
    {
        var transfer = current.Transfer;
        var inventory = InventoryManager.Instance();
        if (inventory == null) return;
        var spent = baselineGil - inventory->GetGil();
        var gained = ItemCount(transfer.ItemId) - baselineItems;
        if (spent == 0 && gained == 0) return;
        if (!Settled(baselineGil, inventory->GetGil(), baselineItems, ItemCount(transfer.ItemId), expectedPrice, expectedTax,
                transfer.Quantity))
            return; // wait for the other side to land; a timeout reports the result as uncertain

        CloseBoard();
        Plugin.Log.Information($"[Purchaser] purchase settled: spent {spent} gil, gil now {inventory->GetGil()} ({transfer.From})");
        ledger.HintPurchase(transfer.From, transfer.ItemId, transfer.ItemName, transfer.Quantity, spent);
        Report(L.F("buyer.bought", transfer.ItemName, Ui.Gil((long)expectedCost)), true);
        Begin(Step.GoHome);
    }

    private void TickHome(Job current, DateTime now)
    {
        if (LifestreamBusy()) return;
        var world = objects.LocalPlayer!.CurrentWorld.RowId;
        if (world == current.HomeWorld)
        {
            job = null;
            step = Step.Idle;
            LastSucceeded = true;
            Plugin.Log.Information($"[Purchaser] back home: gil now {InventoryManager.Instance()->GetGil()} ({current.Transfer.From})");
            Report(L.F("buyer.done", current.Transfer.ItemName), true);
            return;
        }
        if (actionSent) return;
        if (!pluginInterface.GetIpcSubscriber<uint, bool>("Lifestream.ChangeWorldById").InvokeFunc(current.HomeWorld))
        {
            Fail(L.T("buyer.homeRefused"), closeBoard: false);
            return;
        }
        actionSent = true;
    }

    private void Fail(string message, bool closeBoard)
    {
        if (closeBoard) CloseBoard();
        LastSucceeded = false;
        job = null;
        step = Step.Idle;
        Report(message, false);
    }

    private void Report(string message, bool ok)
    {
        Status = message;
        StatusOk = ok;
        Plugin.Log.Information($"[Purchaser] {(ok ? "status" : "problem")}: {message}");
    }

    // ---------- Game access ----------

    private AtkUnitBase* Unit(string name)
    {
        var unit = (AtkUnitBase*)gui.GetAddonByName(name).Address;
        return unit != null && unit->IsVisible ? unit : null;
    }

    private static int ItemCount(uint itemId)
    {
        var inventory = InventoryManager.Instance();
        return inventory == null ? 0 : inventory->GetInventoryItemCount(itemId);
    }

    private void CloseBoard()
    {
        var prompt = Unit(PromptAddon);
        if (prompt != null) Fire(prompt, CancelCallback);
        foreach (var name in new[] { "ItemDetail", ResultAddon, SearchAddon })
        {
            var unit = Unit(name);
            if (unit != null) Fire(unit, CloseCallback);
        }
    }

    private static void Fire(AtkUnitBase* unit, params int[] arguments) => RetainerLister.Fire(unit, arguments);

    public void Dispose() => framework.Update -= OnUpdate;
}
