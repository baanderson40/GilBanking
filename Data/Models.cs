using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace GilBanking.Data;

public enum EntryKind
{
    Sale = 0,
    Purchase = 1,
}

/// <summary>Ein einzelner Verkauf oder Einkauf.</summary>
public sealed class LedgerEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime TimeUtc { get; set; } = DateTime.UtcNow;
    public EntryKind Kind { get; set; }
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = "";
    public bool IsHq { get; set; }
    public int Quantity { get; set; } = 1;
    public long TotalGil { get; set; }
    public string Character { get; set; } = "";
    public string Source { get; set; } = EntrySources.Chat;
    public string Note { get; set; } = "";

    /// <summary>Name des Gehilfen bei Retainer-Verkäufen (leer bei allem anderen).</summary>
    public string Retainer { get; set; } = "";

    /// <summary>Amount shown in a retainer sale notice, before reconciliation with the observed payout.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ReportedSaleGil { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ListingGrossGil { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public uint RetainerSaleLogId { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ManuallyItemized { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RetainerPayoutStatus PayoutStatus { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RetainerMatchingDetails? MatchingDetails { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? RetainerBalanceBeforeUtc { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? RetainerNoticeTimeUtc { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PossibleDuplicatePayout { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DirectRetainerSale? DirectSale { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RetainerBalanceEvidence? BalanceEvidence { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AwaitingDirectSale { get; set; }

    /// <summary>Gil moved between the player's own characters. Visible in lists, but not income or an expense.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? TransferId { get; set; }

    [JsonIgnore]
    public bool IsTransfer => TransferId != null;

    [JsonIgnore]
    public long CountedGil => PossibleDuplicatePayout || IsTransfer ? 0 : TotalGil;

    internal LedgerEntry Copy() => (LedgerEntry)MemberwiseClone();

    internal LedgerEntry WithPayoutStatus(RetainerPayoutStatus status, RetainerMatchingDetails? details)
    {
        var copy = (LedgerEntry)MemberwiseClone();
        copy.PayoutStatus = status;
        copy.MatchingDetails = details ?? MatchingDetails;
        return copy;
    }

    internal LedgerEntry WithTransfer(Guid? transferId)
    {
        var copy = (LedgerEntry)MemberwiseClone();
        copy.TransferId = transferId;
        return copy;
    }

    internal LedgerEntry WithPossibleDuplicatePayout()
    {
        var copy = (LedgerEntry)MemberwiseClone();
        copy.PossibleDuplicatePayout = true;
        return copy;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EntryCorrection? Correction { get; set; }

    internal LedgerEntry WithCorrection(EntryCorrection? correction)
    {
        var copy = (LedgerEntry)MemberwiseClone();
        copy.Correction = correction;
        return copy;
    }

    internal LedgerEntry WithPurchaseItem(LedgerEntry log)
    {
        var copy = (LedgerEntry)MemberwiseClone();
        copy.ItemId = log.ItemId;
        copy.ItemName = log.ItemName;
        copy.IsHq = log.IsHq;
        copy.Quantity = log.Quantity;
        return copy;
    }

    internal LedgerEntry Effective()
    {
        if (Correction is not { } edit) return this;
        var copy = (LedgerEntry)MemberwiseClone();
        copy.TimeUtc = edit.TimeUtc ?? TimeUtc;
        copy.Character = edit.Character ?? Character;
        copy.Kind = edit.Kind ?? Kind;
        copy.Source = edit.Source ?? Source;
        copy.ItemName = edit.ItemName ?? ItemName;
        copy.ItemId = edit.ItemId ?? ItemId;
        copy.IsHq = edit.IsHq ?? IsHq;
        copy.Quantity = edit.Quantity ?? Quantity;
        copy.TotalGil = edit.TotalGil ?? TotalGil;
        copy.Note = edit.Note ?? Note;
        return copy;
    }

    [JsonIgnore]
    public long UnitGil => Quantity > 0 ? TotalGil / Quantity : TotalGil;

    /// <summary>Nur zur Laufzeit: Eintrag wurde bereits mit einer zweiten Erkennung (Chat/Händler/Marktbrett) zusammengeführt.</summary>
    [JsonIgnore]
    public bool Paired { get; set; }

    /// <summary>Reparaturen, Teleports und sonstige Gil-Änderungen gehören in den Tab "Ausgaben".</summary>
    [JsonIgnore]
    public bool IsExpenseEntry => Source is EntrySources.Repair or EntrySources.Teleport or EntrySources.Other or EntrySources.Adjustment
        || ItemName == SpecialItems.Repair;
}

public sealed record EntryCorrection(DateTime? TimeUtc, string? Character, EntryKind? Kind, string? Source,
    string? ItemName, uint? ItemId, bool? IsHq, int? Quantity, long? TotalGil, string? Note);

