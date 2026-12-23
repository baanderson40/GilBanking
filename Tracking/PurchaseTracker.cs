using System;
using System.Collections.Generic;
using System.Linq;

namespace GilBanking.Tracking;

internal sealed class PurchaseTracker(Ledger ledger)
{
    private static readonly TimeSpan BurstWindow = TimeSpan.FromMilliseconds(500);
    // Match the lifetime of the shop context used to classify a delayed wallet update.
    private static readonly TimeSpan MatchWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaximumBatchWindow = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan MarketReturnWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan MarketDebitHold = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan MarketEvidenceLifetime = TimeSpan.FromSeconds(10);
    private readonly object sync = new();
    private readonly Dictionary<(string Character, string Source, EntryKind Kind), List<Observation>> pending = new();
    private readonly List<(string Character, DateTime At)> marketErrors = new();
    private readonly List<(string Character, DateTime At)> marketConfirmations = new();

    private sealed record Observation(LedgerEntry Entry, bool FromLog, bool FromBuybackNotice);

    public void Observe(LedgerEntry entry, bool fromLog, bool fromBuybackNotice = false)
    {
        lock (sync)
        {
            if (entry.Source == EntrySources.Market)
                Plugin.Log?.Debug($"[Purchases] observed {(fromLog ? "chat log" : "wallet debit")}: {entry.Quantity} × {(string.IsNullOrEmpty(entry.ItemName) ? "(no item)" : entry.ItemName)} for {entry.TotalGil} gil ({entry.Character})");
            var key = (entry.Character, entry.Source, entry.Kind);
            if (!pending.TryGetValue(key, out var observations))
                pending.Add(key, observations = new List<Observation>());
            observations.Add(new Observation(entry, fromLog, fromBuybackNotice));
            if (fromLog && entry.Source == EntrySources.Market)
                marketConfirmations.Add((entry.Character, entry.TimeUtc));
        }
    }

    public void ObserveMarketError(string character, DateTime at)
    {
        lock (sync) marketErrors.Add((character, at));
    }

    public bool TryDiscardMarketReversal(Guid debitId, string character, long credit, DateTime creditAt)
    {
        lock (sync)
        {
            if (!pending.TryGetValue((character, EntrySources.Market, EntryKind.Purchase), out var observations))
                return false;
            var debit = observations.Find(o => !o.FromLog && o.Entry.Id == debitId);
            if (debit == null || debit.Entry.TotalGil != credit || debit.Entry.TimeUtc >= creditAt ||
                creditAt - debit.Entry.TimeUtc > MarketReturnWindow)
                return false;

            var start = debit.Entry.TimeUtc - MatchWindow;
            var end = creditAt + MatchWindow;
            // A nearby successful purchase makes it unsafe to attribute the wallet sample to the failure.
            if (marketConfirmations.Any(log => log.Character == character && log.At >= start && log.At <= end) ||
                observations.Any(o => o != debit && !o.FromLog && o.Entry.TimeUtc >= start && o.Entry.TimeUtc <= creditAt))
                return false;

            var errors = marketErrors.Where(error => error.Character == character && error.At >= start && error.At <= end)
                .Take(2).ToList();
            if (errors.Count != 1) return false;

            observations.Remove(debit);
            marketErrors.Remove(errors[0]);
            return true;
        }
    }

    public void Flush(DateTime now, bool force = false)
    {
        lock (sync)
        {
            marketErrors.RemoveAll(error => now - error.At > MarketEvidenceLifetime);
            marketConfirmations.RemoveAll(log => now - log.At > MarketEvidenceLifetime);
            foreach (var key in pending.Keys.ToArray())
            {
                var observations = pending[key];
                observations.Sort((a, b) => a.Entry.TimeUtc.CompareTo(b.Entry.TimeUtc));
                while (observations.Count > 0)
                {
                    var first = observations[0].Entry.TimeUtc;
                    var end = 1;
                    while (end < observations.Count &&
                           observations[end].Entry.TimeUtc - observations[end - 1].Entry.TimeUtc <= MatchWindow &&
                           observations[end].Entry.TimeUtc - first < MaximumBatchWindow)
                        end++;

                    var last = observations[end - 1].Entry.TimeUtc;
                    var stillOpen = now - last <= MatchWindow ||
                        (end < observations.Count && observations[end].Entry.TimeUtc - last <= MatchWindow);
                    if (!force && stillOpen && now - first < MaximumBatchWindow) break;

                    var batch = observations.GetRange(0, end);
                    // Keep wallet-only debits available until a possible credit has passed the Other-gil checks.
                    if (!force && key.Source == EntrySources.Market && !batch.Any(o => o.FromLog) &&
                        now - last < MarketDebitHold)
                        break;

                    // Continuous activity must not hold later transactions indefinitely.
                    Commit(batch, key.Source, allowMarketMatch: !stillOpen || force, observations,
                        force ? DateTime.MaxValue : now - BurstWindow);
                    observations.RemoveRange(0, end);
                }

                if (observations.Count == 0) pending.Remove(key);
            }
        }
    }

