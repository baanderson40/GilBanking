using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GilBanking.Tracking;

internal sealed unsafe class RetainerMarketReader : IDisposable
{
    // Client container-info handler, also used by Allagan Market to detect retainer inventory loads.
    private const string ContainerInfoSignature =
        "E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 8B D7 41 8B CE E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 8B D7 41 8B CE E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 8B D7 41 8B CE E8 ?? ?? ?? ?? E9 ?? ?? ?? ?? 48 8D 57 10";
    private delegate nint ContainerInfoHandler(int sequence, uint* packet);

    private readonly IFramework framework;
    private readonly IAddonLifecycle addons;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly GilTracker tracker;
    private readonly Ledger ledger;
    private readonly Configuration config;
    private readonly Hook<ContainerInfoHandler>? containerHook;
    private readonly Hook<AgentInterface.Delegates.ReceiveEvent>? repriceHook;
    private readonly Dictionary<int, PriceEdit> submittedPrices = new();
    private readonly Dictionary<int, PriceEdit> refreshedPrices = new();
    private ListingEdit? submittedListing;
    private ListingAddition? submittedAddition;

    private sealed record PriceEdit(RetainerMarketListing Listing, long Price, DateTime At);
    private sealed record ListingEdit(RetainerMarketSnapshot Before, RetainerMarketListing Listing, DateTime At);
    private sealed record ListingAddition(RetainerMarketSnapshot Before, uint ItemId, bool IsHq,
        int AvailableQuantity, long Price, uint OccupiedSlots, bool Refreshed = false);

    private ulong selected;
    private ulong loaded;
    private ulong selectedCharacter;
    private RetainerMarketSnapshot? candidate;
    private RetainerMarketSnapshot? saved;
    private DateTime nextSample;
    private string? waitingFor;

    public RetainerMarketReader(IFramework framework, IAddonLifecycle addons, IGameInteropProvider interop,
        IPlayerState player, IObjectTable objects, GilTracker tracker, Ledger ledger, Configuration config)
    {
        this.framework = framework;
        this.addons = addons;
        this.player = player;
        this.objects = objects;
        this.tracker = tracker;
        this.ledger = ledger;
        this.config = config;

        try
        {
            containerHook = interop.HookFromSignature<ContainerInfoHandler>(ContainerInfoSignature, OnContainerInfo);
            containerHook.Enable();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "GilBanking: retainer market load hook unavailable; sell-list refresh is still supported.");
        }

        try
        {
            var agent = AgentRetainer.Instance();
            if (agent != null)
            {
                repriceHook = interop.HookFromAddress<AgentInterface.Delegates.ReceiveEvent>(
                    agent->AgentInterface.VirtualTable->ReceiveEvent, OnRetainerCommand);
                repriceHook.Enable();
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "GilBanking: fast retainer repricing hook unavailable; full scans are still supported.");
        }