public sealed record DirectRetainerSale(ulong RetainerId, DateTime At, DateTime? SettledUtc = null, bool Wallet = false);

public sealed record RetainerBalanceEvidence(ulong RetainerId, DateTime BeforeUtc, long BeforeGil, long AfterGil,
    long DirectGil = 0, long CandidateDirectGil = 0);

internal sealed record EntryFields(DateTime TimeUtc, string Character, EntryKind Kind, string Source,
    string ItemName, uint ItemId, bool IsHq, int Quantity, long TotalGil, string Note)
{
    public static EntryFields From(LedgerEntry e) =>
        new(e.TimeUtc, e.Character, e.Kind, e.Source, e.ItemName, e.ItemId, e.IsHq, e.Quantity, e.TotalGil, e.Note);
}

/// <summary>Gil-Stand eines Charakters (plus zuletzt bekannte Retainer-Gil) zu einem Zeitpunkt.</summary>
public sealed class GilSnapshot
{
    public DateTime TimeUtc { get; set; }
    public long Gil { get; set; }
    public long RetainerGil { get; set; }
}

/// <summary>Gil-Stand zu Beginn des Tages (für "Heute"), bleibt bei Relog erhalten.</summary>
public sealed class DaySession
{
    public string Day { get; set; } = "";
    public long StartGil { get; set; }
}

public sealed class LedgerData
{
    public Dictionary<string, DaySession> Sessions { get; set; } = new();

    public List<LedgerEntry> Entries { get; set; } = new();
    public Dictionary<string, List<GilSnapshot>> Snapshots { get; set; } = new();
    public Dictionary<string, Dictionary<string, long>> Retainers { get; set; } = new();
    public Dictionary<ulong, RetainerMarketSnapshot> RetainerMarkets { get; set; } = new();
    public Dictionary<ulong, ActiveRetainerBalance> ActiveRetainerBalances { get; set; } = new();
    public Dictionary<ulong, PendingRetainerListings> PendingRetainerListings { get; set; } = new();
    public List<LedgerEntry> UnresolvedPurchaseEvidence { get; set; } = new();
    public List<GilTransfer> Transfers { get; set; } = new();
}

/// <summary>
/// A planned gil move from an alt to the main character through a market board listing.
/// The listing is made by the main, the purchase by the alt. Ledger entries are linked by id once matched.
/// </summary>
public sealed class GilTransfer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = "";
    public int Quantity { get; set; } = 1;
    public long UnitPrice { get; set; }
    public int TaxPercent { get; set; } = 5;

    /// <summary>Tax added to the buyer's price. Transfers saved before this existed have none.</summary>
    public int BuyerTaxPercent { get; set; }
    public bool Cancelled { get; set; }
    public Guid? PurchaseEntryId { get; set; }
    public Guid? SaleEntryId { get; set; }

    /// <summary>Tax expenses booked for this transfer once both sides are linked. Removed again with the link.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public List<Guid> TaxEntryIds { get; set; } = [];

    /// <summary>When the main's listing was confirmed on the board. Set only after the listing was seen.</summary>
    public DateTime? ListedUtc { get; set; }

    [JsonIgnore]
    public long Total => UnitPrice * Quantity;

    /// <summary>What the alt pays: the listed price plus the buyer's tax.</summary>
    [JsonIgnore]
    public long BuyerCost => Consolidation.WithBuyerTax(Total, BuyerTaxPercent);

    /// <summary>What the main receives from the board after tax (rounded down).</summary>
    [JsonIgnore]
    public long Received => Consolidation.AfterTax(Total, TaxPercent);

    [JsonIgnore]
    public bool Complete => PurchaseEntryId != null && SaleEntryId != null;

    internal GilTransfer Copy() => (GilTransfer)MemberwiseClone();
}

public enum RetainerPayoutStatus { Unknown, NoBaseline, WaitingForListings, NoMatch, Ambiguous, DirectSaleOverlap }

internal enum DirectSaleWalletMatch { None, Matched, Ambiguous }

public sealed record PendingRetainerListings(RetainerMarketSnapshot Before, DateTime UntilUtc,
    IReadOnlyList<RetainerListingExclusion>? Exclusions = null);

public sealed record RetainerListingExclusion(RetainerMarketListing Listing, string Reason);

public sealed record RetainerMatchingDetails(DateTime BeforeUtc, DateTime AfterUtc, long ComparedGil,
    IReadOnlyList<RetainerMarketListing> Candidates, IReadOnlyList<RetainerListingExclusion> Exclusions);

internal sealed record PayoutItem(uint ItemId, string Name, bool IsHq, int Quantity, long Net);

