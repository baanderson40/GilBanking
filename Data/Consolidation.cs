using System;
using System.Collections.Generic;
using System.Linq;
using GilBanking.Data;

namespace GilBanking;

/// <summary>Planning maths for moving gil to a main character through market board listings.</summary>
public static class Consolidation
{
    public const long MaxUnitPrice = 999_999_999;

    /// <summary>The most units one Market Board listing can hold.</summary>
    public const int MaxListingQuantity = 99;
    public const int MaxTaxPercent = 15;

    /// <summary>Gil the seller keeps after the market board takes its tax.</summary>
    public static long AfterTax(long price, int taxPercent)
    {
        var tax = Math.Clamp(taxPercent, 0, 100);
        return price <= 0 ? 0 : price - price * tax / 100;
    }

    /// <summary>What a buyer pays: the price plus the board's buyer tax (rounded down).</summary>
    public static long WithBuyerTax(long price, int percent) =>
        price <= 0 ? 0 : price + price * Math.Clamp(percent, 0, 100) / 100;

    /// <summary>Gil an alt can move: what it holds above the amount it keeps.</summary>
    public static long Transferable(long gil, long keep, long minimum) =>
        Math.Max(0, gil - Math.Max(0, keep)) is var amount && amount >= Math.Max(1, minimum) ? amount : 0;

    /// <summary>Splits an amount into single-unit listing prices that each respect the board's price limit.</summary>
    public static List<long> Listings(long amount)
    {
        var prices = new List<long>();
        for (var left = amount; left > 0; left -= MaxUnitPrice)
            prices.Add(Math.Min(left, MaxUnitPrice));
        return prices;
    }

    /// <summary>Latest known gil of a character (wallet only).</summary>
    /// <summary>Unit price that moves as much of <paramref name="movable"/> as one listing of <paramref name="quantity"/> allows.</summary>
    public static long UnitFor(long movable, int quantity, int buyerTaxPercent)
    {
        if (quantity < 1 || movable < 1) return 0;
        // The alt pays the price plus the buyer's tax, so the price must be smaller than what it can move.
        var unit = Math.Clamp(movable * 100 / (100 + Math.Clamp(buyerTaxPercent, 0, 100)) / quantity, 0, MaxUnitPrice);
        while (unit > 0 && WithBuyerTax(unit * quantity, buyerTaxPercent) > movable) unit--;
        // The tax rounds down, so one more gil may still fit.
        while (unit < MaxUnitPrice && WithBuyerTax((unit + 1) * quantity, buyerTaxPercent) <= movable) unit++;
        return unit;
    }

    public static long KeepFor(Configuration config, string character) =>
        config.ConsolidationKeep.TryGetValue(character, out var keep) ? keep : config.ConsolidationKeepDefault;

    /// <summary>
    /// Entries of the alt that could be the purchase. The total is exact; the item must match unless the
    /// purchase was recorded without an item.
    /// </summary>
    internal static bool IsPurchaseCandidate(GilTransfer transfer, LedgerEntry entry) =>
        entry.Kind == EntryKind.Purchase && !entry.IsTransfer && !entry.PossibleDuplicatePayout &&
        entry.Character == transfer.From && entry.TimeUtc >= transfer.CreatedUtc &&
        (entry.TotalGil == transfer.BuyerCost || entry.TotalGil == transfer.Total) && !entry.IsExpenseEntry &&
        (entry.ItemId == transfer.ItemId || entry.ItemId == 0);

    /// <summary>Entries of the main that could be the sale. Retainer payouts arrive after tax.</summary>
    internal static bool IsSaleCandidate(GilTransfer transfer, LedgerEntry entry) =>
        entry.Kind == EntryKind.Sale && !entry.IsTransfer && !entry.PossibleDuplicatePayout &&
        entry.Character == transfer.To && entry.TimeUtc >= transfer.CreatedUtc && !entry.IsExpenseEntry &&
        entry.TotalGil >= transfer.Received - 1 && entry.TotalGil <= transfer.Total &&
        (entry.ItemId == transfer.ItemId || entry.ItemId == 0);
}