    private void Commit(List<Observation> observations, string source, bool allowMarketMatch,
        List<Observation> pendingBatch, DateTime settledThrough)
    {
        var logs = observations.Where(o => o.FromLog).Select(o => o.Entry).ToList();
        var wallet = observations.Where(o => !o.FromLog && !o.FromBuybackNotice).Select(o => o.Entry).ToList();
        var buybacks = observations.Where(o => o.FromBuybackNotice).Select(o => o.Entry).ToList();
        if (buybacks.Count > 0 && wallet.Count > 0)
        {
            var unmatchedLogs = logs.ToList();
            buybacks.RemoveAll(notice =>
            {
                var index = unmatchedLogs.FindIndex(entry => entry.TotalGil == notice.TotalGil &&
                    (entry.ItemId == notice.ItemId || string.Equals(entry.ItemName, notice.ItemName, StringComparison.OrdinalIgnoreCase)));
                if (index < 0) return false;
                unmatchedLogs.RemoveAt(index);
                return true;
            });
            if (wallet.Sum(e => e.TotalGil) - logs.Sum(e => e.TotalGil) == buybacks.Sum(e => e.TotalGil))
                logs.AddRange(buybacks);
        }

        if (source == EntrySources.Npc)
        {
            if (logs.Count == 0)
            {
                foreach (var entry in wallet) ledger.AddEntry(entry);
                ledger.KeepUnresolvedPurchases(buybacks);
                return;
            }
            foreach (var entry in logs) ledger.AddEntry(entry);
            ledger.KeepUnresolvedPurchases(buybacks.Except(logs));

            // Keep any wallet amount not explained by priced logs as an unitemized transaction.
            var remaining = wallet.Sum(e => e.TotalGil) - logs.Sum(e => e.TotalGil);
            if (remaining > 0) ledger.AddEntry(WithTotal(wallet[0], remaining));
            return;
        }

        Plugin.Log?.Debug($"[Purchases] deciding: {logs.Count} chat line(s), {wallet.Count} wallet debit(s), allowMarketMatch={allowMarketMatch}");
        if (allowMarketMatch && logs.Count == 1 && wallet.Count == 1 &&
            (logs[0].TimeUtc - wallet[0].TimeUtc).Duration() <= MatchWindow)
        {
            Plugin.Log?.Debug($"[Purchases] paired {logs[0].ItemName} with a debit of {wallet[0].TotalGil} gil");
            logs[0].TotalGil = wallet[0].TotalGil;
            ledger.AddEntry(logs[0]);
            return;
        }

        if (allowMarketMatch && wallet.Count == 1 && logs.Count > 1 && logs[^1].TimeUtc - logs[0].TimeUtc <= BurstWindow &&
            (logs[0].TimeUtc - wallet[0].TimeUtc).Duration() <= MatchWindow &&
            (logs[^1].TimeUtc - wallet[0].TimeUtc).Duration() <= MatchWindow)
        {
            // A rapid burst and one wallet sample support a combined cost, not individual prices.
            var combined = WithTotal(wallet[0], wallet[0].TotalGil);
            combined.ItemName = SpecialItems.MarketPurchaseBatch;
            combined.Note = string.Join("\n", logs.Select(e => $"{e.Quantity} × {e.ItemName}{(e.IsHq ? " ★" : "")}"));
            ledger.AddEntry(combined);
            return;
        }

        if (wallet.Count > 1 && logs.Count > 0)
        {
            var nearbyWallet = pendingBatch.Where(o => !o.FromLog && !o.FromBuybackNotice).Select(o => o.Entry);
            var nearbyLogs = pendingBatch.Where(o => o.FromLog).Select(o => o.Entry);
            foreach (var (debit, log) in FindMarketPairs(nearbyWallet, nearbyLogs))
            {
                if (debit.TimeUtc > settledThrough || log.TimeUtc > settledThrough ||
                    !wallet.Contains(debit) || !logs.Contains(log)) continue;
                ledger.AddEntry(debit.WithPurchaseItem(log));
                wallet.Remove(debit);
                logs.Remove(log);
            }
        }
        if (wallet.Count > 0 || logs.Count > 0)
            Plugin.Log?.Debug($"[Purchases] left unpaired: {wallet.Count} debit(s), {logs.Count} chat line(s)");
        foreach (var entry in wallet) ledger.AddEntry(entry);
        ledger.KeepUnresolvedPurchases(logs);
    }

    internal static List<(LedgerEntry Debit, LedgerEntry Log)> FindMarketPairs(
        IEnumerable<LedgerEntry> debits, IEnumerable<LedgerEntry> logs)
    {
        var candidates = debits.Where(e => e.Source == EntrySources.Market && e.Kind == EntryKind.Purchase &&
            e.TotalGil > 0 && e.ItemId == 0 && string.IsNullOrWhiteSpace(e.ItemName)).ToList();
        var evidence = logs.Where(e => e.Source == EntrySources.Market && e.Kind == EntryKind.Purchase &&
            e.ItemId > 0 && e.Quantity > 0 && !string.IsNullOrWhiteSpace(e.ItemName)).ToList();
        var edges = (from log in evidence
                     from debit in candidates
                     where debit.Character == log.Character && (debit.TimeUtc - log.TimeUtc).Duration() <= BurstWindow
                     select (Debit: debit, Log: log)).ToList();
        var debitCounts = edges.ToLookup(pair => pair.Debit.Id);
        var logCounts = edges.ToLookup(pair => pair.Log.Id);
        return edges.Where(pair => debitCounts[pair.Debit.Id].Count() == 1 && logCounts[pair.Log.Id].Count() == 1)
            .OrderBy(pair => pair.Debit.TimeUtc).ToList();
    }

    private static LedgerEntry WithTotal(LedgerEntry wallet, long total) => new()
    {
        Kind = wallet.Kind,
        Character = wallet.Character,
        Source = wallet.Source,
        TimeUtc = wallet.TimeUtc,
        TotalGil = total,
    };
}
