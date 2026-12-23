using System;
using System.Linq;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GilBanking.Tracking;

/// <summary>
/// Lists the item of one consolidation transfer on the logged-in main's retainer, one listing per user click.
/// The window ids and callback numbers were observed in the game client, as Retainer Repricer uses them, and
/// are not documented. Recheck them in game after each patch. The alt's purchase is never automated.
/// </summary>
internal sealed unsafe class RetainerLister : IDisposable
{
    private const string SellListAddon = "RetainerSellList";
    private const string SellAddon = "RetainerSell";
    private const uint SellListCountNode = 19;
    private const uint SellItemNameNode = 7;
    private const uint SellPriceInputNode = 10;
    private const uint SellPriceTextNode = 5;
    private const int OpenSellCallback = 15; // InventoryGrid: 15, container, slot
    private const int SetPriceCallback = 2;  // RetainerSell: 2, price
    private const int SetQuantityCallback = 3; // RetainerSell: 3, quantity
    private const int QuantityValueIndex = 8;  // RetainerSell AtkValues[8] holds the quantity
    private const int ConfirmCallback = 0;   // RetainerSell: 0
    private const int CloseCallback = -1;
    private const int MaxListings = 20;

    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly string[] GridAddons =
        ["InventoryGrid", "InventoryGrid0", "InventoryGrid1", "InventoryGrid0E", "InventoryGrid1E"];

    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan VerifyTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ActionGap = TimeSpan.FromMilliseconds(400);

    private enum Step { Idle, OpenSell, WaitSell, WaitPrice, WaitQuantity, Verify }

    private sealed record Job(GilTransfer Transfer, int ListingsBefore);

    private readonly IFramework framework;
    private readonly IGameGui gui;
    private readonly Ledger ledger;
    private readonly Func<string?> currentCharacter;

    private Job? job;
    private Step step;
    private DateTime stepStarted;
    private DateTime nextAction;

    public string Status { get; private set; } = "";
    public bool StatusOk { get; private set; }
    public bool Busy => job != null;

    public RetainerLister(IFramework framework, IGameGui gui, Ledger ledger, Func<string?> currentCharacter)
    {
        this.framework = framework;
        this.gui = gui;
        this.ledger = ledger;
        this.currentCharacter = currentCharacter;
        framework.Update += OnUpdate;
    }

    // ---------- Pure helpers (tested offline) ----------

    /// <summary>Reads the number of listings from the sell list's "N/20" text.</summary>
    internal static (int? Listed, int? Max) ParseListed(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (null, null);
        var numbers = new System.Collections.Generic.List<int>();
        var current = -1;
        foreach (var ch in text)
        {
            if (ch is >= '0' and <= '9')
                current = Math.Min(1_000_000, (current < 0 ? 0 : current) * 10 + (ch - '0'));
            else if (current >= 0)
            {
                numbers.Add(current);
                current = -1;
            }
        }
        if (current >= 0) numbers.Add(current);
        return (numbers.Count > 0 ? numbers[0] : null, numbers.Count > 1 ? numbers[1] : null);
    }