        addons.RegisterListener(AddonEvent.PostSetup, "RetainerSellList", OnSellList);
        addons.RegisterListener(AddonEvent.PostRefresh, "RetainerSellList", OnSellList);
        addons.RegisterListener(AddonEvent.PostSetup, "RetainerList", OnBell);
        addons.RegisterListener(AddonEvent.PostRefresh, "RetainerList", OnBellRefresh);
        framework.Update += OnUpdate;
    }

    private static ulong ActiveRetainer()
    {
        var order = ItemOrderModule.Instance();
        return order == null ? 0 : order->ActiveRetainerId;
    }

    private nint OnContainerInfo(int sequence, uint* packet)
    {
        // Four header words precede the container sequence, item count and container ID.
        var market = packet != null && packet[6] == (uint)InventoryType.RetainerMarket;
        var result = containerHook!.Original(sequence, packet);
        if (market)
        {
            try { MarkLoaded("container"); }
            catch (Exception ex) { Plugin.Log.Error(ex, "GilBanking: could not observe retainer market load."); }
        }
        return result;
    }

    private void OnBell(AddonEvent type, AddonArgs args)
    {
        tracker.CaptureRetainer("MARKET bell opened");
        OnBellRefresh(type, args);
    }

    private void OnBellRefresh(AddonEvent _, AddonArgs __) => tracker.ObserveRetainerList(player.ContentId);
    private AtkValue* OnRetainerCommand(AgentInterface* agent, AtkValue* result, AtkValue* values, uint count, ulong kind)
    {
        // The retainer agent's single-value save command is also used by automatic repricers.
        var removal = count == 5 && kind == 5;
        if ((removal || (count == 1 && kind == 8)) && values != null && values->Int == 0)
        {
            try { ObserveListingCommand(agent, removal); }
            catch (Exception ex) { Plugin.Log.Error(ex, "GilBanking: could not observe retainer listing command."); }
        }
        return repriceHook!.Original(agent, result, values, count, kind);
    }

    private void ObserveListingCommand(AgentInterface* agent, bool removal)
    {
        var retainer = AgentRetainer.Instance();
        if (retainer == null || agent != &retainer->AgentInterface || (!removal && retainer->SellItemUnitPrice <= 0)) return;
        CheckSelection();
        if (selected == 0 || loaded != selected || selectedCharacter == 0) return;

        var inventory = InventoryManager.Instance();
        if (inventory == null) return;
        var blocked = inventory->GetInventoryContainer(InventoryType.BlockedItems);
        var item = blocked == null ? null : blocked->GetInventorySlot(0);
        if (item == null || item->ItemId == 0 || item->Quantity <= 0) return;
        var now = DateTime.UtcNow;
        var isHq = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality);
        if (removal)
        {
            submittedListing = null;
            var before = ReadSnapshot(now);
            if (before == null) return;
            var listingToRemove = before.Listings.FirstOrDefault(l => l.Slot == item->Slot && l.ItemId == item->ItemId && l.IsHq == isHq);
            if (listingToRemove != null) submittedListing = new ListingEdit(before, listingToRemove, now);
            return;
        }

        if (item->Container != InventoryType.RetainerMarket)
        {
            var market = MarketContainer(inventory);
            var before = market == null ? null : ReadSnapshot(now) ?? ReadRetainer(now, inventory, out _);
            if (before == null) return;
            uint occupiedSlots = 0;
            for (var slot = 0; slot < market->Size; slot++)
                if (market->Items[slot].ItemId != 0) occupiedSlots |= 1u << slot;

            submittedAddition = new ListingAddition(before, item->ItemId, isHq, (int)item->Quantity,
                retainer->SellItemUnitPrice, occupiedSlots);
            tracker.CaptureRetainer($"MARKET listing submitted retainer={before.Retainer} item={item->ItemId} unit={retainer->SellItemUnitPrice}");
            return;
        }

        if (item->Slot >= 20) return;
        var oldPrice = inventory->GetRetainerMarketPrice((short)item->Slot);
        var listing = new RetainerMarketListing(item->Slot, item->ItemId,
            isHq, (int)item->Quantity, (long)oldPrice);
        if (refreshedPrices.TryGetValue(listing.Slot, out var previous) && previous.Listing == listing)
            listing = listing with { UnitPrice = previous.Price };
        if (listing.UnitPrice is <= 0 or > uint.MaxValue) return;
        submittedPrices[listing.Slot] = new PriceEdit(listing, retainer->SellItemUnitPrice, now);
    }

    private void OnSellList(AddonEvent type, AddonArgs _)
    {
        MarkLoaded("sell list");
        if (type != AddonEvent.PostRefresh) return;
        ApplySubmittedPrices();
        ApplySubmittedRemoval();
        if (submittedAddition is { Refreshed: false } addition)
            submittedAddition = addition with { Refreshed = true };
        ApplySubmittedAddition(DateTime.UtcNow);
    }

    private void ApplySubmittedAddition(DateTime now)
    {
        if (submittedAddition is not { Refreshed: true } addition) return;
        if (now - addition.Before.TimeUtc > TimeSpan.FromSeconds(3))
        {
            submittedAddition = null;
            tracker.CaptureRetainer($"MARKET listing not confirmed retainer={addition.Before.Retainer} item={addition.ItemId}");
            return;
        }

        var inventory = InventoryManager.Instance();
        var market = MarketContainer(inventory);
        if (market == null) return;

        var listing = FindAddedListing(new ReadOnlySpan<InventoryItem>(market->Items, market->Size),
            addition.OccupiedSlots, addition.ItemId, addition.IsHq, addition.AvailableQuantity, addition.Price);
        if (listing == null) return;

        submittedAddition = null;
        var updated = ledger.ApplyRetainerListingEdit(selectedCharacter, selected, null, listing, addition.Before);
        if (updated == null)
        {
            tracker.CaptureRetainer($"MARKET listing conflicts with saved slot retainer={addition.Before.Retainer} slot={listing.Slot} item={listing.ItemId}");
            return;
        }

        if (saved != null) saved = saved with { Listings = updated.Listings };
        var cachedPrice = (long)inventory->GetRetainerMarketPrice((short)listing.Slot);
        refreshedPrices[listing.Slot] = new PriceEdit(listing with { UnitPrice = cachedPrice }, listing.UnitPrice, now);
        tracker.CaptureRetainer($"MARKET listed retainer={updated.Retainer} " +
            $"slot={listing.Slot} item={listing.ItemId} qty={listing.Quantity} unit={listing.UnitPrice}");
    }

    internal static RetainerMarketListing? FindAddedListing(ReadOnlySpan<InventoryItem> slots, uint previouslyOccupied,
        uint itemId, bool isHq, int availableQuantity, long price)
    {
        // The refresh can precede the price cache and unrelated slots can still be loading.
        // Confirm only a newly occupied slot that matches the submitted inventory item.
        RetainerMarketListing? listing = null;
        for (var slot = 0; slot < slots.Length; slot++)
        {
            if ((previouslyOccupied & (1u << slot)) != 0) continue;
            ref readonly var item = ref slots[slot];
            if (item.ItemId != itemId || item.Quantity <= 0 || item.Quantity > availableQuantity ||
                item.Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != isHq) continue;
            if (listing != null) return null;
            listing = new RetainerMarketListing(slot, itemId, isHq, (int)item.Quantity, price);
        }
        return listing;
    }

    private void ApplySubmittedRemoval()
    {
        if (submittedListing is not { } edit) return;
        var now = DateTime.UtcNow;
        if (now - edit.At > TimeSpan.FromSeconds(3))
        {
            submittedListing = null;
            return;
        }
        var after = ReadSnapshot(now);
        if (after == null || after.RetainerId != edit.Before.RetainerId || after.CharacterId != edit.Before.CharacterId) return;

        var removed = edit.Before.Listings.Except(after.Listings).ToList();
        var added = after.Listings.Except(edit.Before.Listings).ToList();
        var listing = edit.Listing;
        if (added.Count != 0 || removed.Count != 1 || removed[0] != listing) return;

        var updated = ledger.ApplyRetainerListingEdit(selectedCharacter, selected, listing, null, edit.Before);
        submittedListing = null;
        if (updated == null) return;
        if (saved != null) saved = saved with { Listings = updated.Listings };
        tracker.CaptureRetainer($"MARKET removed retainer={updated.Retainer} " +
            $"slot={listing.Slot} item={listing.ItemId} qty={listing.Quantity} unit={listing.UnitPrice}");
    }

    private void ApplySubmittedPrices()
    {
        if (submittedPrices.Count == 0 || selected == 0) return;
        var inventory = InventoryManager.Instance();
        var container = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.RetainerMarket);
        if (container == null || !container->IsLoaded || container->Size != 20) return;
        var now = DateTime.UtcNow;
        foreach (var edit in submittedPrices.Values)
        {
            var listing = edit.Listing;
            var item = container->GetInventorySlot(listing.Slot);
            if (now - edit.At > TimeSpan.FromSeconds(3) || item == null || item->ItemId != listing.ItemId ||
                item->Quantity != listing.Quantity || item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality) != listing.IsHq)
                continue;

            var currentPrice = inventory->GetRetainerMarketPrice((short)listing.Slot);
            if (currentPrice != (ulong)listing.UnitPrice && currentPrice != (ulong)edit.Price &&
                (!refreshedPrices.TryGetValue(listing.Slot, out var prior) || currentPrice != (ulong)prior.Listing.UnitPrice))
                continue;

            var updated = ledger.ApplyRetainerListingPrice(selectedCharacter, selected, listing, edit.Price);
            if (updated == null) continue;
            if (saved != null) saved = saved with { Listings = updated.Listings };
            // The refresh can run before the inventory price cache catches up. Don't let that old value undo the edit.
            refreshedPrices[listing.Slot] = edit with { Listing = listing with { UnitPrice = (long)currentPrice } };
            tracker.CaptureRetainer($"MARKET reprice retainer={updated.Retainer} slot={listing.Slot} item={listing.ItemId} " +
                $"old={listing.UnitPrice} new={edit.Price}");
        }
        submittedPrices.Clear();
    }

    private void MarkLoaded(string source)
    {
        CheckSelection();
        if (selected == 0) return;
        loaded = selected;
        candidate = null;
        tracker.CaptureRetainer($"MARKET load signal={source}");
    }

    private void CheckSelection()
    {
        var active = ActiveRetainer();
        var character = player.ContentId;
        if (selected == active && selectedCharacter == character) return;
        selected = active;
        selectedCharacter = character;
        loaded = 0;
        candidate = saved = null;
        submittedPrices.Clear();
        refreshedPrices.Clear();
        submittedListing = null;
        submittedAddition = null;
        nextSample = default;
        waitingFor = null;
        tracker.CaptureRetainer($"MARKET selected={active != 0}");
    }

    private void OnUpdate(IFramework _)
    {
        CheckSelection();
        if (selected == 0 || selected != loaded || selectedCharacter == 0) return;

        var now = DateTime.UtcNow;
        ApplySubmittedAddition(now);
        if (now < nextSample) return;
        nextSample = now.AddMilliseconds(350);
        var snapshot = ReadSnapshot(now);
        if (snapshot == null)
        {
            candidate = null;
            return;
        }

        if (snapshot.Gil > 0) tracker.ObserveActiveRetainer(snapshot);
        if (candidate == null || !candidate.Listings.SequenceEqual(snapshot.Listings))
        {
            candidate = snapshot;
            return;
        }

        if (now - candidate.TimeUtc < TimeSpan.FromSeconds(2)) return;
        if (snapshot.Gil == 0) tracker.ObserveActiveRetainer(snapshot);
        if (saved != null && saved.Gil == snapshot.Gil && saved.Listings.SequenceEqual(snapshot.Listings)) return;

        snapshot = snapshot with { TimeUtc = DateTime.UtcNow };
        ledger.ApplyRetainerMarketSnapshot(snapshot, config.TrackRetainerSales);
        ledger.ReconcileRetainerSales(snapshot.TimeUtc);
        saved = snapshot;
        tracker.CaptureRetainer($"MARKET scanned retainer={snapshot.Retainer} activeGil={snapshot.Gil} " +
            string.Join("; ", snapshot.Listings.Select(l =>
                $"slot={l.Slot} item={l.ItemId} hq={l.IsHq} qty={l.Quantity} unit={l.UnitPrice}")));
    }

    private RetainerMarketSnapshot? ReadSnapshot(DateTime now)
    {
        var inventory = InventoryManager.Instance();
        var snapshot = ReadRetainer(now, inventory, out var expectedCount);
        if (snapshot == null) return null;
        var container = MarketContainer(inventory);
        if (container == null) return WaitFor("loaded market inventory");

        var listings = new List<RetainerMarketListing>();
        for (var slot = 0; slot < container->Size; slot++)
        {
            var item = container->GetInventorySlot(slot);
            if (item == null) return null;
            if (item->ItemId == 0) continue;
            var price = inventory->GetRetainerMarketPrice((short)slot);
            var listing = new RetainerMarketListing(slot, item->ItemId,
                item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality), (int)item->Quantity, (long)price);
            if (refreshedPrices.TryGetValue(slot, out var edit))
            {
                if (listing == edit.Listing) listing = listing with { UnitPrice = edit.Price };
                else refreshedPrices.Remove(slot);
            }
            if (listing.UnitPrice is <= 0 or > uint.MaxValue || listing.Quantity <= 0)
                return WaitFor("listing prices and quantities");
            listings.Add(listing);
        }

        if (listings.Count != expectedCount)
            return WaitFor($"listing count ({listings.Count} read, {expectedCount} expected)");
        waitingFor = null;
        return snapshot with { Listings = listings };
    }

    private RetainerMarketSnapshot? ReadRetainer(DateTime now, InventoryManager* inventory, out int expectedCount)
    {
        expectedCount = 0;
        var character = tracker.CurrentKey();
        var manager = RetainerManager.Instance();
        if (character == null || manager == null || inventory == null) return null;
        var retainer = manager->GetActiveRetainer();
        if (retainer == null || retainer->RetainerId != selected) return null;
        expectedCount = retainer->MarketItemCount;
        var world = objects.LocalPlayer?.HomeWorld.ValueNullable?.Name.ToString() ?? "";
        return new RetainerMarketSnapshot(selectedCharacter, selected, character, retainer->NameString,
            world, now, inventory->GetRetainerGil(), []);
    }

    private static InventoryContainer* MarketContainer(InventoryManager* inventory)
    {
        var container = inventory == null ? null : inventory->GetInventoryContainer(InventoryType.RetainerMarket);
        return container != null && container->IsLoaded && container->Size == 20 && container->Items != null ? container : null;
    }

    private RetainerMarketSnapshot? WaitFor(string reason)
    {
        if (waitingFor != reason) tracker.CaptureRetainer($"MARKET waiting for {reason}");
        waitingFor = reason;
        return null;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        addons.UnregisterListener(AddonEvent.PostSetup, "RetainerSellList", OnSellList);
        addons.UnregisterListener(AddonEvent.PostRefresh, "RetainerSellList", OnSellList);
        addons.UnregisterListener(AddonEvent.PostSetup, "RetainerList", OnBell);
        addons.UnregisterListener(AddonEvent.PostRefresh, "RetainerList", OnBellRefresh);
        repriceHook?.Dispose();
        containerHook?.Dispose();
    }
}
