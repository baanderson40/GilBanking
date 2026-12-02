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
    private readonly object sync = new();
    private readonly Dictionary<(string Character, string Source, EntryKind Kind), List<Observation>> pending = new();

    private sealed record Observation(LedgerEntry Entry, bool FromLog, bool FromBuybackNotice);

    public void Observe(LedgerEntry entry, bool fromLog, bool fromBuybackNotice = false)
    {
        lock (sync)
        {
            var key = (entry.Character, entry.Source, entry.Kind);
            if (!pending.TryGetValue(key, out var observations))
                pending.Add(key, observations = new List<Observation>());
            observations.Add(new Observation(entry, fromLog, fromBuybackNotice));
        }
    }

    public void Flush(DateTime now, bool force = false)
    {
        lock (sync)
        {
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

                    // Continuous activity must not hold later transactions indefinitely.
                    Commit(observations.GetRange(0, end), key.Source, allowMarketMatch: !stillOpen || force);
                    observations.RemoveRange(0, end);
                }

                if (observations.Count == 0) pending.Remove(key);
            }
        }
    }

    private void Commit(List<Observation> observations, string source, bool allowMarketMatch)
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

        if (allowMarketMatch && logs.Count == 1 && wallet.Count == 1 &&
            (logs[0].TimeUtc - wallet[0].TimeUtc).Duration() <= MatchWindow)
        {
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

        foreach (var entry in wallet) ledger.AddEntry(entry);
        ledger.KeepUnresolvedPurchases(logs);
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