    /// <summary>Reads a gil amount from the asking-price text, ignoring separators and game symbols.</summary>
    internal static long? ParsePrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        long value = 0;
        var any = false;
        foreach (var ch in text)
        {
            if (ch is < '0' or > '9') continue;
            any = true;
            value = Math.Min(long.MaxValue / 20, value * 10 + (ch - '0'));
        }
        return any ? value : null;
    }

    /// <summary>True when the sell window shows the planned item. Game symbols such as the HQ mark are ignored.</summary>
    internal static bool NameMatches(string? shown, string expected)
    {
        if (string.IsNullOrWhiteSpace(shown) || string.IsNullOrWhiteSpace(expected)) return false;
        static string Clean(string value) => new(value.Where(ch => ch < '' || ch > '').ToArray());
        return Clean(shown).Contains(Clean(expected).Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- Preconditions ----------

    /// <summary>Returns why the transfer can't be listed now, or null when it can.</summary>
    internal string? Check(GilTransfer transfer)
    {
        if (job != null) return L.T("lister.busy");
        if (transfer.ListedUtc != null) return L.T("lister.alreadyListed");
        if (transfer.SaleEntryId != null) return L.T("lister.alreadySold");
        if (currentCharacter() != transfer.To) return L.F("lister.notMain", transfer.To);
        if (Unit(SellListAddon) == null) return L.T("lister.noSellList");
        if (Unit(SellAddon) != null) return L.T("lister.sellOpen");

        var listed = ReadListed();
        if (listed == null) return L.T("lister.countUnreadable");
        if (listed.Value >= MaxListings) return L.T("lister.full");
        if (VisibleGrid() == null) return L.T("lister.noGrid");
        return FindSlot(transfer, out _, out _) ? null : L.F("lister.noItem", transfer.ItemName, transfer.Quantity);
    }

    private bool FindSlot(GilTransfer transfer, out int container, out int slot)
    {
        container = slot = -1;
        if (!Items.IsTradable(transfer.ItemId)) return false;
        var inventory = InventoryManager.Instance();
        if (inventory == null) return false;
        foreach (var type in Bags)
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded) continue;
            for (var i = 0; i < bag->Size; i++)
            {
                var item = bag->GetInventorySlot(i);
                if (item == null || item->GetBaseItemId() != transfer.ItemId || item->Quantity < transfer.Quantity || item->IsHighQuality()) continue;
                if (!item->IsCollectable() && item->GetSpiritbondOrCollectability() != 0) continue;
                container = (int)type;
                slot = i;
                return true;
            }
        }
        return false;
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

        job = new Job(transfer, CountListing(transfer));
        step = Step.OpenSell;
        stepStarted = DateTime.UtcNow;
        nextAction = DateTime.MinValue;
        Report(L.F("lister.working", transfer.ItemName), true);
        return true;
    }

    public void Abort()
    {
        if (job == null) return;
        Fail(L.T("lister.aborted"));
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
            Plugin.Log.Error(ex, "GilBanking: retainer listing failed.");
            Fail(L.T("lister.error"));
        }
    }

    private void Tick(Job current)
    {
        var now = DateTime.UtcNow;
        var transfer = current.Transfer;
        if (currentCharacter() != transfer.To) { Fail(L.F("lister.notMain", transfer.To)); return; }
        if (now - stepStarted > (step == Step.Verify ? VerifyTimeout : StepTimeout))
        {
            Fail(L.T(step == Step.Verify ? "lister.notVerified" : "lister.timeout"));
            return;
        }
        if (now < nextAction) return;

        switch (step)
        {
            case Step.OpenSell:
            {
                if (Unit(SellListAddon) == null) { Fail(L.T("lister.noSellList")); return; }
                var grid = VisibleGrid();
                if (grid == null) { Fail(L.T("lister.noGrid")); return; }
                if (!FindSlot(transfer, out var container, out var slot))
                {
                    Fail(L.F("lister.noItem", transfer.ItemName, transfer.Quantity));
                    return;
                }
                Fire(grid, OpenSellCallback, container, slot);
                Advance(Step.WaitSell, now);
                return;
            }
            case Step.WaitSell:
            {
                var sell = Unit(SellAddon);
                if (sell == null || !sell->IsReady) return;
                var name = ReadText(sell->GetTextNodeById(SellItemNameNode));
                if (string.IsNullOrWhiteSpace(name)) return;
                if (!NameMatches(name, transfer.ItemName))
                {
                    Fail(L.F("lister.wrongItem", name));
                    return;
                }
                Fire(sell, SetPriceCallback, (int)transfer.UnitPrice);
                Advance(Step.WaitPrice, now);
                return;
            }
            case Step.WaitPrice:
            {
                var sell = Unit(SellAddon);
                if (sell == null) { Fail(L.T("lister.windowClosed")); return; }
                if (ParsePrice(ReadPrice(sell)) != transfer.UnitPrice) return;
                var shown = ReadQuantity(sell);
                if (shown == null) return;
                if (shown != transfer.Quantity)
                {
                    // The window offers the whole stack; a smaller listing needs the quantity set as well.
                    Fire(sell, SetQuantityCallback, transfer.Quantity);
                    Advance(Step.WaitQuantity, now);
                    return;
                }
                Fire(sell, ConfirmCallback);
                Advance(Step.Verify, now);
                return;
            }
            case Step.WaitQuantity:
            {
                var sell = Unit(SellAddon);
                if (sell == null) { Fail(L.T("lister.windowClosed")); return; }
                if (ReadQuantity(sell) != transfer.Quantity || ParsePrice(ReadPrice(sell)) != transfer.UnitPrice) return;
                Fire(sell, ConfirmCallback);
                Advance(Step.Verify, now);
                return;
            }
            case Step.Verify:
            {
                if (Unit(SellAddon) != null) return;
                var listings = CountListing(transfer);
                if (listings < 0 || listings <= current.ListingsBefore) return;
                ledger.MarkTransferListed(transfer.Id, now);
                job = null;
                step = Step.Idle;
                Report(L.F("lister.done", transfer.ItemName, Ui.Gil(transfer.UnitPrice)), true);
                return;
            }
        }
    }

    private void Advance(Step next, DateTime now)
    {
        Plugin.Log.Debug($"[Lister] step {step} -> {next}");
        step = next;
        stepStarted = now;
        nextAction = now + ActionGap;
    }

    private void Fail(string message)
    {
        CloseSellWindow();
        job = null;
        step = Step.Idle;
        Report(message, false);
    }

    private void Report(string message, bool ok)
    {
        Status = message;
        StatusOk = ok;
        Plugin.Log.Information($"[Lister] {(ok ? "status" : "problem")}: {message}");
    }

    // ---------- Game access ----------

    private AtkUnitBase* Unit(string name)
    {
        var address = gui.GetAddonByName(name).Address;
        var unit = (AtkUnitBase*)address;
        return unit != null && unit->IsVisible ? unit : null;
    }

    private AtkUnitBase* VisibleGrid()
    {
        foreach (var name in GridAddons)
        {
            var unit = Unit(name);
            if (unit != null) return unit;
        }
        return null;
    }

    private int? ReadListed()
    {
        var list = Unit(SellListAddon);
        return ParseListed(ReadText(list == null ? null : list->GetTextNodeById(SellListCountNode))).Listed;
    }

    private static int? ReadQuantity(AtkUnitBase* sell)
    {
        if (sell->AtkValuesCount <= QuantityValueIndex) return null;
        var value = sell->AtkValues[QuantityValueIndex];
        return value.Type is AtkValueType.Int or AtkValueType.UInt ? value.Int : null;
    }

    private static string? ReadPrice(AtkUnitBase* sell)
    {
        var input = sell->GetComponentByNodeId(SellPriceInputNode);
        return input == null ? null : ReadText(input->GetTextNodeById(SellPriceTextNode));
    }

    private static string? ReadText(AtkTextNode* node)
    {
        if (node == null) return null;
        try { return node->NodeText.ToString(); }
        catch { return null; }
    }

    /// <summary>Counts listings on the active retainer's board that match the transfer. -1 when not readable.</summary>
    private int CountListing(GilTransfer transfer)
    {
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.RetainerMarket);
        if (container == null || !container->IsLoaded || container->Size != MaxListings || container->Items == null) return -1;
        var count = 0;
        for (var slot = 0; slot < MaxListings; slot++)
        {
            var item = container->GetInventorySlot(slot);
            if (item == null || item->ItemId != transfer.ItemId || item->Quantity != transfer.Quantity) continue;
            if (inventory->GetRetainerMarketPrice((short)slot) == (ulong)transfer.UnitPrice) count++;
        }
        return count;
    }

    private void CloseSellWindow()
    {
        var sell = Unit(SellAddon);
        if (sell != null) Fire(sell, CloseCallback);
    }

    internal static void Fire(AtkUnitBase* unit, params int[] arguments)
    {
        var values = stackalloc AtkValue[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            values[i].Type = AtkValueType.Int;
            values[i].Int = arguments[i];
        }
        unit->FireCallback((uint)arguments.Length, values, true);
    }

    public void Dispose() => framework.Update -= OnUpdate;
}