public sealed record ActiveRetainerBalance(string Character, string Retainer, long Gil,
    DateTime ObservedUtc = default, bool FromBellList = false, DateTime UnchangedSinceUtc = default);

public sealed record RetainerMarketListing(int Slot, uint ItemId, bool IsHq, int Quantity, long UnitPrice);

public sealed record RetainerMarketSnapshot(ulong CharacterId, ulong RetainerId, string Character, string Retainer,
    string World, DateTime TimeUtc, long Gil, IReadOnlyList<RetainerMarketListing> Listings);

public readonly record struct Totals(long Income, long Expenses, int IncomeCount, int ExpenseCount, long Sales, int SaleCount)
{
    public long Net => Income - Expenses;
}

internal sealed record WalletObservation(long OpeningGil, DateTime OpeningUtc, GilSnapshot Latest, bool FromDailyBaseline)
{
    public long Change => Latest.Gil - OpeningGil;
}

internal sealed record CharacterReconciliation(string Character, Totals Totals, WalletObservation? Wallet, bool PartialCoverage,
    long TransferNet = 0)
{
    /// <summary>Wallet change that recorded income, expenses and consolidation transfers do not explain.</summary>
    public long? Difference => Wallet?.Change - Totals.Net - TransferNet;
}

public sealed class ItemStat
{
    public string Key { get; set; } = "";
    public uint ItemId { get; set; }
    public string Name { get; set; } = "";
    public long SoldQty { get; set; }
    public long SoldGil { get; set; }
    public long BoughtQty { get; set; }
    public long BoughtGil { get; set; }
    public int SaleCount { get; set; }

    public long AvgSale => SoldQty > 0 ? SoldGil / SoldQty : 0;
    public long AvgBuy => BoughtQty > 0 ? BoughtGil / BoughtQty : 0;
    public long Profit => SoldGil - BoughtGil;
}

/// <summary>Werte für <see cref="LedgerEntry.Source"/>. Die Texte stehen so in ledger.json, daher nicht ändern.</summary>
public static class EntrySources
{
    public const string Chat = "Chat";
    public const string Npc = "NPC";
    public const string Market = "Market";
    public const string Retainer = "Retainer";
    public const string SoldToRetainer = "SoldToRetainer";
    public const string Repair = "Repair";
    public const string Teleport = "Teleport";
    public const string Other = "Other";
    public const string Manual = "Manual";
    public const string Adjustment = "Adjustment";
}

/// <summary>Sonder-Markierungen in <see cref="LedgerEntry.ItemName"/> (stehen ebenfalls in ledger.json).</summary>
public static class SpecialItems
{
    public const string Repair = "@repair";
    public const string Teleport = "@teleport";
    public const string Other = "@other";
    public const string Adjustment = "@adjustment";
    public const string MarketPurchaseBatch = "@market-purchase-batch";
    public const string RetainerPrefix = "@retainer:";

    public static string Retainer(string retainerName) => RetainerPrefix + retainerName;
    public static bool IsRetainerLump(string itemName) => itemName.StartsWith(RetainerPrefix, StringComparison.Ordinal);
    public static string RetainerNameOf(string itemName) => itemName.Substring(RetainerPrefix.Length);
}

/// <summary>A UTC interval with an inclusive start and an optional exclusive end.</summary>
public readonly record struct LedgerPeriod(DateTime FromUtc, DateTime? UntilUtc = null)
{
    public bool Contains(DateTime utc) => utc >= FromUtc && (UntilUtc is not { } end || utc < end);

    public static LedgerPeriod LocalDates(DateTime first, DateTime last)
        => new(DateTime.SpecifyKind(first.Date, DateTimeKind.Local).ToUniversalTime(),
            DateTime.SpecifyKind(last.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime());

    public static implicit operator LedgerPeriod(DateTime fromUtc) => new(fromUtc);
}

/// <summary>
/// Einheitliche Zeitbasis: "Heute" ist der lokale Kalendertag des Spielers. Gespeichert wird weiterhin UTC;
/// nur Tagesgrenzen und Tagesschlüssel werden lokal berechnet.
/// </summary>
public static class Clock
{
    /// <summary>Tagesschlüssel (lokaler Kalendertag) für DaySession.Day, immer "yyyy-MM-dd" mit Ziffern 0-9.</summary>
    public static string TodayKey => DayKey(DateTime.Today);

    internal static string DayKey(DateTime localDay) =>
        localDay.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Beginn des lokalen Tages als UTC-Zeitpunkt (für Filter auf TimeUtc).</summary>
    public static DateTime TodayStartUtc => DateTime.Now.Date.ToUniversalTime();

    /// <summary>Lokaler Kalendertag eines UTC-Zeitpunkts.</summary>
    public static DateTime LocalDay(DateTime utc) => utc.ToLocalTime().Date;
}
