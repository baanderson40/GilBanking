using System;
using System.Collections.Generic;

namespace GilBanking.Tracking;

internal sealed class TradeGilEvidence
{
    private static readonly TimeSpan CompletionWindow = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan WalletWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan EvidenceLifetime = TimeSpan.FromSeconds(6);

    private (string Character, string Partner, DateTime At)? pending;
    private long? received;
    private long? sent;
    private bool ambiguous;
    private readonly List<(string Character, string Partner, long Delta, DateTime At)> completed = new();

    public void Reset()
    {
        pending = null;
        received = null;
        sent = null;
        ambiguous = false;
    }

    public void ObservePartner(string character, string partner, DateTime at)
    {
        Reset();
        pending = (character, partner, at);
    }

    public void ObserveGil(string character, long delta, DateTime at)
    {
        if (!HasPending(character, at) || delta == 0) return;
        if (delta > 0)
        {
            ambiguous |= received.HasValue;
            received = delta;
        }
        else
        {
            ambiguous |= sent.HasValue;
            sent = delta;
        }
    }

    public void Complete(string character, DateTime at)
    {
        completed.RemoveAll(trade => at - trade.At > EvidenceLifetime);
        var delta = received.GetValueOrDefault() + sent.GetValueOrDefault();
        if (HasPending(character, at) && pending is { } trade && !ambiguous && delta != 0)
            completed.Add((character, trade.Partner, delta, at));
        Reset();
    }

    public string? TryMatch(string character, long delta, DateTime walletAt, DateTime now)
    {
        completed.RemoveAll(trade => now - trade.At > EvidenceLifetime);
        var index = -1;
        for (var i = 0; i < completed.Count; i++)
        {
            var trade = completed[i];
            if (trade.Character != character || trade.Delta != delta || (walletAt - trade.At).Duration() > WalletWindow)
                continue;
            if (index >= 0) return null;
            index = i;
        }
        if (index < 0) return null;

        var partner = completed[index].Partner;
        completed.RemoveAt(index);
        return partner;
    }

    private bool HasPending(string character, DateTime at)
        => pending is { } trade && trade.Character == character && at >= trade.At && at - trade.At <= CompletionWindow;
}
