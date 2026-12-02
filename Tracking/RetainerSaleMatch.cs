using System.Collections.Generic;
using System.Linq;

namespace GilBanking.Tracking;

internal static class RetainerSaleMatch
{
    internal sealed record Sale(RetainerMarketListing Listing, long Net);

    public static IReadOnlyList<Sale> Find(List<RetainerMarketListing> missing, long payout, out bool ambiguous)
    {
        ambiguous = false;
        if (missing.Count == 0 || missing.Count > 20 || payout <= 0) return [];

        List<Sale>? match = null;
        // Try the known market fee schedules; the observed payout must match exactly.
        foreach (var tax in new[] { 0, 3, 5 })
        {
            var amounts = missing.Select(l =>
            {
                var gross = l.UnitPrice * l.Quantity;
                return gross - gross * tax / 100;
            }).ToArray();

            var split = amounts.Length / 2;
            var left = Subsets(amounts[..split]).ToLookup(s => s.Total, s => s.Mask);
            foreach (var right in Subsets(amounts[split..]))
            {
                foreach (var mask in left[payout - right.Total])
                {
                    var combined = mask | (right.Mask << split);
                    var candidate = missing.Select((listing, i) => (listing, i))
                        .Where(x => (combined & (1 << x.i)) != 0)
                        .Select(x => new Sale(x.listing, amounts[x.i])).ToList();

                    if (match != null && !match.SequenceEqual(candidate))
                    {
                        ambiguous = true;
                        return [];
                    }
                    match = candidate;
                }
            }
        }

        return match ?? [];
    }

    private static IEnumerable<(int Mask, long Total)> Subsets(long[] amounts)
    {
        var sums = new long[1 << amounts.Length];
        yield return (0, 0);
        for (var mask = 1; mask < sums.Length; mask++)
        {
            var bit = System.Numerics.BitOperations.TrailingZeroCount((uint)mask);
            sums[mask] = sums[mask & (mask - 1)] + amounts[bit];
            yield return (mask, sums[mask]);
        }
    }
}
