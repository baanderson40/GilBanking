using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GilBanking.Data;

/// <summary>
/// Speichert und wertet alle getrackten Daten aus (ledger.json).
/// Schreiben auf die Festplatte passiert selten (einstellbares Intervall), nur bei Änderungen
/// und in einem Hintergrund-Thread, damit das Spiel nicht ruckelt.
/// </summary>
public sealed class Ledger
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };

    private readonly string defaultDir;
    private readonly object writeLock = new();

    /// <summary>
    /// Schützt Data. Reihenfolge der Sperren: sync darf writeLock nicht anfordern (Datei-I/O läuft ohne sync auf einer Kopie).
    /// </summary>
    private readonly object sync = new();

    private string dataDir;
    private string exportDirCustom;
    private string path;

    private volatile bool dirty;
    private int saving; // 0 = frei, 1 = ein Speichervorgang läuft
    private long lastSaveTick = Environment.TickCount64;

    /// <summary>Nur innerhalb von Ledger verwenden (immer unter sync). Von außen: EntriesSnapshot() & Co.</summary>
    private LedgerData Data { get; set; } = new();

    /// <summary>Zählt bei jeder Änderung hoch; wird für das Caching der Auswertungen im UI genutzt.</summary>
    public int Revision { get; private set; }

    /// <summary>Höchstens alle N Minuten wird auf die Festplatte geschrieben (nur bei Änderungen).</summary>
    public int SaveIntervalMinutes { get; set; } = 10;

    /// <summary>Schutz: Verkaufsdaten werden nicht gelöscht (weder einzeln noch alle auf einmal).</summary>
    public bool ProtectSales { get; set; } = true;

    public string DataDir => dataDir;
    public string ExportDir => string.IsNullOrWhiteSpace(exportDirCustom) ? Path.Combine(dataDir, "exports") : exportDirCustom;
    public string DefaultDir => defaultDir;

    public Ledger(string defaultDirectory, string? customDataDir, string? customExportDir)
    {
        defaultDir = defaultDirectory;
        dataDir = defaultDirectory;
        exportDirCustom = customExportDir?.Trim() ?? "";

        if (!string.IsNullOrWhiteSpace(customDataDir))
        {
            var dir = customDataDir.Trim();
            var err = Prepare(dir);
            if (err == null) dataDir = dir;
            else Plugin.Log.Warning($"GilBanking: Datenordner '{dir}' nicht nutzbar ({err}) – Standardordner wird verwendet.");
        }

        Directory.CreateDirectory(dataDir);
        path = Path.Combine(dataDir, "ledger.json");
        Load();
    }

    // ---------- Laden / Speichern ----------

    private static string? Prepare(string dir)
    {
        try
        {
            if (!Path.IsPathRooted(dir)) return L.T("err.pathRooted");
            Directory.CreateDirectory(dir);
            var test = Path.Combine(dir, ".gilbanking_write_test");
            File.WriteAllText(test, "x");
            File.Delete(test);
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// Übernimmt einmalig die Daten der früheren Version (Plugin hieß vorher anders), falls im
    /// Standardordner noch keine ledger.json existiert.
    /// </summary>
    private void MigrateLegacy()
    {
        try
        {
            if (File.Exists(path) || !string.Equals(dataDir, defaultDir, StringComparison.OrdinalIgnoreCase)) return;

            var parent = Directory.GetParent(defaultDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (parent == null) return;

            var legacy = Path.Combine(parent.FullName, "Gil" + "Ledger", "ledger.json");
            if (File.Exists(legacy)) File.Copy(legacy, path, false);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "Daten der Vorgängerversion konnten nicht übernommen werden.");
        }
    }

    private void Load()
    {
        MigrateLegacy();
        var loaded = LoadFile();
        lock (sync)
        {
            Data = loaded;
            Revision++;
            // Transfers made before taxes and item names were booked are corrected once, at load.
            MatchTransfers();
            foreach (var transfer in Data.Transfers.Where(t => !t.Complete && !t.Cancelled))
                Plugin.Log?.Debug($"[Consolidation] transfer {transfer.ItemName} {transfer.From} → {transfer.To} still open: " +
                    $"purchase {(transfer.PurchaseEntryId == null ? "unlinked" : "linked")}, sale {(transfer.SaleEntryId == null ? "unlinked" : "linked")}");
        }
    }

    private LedgerData LoadFile()
    {
        LedgerData result;
        try
        {
            result = File.Exists(path)
                ? JsonSerializer.Deserialize<LedgerData>(File.ReadAllText(path), JsonOpts) ?? new LedgerData()
                : new LedgerData();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "ledger.json konnte nicht gelesen werden – Sicherung wird angelegt.");
            try { File.Copy(path, path + ".broken", true); } catch { /* ignorieren */ }

            // Falls vorhanden, die letzte Tagessicherung verwenden.
            result = new LedgerData();
            try
            {
                var bak = path + ".bak";
                if (File.Exists(bak))
                {
                    result = JsonSerializer.Deserialize<LedgerData>(File.ReadAllText(bak), JsonOpts) ?? new LedgerData();
                    Plugin.Log.Warning("GilBanking: Daten aus ledger.json.bak wiederhergestellt.");
                }
            }
            catch
            {
                result = new LedgerData();
            }
        }
        return result;
    }

    // Wird nur aufgerufen, während sync gehalten wird (Revision ist kein atomarer Zähler).
    private void MarkDirty()
    {
        dirty = true;
        Revision++;
    }

    /// <summary>Kopie aller Einträge für Auswertungen im UI (die Liste selbst wird nicht geteilt).</summary>
    public List<LedgerEntry> EntriesSnapshot()
    {
        lock (sync) return EffectiveEntries().ToList();
    }

    /// <summary>Zuletzt gespeicherte Retainer-Gil eines Charakters (Kopie), oder null.</summary>
    public Dictionary<string, long>? GetRetainerSnapshot(string character)
    {
        lock (sync)
            return Data.Retainers.TryGetValue(character, out var d) ? new Dictionary<string, long>(d) : null;
    }

    /// <summary>Kopie für den Hintergrund-Thread (flach; Einträge werden nach dem Anlegen nicht mehr verändert).</summary>
    private LedgerData Copy() => new()
    {
        Entries = new List<LedgerEntry>(Data.Entries),
        Snapshots = Data.Snapshots.ToDictionary(k => k.Key, v => new List<GilSnapshot>(v.Value)),
        Retainers = Data.Retainers.ToDictionary(k => k.Key, v => new Dictionary<string, long>(v.Value)),
        RetainerMarkets = new(Data.RetainerMarkets),
        ActiveRetainerBalances = new(Data.ActiveRetainerBalances),
        PendingRetainerListings = new(Data.PendingRetainerListings),
        UnresolvedPurchaseEvidence = new(Data.UnresolvedPurchaseEvidence),
        Transfers = Data.Transfers.Select(t => t.Copy()).ToList(),
        Sessions = Data.Sessions.ToDictionary(k => k.Key, v => new DaySession { Day = v.Value.Day, StartGil = v.Value.StartGil }),
    };

    private void Write(LedgerData copy, string target)
    {
        lock (writeLock)
        {
            // Höchstens einmal pro Tag eine Sicherung der bisherigen Datei anlegen.
            try
            {
                var bak = target + ".bak";
                if (File.Exists(target) &&
                    (!File.Exists(bak) || (DateTime.UtcNow - File.GetLastWriteTimeUtc(bak)).TotalHours >= 24))
                    File.Copy(target, bak, true);
            }
            catch { /* Sicherung ist optional */ }

            var tmp = target + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(copy, JsonOpts));
            File.Move(tmp, target, true);
        }
    }

    /// <summary>
    /// Speichert im Hintergrund, aber nur wenn es Änderungen gibt und das Intervall abgelaufen ist
    /// (oder force gesetzt ist).
    /// </summary>
    public void SaveIfDue(bool force)
    {
        if (!dirty) return;

        var now = Environment.TickCount64;
        if (!force && now - lastSaveTick < Math.Max(1, SaveIntervalMinutes) * 60_000L) return;
        if (Interlocked.CompareExchange(ref saving, 1, 0) != 0) return;

        LedgerData copy;
        string target;
        lock (sync)
        {
            copy = Copy();
            target = path;
            dirty = false;
        }
        lastSaveTick = now;

        _ = Task.Run(() =>
        {
            try { Write(copy, target); }
            catch (Exception ex)
            {
                dirty = true;
                Plugin.Log.Error(ex, "ledger.json konnte nicht gespeichert werden.");
            }
            finally { Interlocked.Exchange(ref saving, 0); }
        });
    }

    /// <summary>Speichert sofort und wartet darauf (beim Entladen des Plugins und beim Ordnerwechsel).</summary>
    public void Flush()
    {
        var sw = Stopwatch.StartNew();
        while (Interlocked.CompareExchange(ref saving, 1, 0) != 0)
        {
            if (sw.ElapsedMilliseconds > 5000) break;
            Thread.Sleep(10);
        }

        try
        {
            if (!dirty) return;
            LedgerData copy;
            string target;
            lock (sync)
            {
                copy = Copy();
                target = path;
                dirty = false;
            }
            Write(copy, target);
            lastSaveTick = Environment.TickCount64;
        }
        catch (Exception ex)
        {
            dirty = true;
            Plugin.Log.Error(ex, "ledger.json konnte nicht gespeichert werden.");
        }
        finally
        {
            Interlocked.Exchange(ref saving, 0);
        }
    }

    /// <summary>
    /// Ändert Daten- und Export-Ordner. Leer = Standard. Liegt im neuen Datenordner schon eine ledger.json,
    /// wird diese geladen, sonst werden die aktuellen Daten dorthin geschrieben.
    /// </summary>
    public (bool Ok, string Message) SetPaths(string? newData, string? newExport)
    {
        var data = string.IsNullOrWhiteSpace(newData) ? defaultDir : newData.Trim();
        var export = newExport?.Trim() ?? "";
        var info = "";

        if (!string.Equals(data, dataDir, StringComparison.OrdinalIgnoreCase))
        {
            var err = Prepare(data);
            if (err != null) return (false, L.F("err.dataFolder", err));

            Flush(); // aktuellen Stand noch im alten Ordner sichern

            var target = Path.Combine(data, "ledger.json");
            var existed = File.Exists(target);

            lock (sync)
            {
                dataDir = data;
                path = target;
            }

            if (existed)
            {
                Load();
                dirty = false;
                info = L.T("msg.loaded");
            }
            else
            {
                lock (sync) MarkDirty();
                Flush();
                info = L.T("msg.written");
            }
        }

        if (export.Length > 0 && !Path.IsPathRooted(export))
            return (false, L.T("err.exportRooted"));
        exportDirCustom = export;

        return (true, info.Length > 0 ? info : L.T("msg.applied"));
    }

    // ---------- Schreiben ----------

    private static bool IsMergeSource(string s) => s is EntrySources.Chat or EntrySources.Npc or EntrySources.SoldToRetainer;

    private static readonly TimeSpan RetainerMatchWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan LateRetainerNoticeWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DirectSaleLogLag = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DirectSaleSettleWindow = TimeSpan.FromSeconds(4);
    private DateTime? retainerReconcileAfter = DateTime.UtcNow;

    private sealed record PurchaseHint(string Character, uint ItemId, string ItemName, int Quantity, long Cost, DateTime At);

    private readonly List<PurchaseHint> purchaseHints = [];
    private static readonly TimeSpan PurchaseHintWindow = TimeSpan.FromSeconds(90);

    private static bool Unitemized(LedgerEntry e) =>
        e.Kind == EntryKind.Purchase && e.Source == EntrySources.Market && e.ItemId == 0 && string.IsNullOrWhiteSpace(e.ItemName);

    /// <summary>
    /// The purchaser knows exactly what it bought. Names the matching unitemized Market debit (same character, exact cost),
    /// whether the debit was recorded before or after this call.
    /// </summary>
    public void HintPurchase(string character, uint itemId, string itemName, int quantity, long cost)
    {
        lock (sync)
        {
            var now = DateTime.UtcNow;
            purchaseHints.RemoveAll(h => now - h.At > PurchaseHintWindow);
            for (var i = Data.Entries.Count - 1; i >= 0 && i >= Data.Entries.Count - 60; i--)
            {
                var existing = Data.Entries[i];
                if (!Unitemized(existing) || existing.Character != character || existing.TotalGil != cost ||
                    (now - existing.TimeUtc).Duration() > PurchaseHintWindow) continue;
                existing.ItemId = itemId;
                existing.ItemName = itemName;
                existing.Quantity = Math.Max(1, quantity);
                Plugin.Log?.Debug($"[Purchases] hint named an existing debit: {quantity} × {itemName} for {cost} gil ({character})");
                MarkDirty();
                MatchTransfers();
                return;
            }
            purchaseHints.Add(new PurchaseHint(character, itemId, itemName, quantity, cost, now));
            Plugin.Log?.Debug($"[Purchases] hint stored: {quantity} × {itemName} for {cost} gil ({character})");
        }
    }

    private void ApplyPurchaseHint(LedgerEntry e)
    {
        if (!Unitemized(e)) return;
        var index = purchaseHints.FindIndex(h => h.Character == e.Character && h.Cost == e.TotalGil &&
            (DateTime.UtcNow - h.At) <= PurchaseHintWindow);
        if (index < 0) return;
        var hint = purchaseHints[index];
        purchaseHints.RemoveAt(index);
        e.ItemId = hint.ItemId;
        e.ItemName = hint.ItemName;
        e.Quantity = Math.Max(1, hint.Quantity);
        Plugin.Log?.Debug($"[Purchases] hint named a new debit: {hint.Quantity} × {hint.ItemName} for {hint.Cost} gil ({e.Character})");
    }

    public void AddEntry(LedgerEntry e)
    {
        lock (sync)
        {
            ApplyPurchaseHint(e);
            AddEntryCore(e);
            MatchTransfers();
        }
    }

    private void AddEntryCore(LedgerEntry e)
    {
        lock (sync)
        {
            if (e.Source == EntrySources.Retainer && e.ReportedSaleGil is long reported)
            {
                var counterpart = Data.Entries.FindLast(existing => existing.Source == EntrySources.Retainer &&
                    !existing.Paired && (existing.RetainerSaleLogId == 0) != (e.RetainerSaleLogId == 0) &&
                    existing.Character == e.Character &&
                    (existing.ItemId == e.ItemId ||
                        ((existing.ItemId == 0 || e.ItemId == 0) && e.ItemName.Length > 0 &&
                         string.Equals(existing.ItemName, e.ItemName, StringComparison.OrdinalIgnoreCase))) &&
                    existing.IsHq == e.IsHq && existing.Quantity == e.Quantity &&
                    (e.TimeUtc - (existing.RetainerNoticeTimeUtc ?? existing.TimeUtc)).Duration() <= TimeSpan.FromSeconds(3) &&
                    existing.ReportedSaleGil is long other &&
                    (existing.RetainerSaleLogId != 0
                        ? reported >= other && other >= reported * 0.95m
                        : other >= reported && reported >= other * 0.95m));
                if (counterpart != null)
                {
                    var net = e.RetainerSaleLogId != 0 ? e : counterpart;
                    var notice = e.RetainerSaleLogId == 0 ? e : counterpart;
                    e.Id = counterpart.Id;
                    e.TimeUtc = counterpart.TimeUtc < e.TimeUtc ? counterpart.TimeUtc : e.TimeUtc;
                    e.RetainerNoticeTimeUtc = counterpart.RetainerNoticeTimeUtc;
                    if (e.RetainerNoticeTimeUtc.HasValue) e.TimeUtc = counterpart.TimeUtc;
                    e.Paired = true;
                    e.Retainer = counterpart.Retainer;
                    e.ItemId = net.ItemId;
                    e.TotalGil = counterpart.Retainer.Length == 0 ? net.TotalGil : counterpart.TotalGil;
                    e.ReportedSaleGil = notice.ReportedSaleGil;
                    e.RetainerSaleLogId = net.RetainerSaleLogId;
                    ReplaceEntries([counterpart], [e]);
                    retainerReconcileAfter = DateTime.UtcNow.AddSeconds(2);
                    return;
                }

                var inferred = Data.Entries.Where(existing => existing.Source == EntrySources.Retainer &&
                    existing.ListingGrossGil.HasValue && !existing.ReportedSaleGil.HasValue &&
                    existing.Character == e.Character && existing.ItemId == e.ItemId &&
                    existing.IsHq == e.IsHq && existing.Quantity == e.Quantity &&
                    (existing.TotalGil == reported || existing.ListingGrossGil == reported) &&
                    e.TimeUtc >= existing.TimeUtc && e.TimeUtc - existing.TimeUtc <=
                        (existing.RetainerBalanceBeforeUtc.HasValue ? LateRetainerNoticeWindow : TimeSpan.FromSeconds(5)))
                    .Take(2).ToList();
                if (inferred.Count == 1)
                {
                    e.TotalGil = inferred[0].TotalGil;
                    e.Retainer = inferred[0].Retainer;
                    ReplaceEntries(inferred, [e]);
                    return;
                }
            }

            // Combine NPC sales detected by both the wallet and the formatted sale message.
            if (e.Kind == EntryKind.Sale && e.TotalGil > 0 && IsMergeSource(e.Source))
            {
                for (var i = Data.Entries.Count - 1; i >= 0 && i >= Data.Entries.Count - 30; i--)
                {
                    var o = Data.Entries[i];
                    if (o.Paired || o.Kind != e.Kind || o.Source == e.Source || !IsMergeSource(o.Source)) continue;
                    if (o.Source != EntrySources.Chat && e.Source != EntrySources.Chat) continue;
                    if (o.Character != e.Character || o.TotalGil != e.TotalGil) continue;
                    if (Math.Abs((e.TimeUtc - o.TimeUtc).TotalSeconds) > 15) continue;

                    var chat = e.Source == EntrySources.Chat ? e : o.Source == EntrySources.Chat ? o : null;
                    var direct = o.Source == EntrySources.SoldToRetainer ? o : e.Source == EntrySources.SoldToRetainer ? e : null;
                    var from = direct ?? (chat != null && !string.IsNullOrEmpty(chat.ItemName) ? chat
                             : string.IsNullOrEmpty(o.ItemName) && !string.IsNullOrEmpty(e.ItemName) ? e
                             : null);
                    var merged = o.Copy();
                    if (from != null && !ReferenceEquals(from, o))
                    {
                        merged.ItemId = from.ItemId;
                        merged.ItemName = from.ItemName;
                        merged.IsHq = from.IsHq;
                        merged.Quantity = Math.Max(1, from.Quantity);
                    }

                    if (o.Source == EntrySources.Chat) merged.Source = e.Source;
                    if (direct?.DirectSale is { } directEvidence)
                    {
                        merged.DirectSale = directEvidence;
                        merged.Retainer = direct.Retainer;
                    }
                    merged.Paired = true;
                    Data.Entries[i] = merged;
                    MarkDirty();
                    return;
                }
            }

            if (e.Source == EntrySources.Retainer && SpecialItems.IsRetainerLump(e.ItemName))
            {
                e.PayoutStatus = Data.RetainerMarkets.Values.Any(s => s.Character == e.Character && s.Retainer == e.Retainer)
                    ? RetainerPayoutStatus.WaitingForListings : RetainerPayoutStatus.NoBaseline;
                e.PossibleDuplicatePayout |= Data.Entries.Any(n => IsPayoutNotice(e, n));
            }
            Data.Entries.Add(e);
            if (e.Source == EntrySources.Retainer && e.ReportedSaleGil > 0)
            {
                var overlaps = Data.Entries.Where(p => !p.PossibleDuplicatePayout &&
                    p.Source == EntrySources.Retainer && SpecialItems.IsRetainerLump(p.ItemName) &&
                    IsPayoutNotice(p, e)).ToList();
                foreach (var payout in overlaps)
                    ReplaceEntries([payout], [payout.WithPossibleDuplicatePayout()]);
            }
            if (e.Source == EntrySources.Retainer)
                retainerReconcileAfter = DateTime.UtcNow.AddSeconds(2);
            MarkDirty();
        }
    }

    public void ReconcileRetainerSales(DateTime now)
    {
        lock (sync)
        {
            if (retainerReconcileAfter is not { } due || now < due) return;
            retainerReconcileAfter = null;

            foreach (var payout in Data.Entries.Where(e => e.AwaitingDirectSale ||
                         (e.PayoutStatus == RetainerPayoutStatus.DirectSaleOverlap && e.Correction == null))
                         .OrderBy(e => e.TimeUtc).ToList())
            {
                var dueAt = payout.TimeUtc + DirectSaleSettleWindow;
                if (now < dueAt)
                {
                    retainerReconcileAfter = retainerReconcileAfter is not { } scheduled || dueAt < scheduled ? dueAt : scheduled;
                    continue;
                }
                SettleDirectRetainerPayout(payout);
            }
            RetrySavedListingMatches();
            var payouts = Data.Entries.Where(e => e.Source == EntrySources.Retainer && SpecialItems.IsRetainerLump(e.ItemName) &&
                !e.AwaitingDirectSale && e.PayoutStatus != RetainerPayoutStatus.DirectSaleOverlap &&
                (e.PossibleDuplicatePayout || e.TimeUtc >= now - RetainerMatchWindow)).ToList();
            var notices = Data.Entries.Where(e => e.Source == EntrySources.Retainer && e.ReportedSaleGil > 0 && e.Retainer.Length == 0)
                .OrderBy(e => e.TimeUtc).ToList();
            var matches = payouts.Select(p =>
            {
                if (p.MatchingDetails is { } details)
                {
                    var listingSales = RetainerSaleMatch.Find(details.Candidates.ToList(), details.ComparedGil, out var listingAmbiguous);
                    if (listingSales.Count > 0 || listingAmbiguous)
                        return (Payout: p, Sales: new List<LedgerEntry>(), Rate: 0, Ambiguous: true);
                }
                var sales = MatchRetainerPayout(p, notices, out var rate, out var ambiguous);
                return (Payout: p, Sales: sales, Rate: rate, Ambiguous: ambiguous);
            }).ToList();

            foreach (var match in matches)
            {
                // An equally plausible payout from another retainer doesn't identify who sold these items.
                if (match.Sales.Count == 0 || matches.Any(other => other.Payout != match.Payout &&
                    (other.Sales.Any(match.Sales.Contains) ||
                     (other.Ambiguous && match.Sales.Any(n => IsPayoutNotice(other.Payout, n))))))
                    continue;

                var retainer = SpecialItems.RetainerNameOf(match.Payout.ItemName);
                var itemized = new List<LedgerEntry>();
                foreach (var sale in match.Sales)
                {
                    itemized.Add(new LedgerEntry
                    {
                        Id = sale.Id,
                        TimeUtc = sale.TimeUtc,
                        Kind = sale.Kind,
                        ItemId = sale.ItemId,
                        ItemName = sale.ItemName,
                        IsHq = sale.IsHq,
                        Quantity = sale.Quantity,
                        TotalGil = NoticeNet(sale, match.Rate),
                        ReportedSaleGil = sale.ReportedSaleGil,
                        RetainerSaleLogId = sale.RetainerSaleLogId,
                        Paired = sale.Paired,
                        Character = sale.Character,
                        Source = sale.Source,
                        Retainer = retainer,
                    });
                }
                ReplaceEntries(match.Sales.Append(match.Payout), itemized);
            }
        }
    }

    internal List<RetainerMarketSnapshot> RetainerMarketSnapshots()
    {
        lock (sync) return Data.RetainerMarkets.Values.ToList();
    }

    internal RetainerMarketSnapshot? ApplyRetainerListingPrice(ulong characterId, ulong retainerId,
        RetainerMarketListing listing, long price)
    {
        if (price <= 0) return null;
        return ApplyRetainerListingEdit(characterId, retainerId, listing, listing with { UnitPrice = price });
    }

    internal RetainerMarketSnapshot? ApplyRetainerListingEdit(ulong characterId, ulong retainerId,
        RetainerMarketListing? previous, RetainerMarketListing? next, RetainerMarketSnapshot? firstScan = null)
    {
        lock (sync)
        {
            if (!Data.RetainerMarkets.TryGetValue(retainerId, out var snapshot))
                snapshot = firstScan;
            if (snapshot == null || snapshot.CharacterId != characterId || snapshot.RetainerId != retainerId ||
                (previous == null && next == null) ||
                (previous != null && !snapshot.Listings.Contains(previous)) ||
                (previous == null && snapshot.Listings.Any(l => l.Slot == next!.Slot))) return null;
            if (previous == next) return snapshot;

            var listings = snapshot.Listings.Where(l => l != previous).ToList();
            if (next != null) listings.Add(next);
            var updated = snapshot with { Listings = listings.OrderBy(l => l.Slot).ToArray() };
            Data.RetainerMarkets[retainerId] = updated;
            // Preserve the comparison boundary, but apply known edits to its listings so cancellations aren't sales.
            var now = DateTime.UtcNow;
            var hasPending = Data.PendingRetainerListings.TryGetValue(retainerId, out var pending) &&
                pending.Before.CharacterId == characterId && pending.UntilUtc >= now;
            if (previous != null || hasPending)
            {
                var before = hasPending ? pending!.Before : snapshot;
                var baseline = before.Listings.ToList();
                if (previous == null || baseline.Remove(previous))
                {
                    if (next != null) baseline.Add(next);
                    var exclusions = (hasPending ? pending!.Exclusions : null)?.ToList() ?? [];
                    if (previous != null)
                        exclusions.Add(new RetainerListingExclusion(previous, next == null ? "Confirmed removal" : "Confirmed reprice"));
                    Data.PendingRetainerListings[retainerId] = new PendingRetainerListings(
                        before with { Listings = baseline.OrderBy(l => l.Slot).ToArray() },
                        hasPending ? pending!.UntilUtc : now + RetainerMatchWindow, exclusions.TakeLast(40).ToArray());
                }
            }
            MarkDirty();
            return updated;
        }
    }

    internal void ApplyRetainerMarketSnapshot(RetainerMarketSnapshot next, bool trackSales)
    {
        lock (sync)
        {
            if (Data.RetainerMarkets.TryGetValue(next.RetainerId, out var previous))
            {
                if (previous.TimeUtc >= next.TimeUtc) return;
                if (trackSales && previous.CharacterId == next.CharacterId)
                {
                    var changed = !previous.Listings.SequenceEqual(next.Listings);
                    var cutoff = next.TimeUtc - RetainerMatchWindow;
                    var preserve = Data.PendingRetainerListings.TryGetValue(next.RetainerId, out var pending) &&
                        pending.UntilUtc >= next.TimeUtc;
                    var before = preserve ? pending!.Before : previous;
                    var payouts = RetainerPayouts(before, next);
                    var recentPayout = payouts.Any(e => e.TimeUtc >= cutoff);

                    if (changed || preserve)
                    {
                        var status = ItemizeRetainerPayout(before, next, payouts, preserve ? pending!.Exclusions : null, out var details);
                        if (status == RetainerPayoutStatus.Unknown)
                            Data.PendingRetainerListings.Remove(next.RetainerId);
                        else
                        {
                            SetPayoutStatus(payouts, status, details);
                            if (status == RetainerPayoutStatus.DirectSaleOverlap)
                                retainerReconcileAfter ??= next.TimeUtc;
                            Data.PendingRetainerListings[next.RetainerId] = new PendingRetainerListings(
                                before, preserve ? pending!.UntilUtc : next.TimeUtc + RetainerMatchWindow,
                                preserve ? pending!.Exclusions : null);
                        }
                    }
                    else if (recentPayout)
                    {
                        // Gil can refresh before listings. Keep the earlier reconciliation boundary.
                        Data.PendingRetainerListings[next.RetainerId] = new PendingRetainerListings(previous,
                            payouts.Max(e => e.TimeUtc) + RetainerMatchWindow);
                        SetPayoutStatus(payouts.Where(e => !e.AwaitingDirectSale &&
                                e.PayoutStatus != RetainerPayoutStatus.DirectSaleOverlap).ToList(), RetainerPayoutStatus.NoMatch,
                             new RetainerMatchingDetails(previous.TimeUtc, next.TimeUtc, payouts.Sum(e => e.TotalGil), [], []));
                    }
                    else Data.PendingRetainerListings.Remove(next.RetainerId);
                }
                else Data.PendingRetainerListings.Remove(next.RetainerId);
            }

            Data.RetainerMarkets[next.RetainerId] = next;
            MarkDirty();
        }
    }

    internal bool ObserveRetainerBalance(RetainerMarketSnapshot snapshot, bool trackSales, bool isTransfer, bool fromBellList)
    {
        lock (sync)
        {
            Data.ActiveRetainerBalances.TryGetValue(snapshot.RetainerId, out var previous);
            if (previous?.Character != snapshot.Character) previous = null;
            if (previous != null && previous.ObservedUtc >= snapshot.TimeUtc) return false;
            if (previous is { ObservedUtc: var observed } && observed != default &&
                previous.Gil == snapshot.Gil && previous.FromBellList == fromBellList) return false;

            if (trackSales && !isTransfer)
            {
                var before = previous?.Gil;
                DateTime? beforeUtc = previous is { UnchangedSinceUtc: var since } && since != default ? since : null;
                // Upgrade old listing baselines without recording money already picked up by list polling.
                if (before == null && Data.RetainerMarkets.TryGetValue(snapshot.RetainerId, out var baseline) &&
                    baseline.CharacterId == snapshot.CharacterId)
                {
                    before = baseline.Gil;
                    var recorded = Data.Entries.Where(e => e.Source == EntrySources.Retainer &&
                        e.Character == snapshot.Character && e.Retainer == snapshot.Retainer &&
                        e.TimeUtc > baseline.TimeUtc).Sum(e => e.CountedGil);
                    before += recorded;
                    beforeUtc = baseline.TimeUtc;
                }
                if (before == null && Data.Retainers.TryGetValue(snapshot.Character, out var balances) &&
                    balances.TryGetValue(snapshot.Retainer, out var savedGil))
                    before = savedGil;
                if (beforeUtc == null && Data.RetainerMarkets.TryGetValue(snapshot.RetainerId, out var savedMarket) &&
                    savedMarket.CharacterId == snapshot.CharacterId && savedMarket.TimeUtc <= snapshot.TimeUtc)
                    beforeUtc = savedMarket.TimeUtc;

                if (before is long known && snapshot.Gil > known)
                {
                    var evidence = new RetainerBalanceEvidence(snapshot.RetainerId,
                        previous?.ObservedUtc is { } observedUtc && observedUtc != default ? observedUtc : beforeUtc ?? snapshot.TimeUtc,
                        known, snapshot.Gil);
                    var awaitDirectSale = !fromBellList || previous is { FromBellList: false } ||
                        DirectSaleCandidates(snapshot.Character, evidence, snapshot.TimeUtc).Any();
                    AddEntry(new LedgerEntry
                    {
                        TimeUtc = snapshot.TimeUtc,
                        Kind = EntryKind.Sale,
                        Source = EntrySources.Retainer,
                        Character = snapshot.Character,
                        Retainer = snapshot.Retainer,
                        ItemName = SpecialItems.Retainer(snapshot.Retainer),
                        TotalGil = snapshot.Gil - known,
                        RetainerBalanceBeforeUtc = beforeUtc ?? snapshot.TimeUtc - RetainerMatchWindow,
                        BalanceEvidence = evidence,
                        AwaitingDirectSale = awaitDirectSale,
                        PossibleDuplicatePayout = awaitDirectSale,
                    });
                }
            }

            var unchangedSince = previous?.Gil == snapshot.Gil && previous.UnchangedSinceUtc != default
                ? previous.UnchangedSinceUtc : snapshot.TimeUtc;
            Data.ActiveRetainerBalances[snapshot.RetainerId] = new ActiveRetainerBalance(snapshot.Character,
                snapshot.Retainer, snapshot.Gil, snapshot.TimeUtc, fromBellList, unchangedSince);
            if (!Data.Retainers.TryGetValue(snapshot.Character, out var retainers))
                Data.Retainers[snapshot.Character] = retainers = new();
            retainers[snapshot.Retainer] = snapshot.Gil;
            MarkDirty();
            return true;
        }
    }

    private IEnumerable<LedgerEntry> DirectSaleCandidates(string character, RetainerBalanceEvidence balance, DateTime at)
        => Data.Entries.Where(e => e.Source == EntrySources.SoldToRetainer && e.Character == character &&
            e.DirectSale is { SettledUtc: null } sale && sale.RetainerId == balance.RetainerId &&
            sale.At >= balance.BeforeUtc && sale.At <= at + DirectSaleLogLag &&
            (e.Correction == null || (e.Correction.TotalGil == null && e.Correction.Source == null &&
                e.Correction.Kind == null && e.Correction.Character == null)));

    internal DirectSaleWalletMatch SettleDirectSaleWallet(string character, long gil, DateTime before, DateTime at,
        ulong retainerId)
    {
        lock (sync)
        {
            var nearby = Data.Entries.Where(e => e.Source == EntrySources.SoldToRetainer && e.Character == character &&
                e.Kind == EntryKind.Sale && e.TotalGil > 0 && e.DirectSale is { SettledUtc: null } sale &&
                (retainerId == 0 || sale.RetainerId == retainerId) &&
                (sale.At - at).Duration() <= TimeSpan.FromMilliseconds(750) &&
                (e.Correction == null || (e.Correction.TotalGil == null && e.Correction.Source == null &&
                    e.Correction.Kind == null && e.Correction.Character == null && e.Correction.TimeUtc == null)))
                .OrderBy(e => e.DirectSale!.At).ToList();

            // Prefer the sales between the actual wallet reads over equally priced sales in neighboring samples.
            var interval = nearby.Where(e => e.DirectSale!.At > before && e.DirectSale.At <= at).ToList();
            List<LedgerEntry>? match = interval.Sum(e => e.TotalGil) == gil &&
                interval.Select(e => e.DirectSale!.RetainerId).Distinct().Count() == 1 ? interval : null;
            if (match == null)
            {
                // The game log may arrive on either side of the wallet read.
                for (var start = 0; start < nearby.Count; start++)
                {
                    long total = 0;
                    var id = nearby[start].DirectSale!.RetainerId;
                    for (var end = start; end < nearby.Count && total < gil && nearby[end].DirectSale!.RetainerId == id; end++)
                    {
                        total += nearby[end].TotalGil;
                        if (total != gil) continue;
                        if (match != null) return DirectSaleWalletMatch.Ambiguous;
                        match = nearby.GetRange(start, end - start + 1);
                    }
                }
            }
            if (match == null) return DirectSaleWalletMatch.None;
            foreach (var sale in match)
            {
                var settled = sale.Copy();
                settled.DirectSale = sale.DirectSale! with { SettledUtc = at, Wallet = true };
                Data.Entries[Data.Entries.IndexOf(sale)] = settled;
            }
            MarkDirty();
            return DirectSaleWalletMatch.Matched;
        }
    }

    private void SettleDirectRetainerPayout(LedgerEntry payout)
    {
        if (payout.BalanceEvidence is not { } balance) return;
        var candidates = DirectSaleCandidates(payout.Character, balance, payout.TimeUtc).ToList();
        var onTime = candidates.Where(sale => sale.DirectSale!.At <= payout.TimeUtc).ToList();
        if (onTime.Sum(sale => sale.TotalGil) == payout.TotalGil) candidates = onTime;
        var resolved = payout.Copy();
        resolved.AwaitingDirectSale = false;
        var directGil = candidates.Sum(sale => sale.TotalGil);
        var remainder = payout.TotalGil - directGil;
        var details = payout.MatchingDetails;
        var notices = Data.Entries.Any(notice => IsPayoutNotice(payout, notice));
        var marketListings = details?.Candidates.ToList() ?? [];
        var wholeMarketMatch = RetainerSaleMatch.Find(marketListings, payout.TotalGil, out var wholeAmbiguous).Count > 0;
        var remainderMatches = remainder > 0 && details?.ComparedGil == payout.TotalGil &&
            RetainerSaleMatch.Find(marketListings, remainder, out var remainderAmbiguous).Count > 0 && !remainderAmbiguous;

        if (candidates.Count == 0)
        {
            resolved.PossibleDuplicatePayout = notices;
            if (resolved.PayoutStatus == RetainerPayoutStatus.DirectSaleOverlap)
                resolved.PayoutStatus = RetainerPayoutStatus.Ambiguous;
            ReplaceEntries([payout], [resolved]);
            return;
        }
        if (payout.Correction != null || wholeMarketMatch || wholeAmbiguous ||
            (remainder == 0 ? notices : !remainderMatches))
        {
            if (!payout.AwaitingDirectSale && payout.PayoutStatus == RetainerPayoutStatus.DirectSaleOverlap) return;
            resolved.PayoutStatus = RetainerPayoutStatus.DirectSaleOverlap;
            resolved.BalanceEvidence = balance with { CandidateDirectGil = directGil };
            ReplaceEntries([payout], [resolved]);
            return;
        }

        var usedBalance = balance with { DirectGil = directGil, CandidateDirectGil = directGil };
        var replacements = candidates.Select(sale =>
        {
            var settled = sale.Copy();
            settled.DirectSale = sale.DirectSale! with { SettledUtc = payout.TimeUtc };
            settled.BalanceEvidence = usedBalance;
            return settled;
        }).ToList();
        if (remainder > 0)
        {
            resolved.TotalGil = remainder;
            resolved.BalanceEvidence = usedBalance;
            resolved.PossibleDuplicatePayout = notices;
            resolved.PayoutStatus = RetainerPayoutStatus.Ambiguous;
            resolved.MatchingDetails = details! with { ComparedGil = remainder };
            replacements.Add(resolved);
        }
        // All of these sale rows retain their IDs and corrections; only the overlapping payout is removed or reduced.
        var settledIds = candidates.Select(sale => sale.Id).Append(payout.Id).ToHashSet();
        Data.Entries.RemoveAll(entry => settledIds.Contains(entry.Id));
        Data.Entries.AddRange(replacements);
        MarkDirty();
        if (remainder > 0)
            ApplyListingSales(payout.Character, payout.Retainer, [resolved], resolved.MatchingDetails!);
    }

    internal List<(LedgerEntry Payout, LedgerEntry Sale)> PreviewDirectRetainerRepair()
    {
        lock (sync)
        {
            // Legacy direct sales have no retainer ID; only offer exact, unique pairs for review.
            var sales = Data.Entries.Where(e => e.Source == EntrySources.SoldToRetainer && e.Kind == EntryKind.Sale &&
                e.ItemId != 0 && e.Correction == null).ToList();
            var matches = (from payout in Data.Entries
                           where payout.Source == EntrySources.Retainer && payout.Kind == EntryKind.Sale &&
                               payout.ManuallyItemized && payout.ItemId == 0 && payout.Correction == null &&
                               !payout.PossibleDuplicatePayout && !string.IsNullOrWhiteSpace(payout.Retainer) &&
                               payout.ItemName.Trim().ToLowerInvariant() is "unknown" or "unlnown"
                           from sale in sales
                           where sale.Character == payout.Character && sale.TotalGil == payout.TotalGil &&
                               (sale.Retainer.Length == 0 || sale.Retainer == payout.Retainer) &&
                               (sale.TimeUtc - payout.TimeUtc).Duration() <= TimeSpan.FromMilliseconds(500)
                           select (Payout: payout, Sale: sale)).ToList();
            var byPayout = matches.ToLookup(pair => pair.Payout.Id);
            var bySale = matches.ToLookup(pair => pair.Sale.Id);
            return matches.Where(pair => byPayout[pair.Payout.Id].Count() == 1 && bySale[pair.Sale.Id].Count() == 1)
                .OrderBy(pair => pair.Payout.TimeUtc).ToList();
        }
    }

    internal bool TryRepairDirectRetainerPayouts(IReadOnlyList<(LedgerEntry Payout, LedgerEntry Sale)> preview)
    {
        lock (sync)
        {
            if (preview.Count == 0 || !preview.SequenceEqual(PreviewDirectRetainerRepair())) return false;
            return ReplaceEntries(preview.Select(pair => pair.Payout),
                preview.Select(pair => pair.Payout.WithPossibleDuplicatePayout()));
        }
    }

    internal long? ActiveRetainerGil(string character, ulong retainerId)
    {
        lock (sync)
            return Data.ActiveRetainerBalances.TryGetValue(retainerId, out var balance) &&
                balance.Character == character ? balance.Gil : null;
    }

    internal void ApplyRetainerWithdrawal(string character, ulong retainerId, long before, long amount,
        DateTime requestedUtc, DateTime observedUtc)
    {
        lock (sync)
        {
            if (!Data.ActiveRetainerBalances.TryGetValue(retainerId, out var current) ||
                current.Character != character || current.Gil != before || current.ObservedUtc > requestedUtc)
                return; // A newer active inventory sample already superseded the pre-withdrawal balance.

            var after = before - amount;
            Data.ActiveRetainerBalances[retainerId] = current with
            {
                Gil = after, ObservedUtc = observedUtc, UnchangedSinceUtc = observedUtc,
            };
            if (Data.Retainers.TryGetValue(character, out var retainers)) retainers[current.Retainer] = after;
            MarkDirty();
        }
    }

    private List<LedgerEntry> RetainerPayouts(RetainerMarketSnapshot before, RetainerMarketSnapshot next)
        => Data.Entries.Where(e => e.Source == EntrySources.Retainer && e.Character == next.Character &&
            e.ItemName == SpecialItems.Retainer(next.Retainer) && e.TimeUtc > before.TimeUtc &&
            e.TimeUtc <= next.TimeUtc).ToList();

    private void SetPayoutStatus(List<LedgerEntry> payouts, RetainerPayoutStatus status, RetainerMatchingDetails? details)
    {
        var changed = payouts.Where(e => e.PayoutStatus != status || details != null).ToList();
        if (changed.Count > 0) ReplaceEntries(changed, changed.Select(e => e.WithPayoutStatus(status, details)));
    }

    private RetainerPayoutStatus ItemizeRetainerPayout(RetainerMarketSnapshot previous, RetainerMarketSnapshot next,
        List<LedgerEntry> payouts, IReadOnlyList<RetainerListingExclusion>? knownExclusions, out RetainerMatchingDetails? details)
    {
        details = null;
        if (payouts.Count == 0) return RetainerPayoutStatus.WaitingForListings;
        var remaining = next.Listings.Select(l => (l.ItemId, l.IsHq, l.Quantity, l.UnitPrice)).ToList();
        var missing = new List<RetainerMarketListing>();
        foreach (var listing in previous.Listings)
        {
            var index = remaining.IndexOf((listing.ItemId, listing.IsHq, listing.Quantity, listing.UnitPrice));
            if (index >= 0) remaining.RemoveAt(index);
            else missing.Add(listing);
        }

        // A new or repriced listing of the same item cannot reliably be distinguished from a sale and relist.
        var exclusions = knownExclusions?.ToList() ?? [];
        exclusions.AddRange(missing.Where(l => remaining.Any(r => r.ItemId == l.ItemId && r.IsHq == l.IsHq))
            .Select(l => new RetainerListingExclusion(l, "Reprice or replacement could not be distinguished from a sale")));
        missing.RemoveAll(l => exclusions.Any(e => e.Listing == l));
        var total = payouts.Sum(e => e.TotalGil);
        details = new RetainerMatchingDetails(previous.TimeUtc, next.TimeUtc, total, missing.ToArray(), exclusions.ToArray());
        return payouts.Any(e => e.AwaitingDirectSale || e.PayoutStatus == RetainerPayoutStatus.DirectSaleOverlap)
            ? RetainerPayoutStatus.DirectSaleOverlap : ApplyListingSales(next.Character, next.Retainer, payouts, details);
    }

    private void RetrySavedListingMatches()
    {
        // Persisted diagnostics contain the exact pre/post listing comparison, even after later scans.
        var groups = Data.Entries.Where(e => e.Source == EntrySources.Retainer && SpecialItems.IsRetainerLump(e.ItemName) &&
            !e.AwaitingDirectSale && e.PayoutStatus == RetainerPayoutStatus.Ambiguous && e.MatchingDetails != null)
            .GroupBy(e => (e.Character, e.Retainer, e.MatchingDetails!.BeforeUtc, e.MatchingDetails.AfterUtc,
                e.MatchingDetails.ComparedGil)).OrderBy(g => g.Key.AfterUtc).ToList();
        foreach (var group in groups)
        {
            var details = group.First().MatchingDetails!;
            if (group.Sum(e => e.TotalGil) == details.ComparedGil &&
                group.All(e => e.MatchingDetails!.Candidates.SequenceEqual(details.Candidates)))
                ApplyListingSales(group.Key.Character, group.Key.Retainer, group.ToList(), details);
        }
    }

    private RetainerPayoutStatus ApplyListingSales(string character, string retainer, List<LedgerEntry> payouts,
        RetainerMatchingDetails details)
    {
        var sales = RetainerSaleMatch.Find(details.Candidates.ToList(), details.ComparedGil, out var ambiguous);
        if (sales.Count == 0) return ambiguous ? RetainerPayoutStatus.Ambiguous : RetainerPayoutStatus.NoMatch;

        var notices = Data.Entries.Where(e => e.Source == EntrySources.Retainer && e.Character == character &&
            (e.ReportedSaleGil.HasValue || e.ListingGrossGil.HasValue) &&
            (e.Retainer.Length == 0 || e.Retainer == retainer || e.RetainerNoticeTimeUtc.HasValue) &&
            (((e.RetainerNoticeTimeUtc ?? e.TimeUtc) > details.BeforeUtc &&
              (e.RetainerNoticeTimeUtc ?? e.TimeUtc) <= details.AfterUtc) || payouts.Any(p => IsPayoutNotice(p, e))) &&
            sales.Any(s => s.Listing.ItemId == e.ItemId && s.Listing.IsHq == e.IsHq)).ToList();
        var consumed = new List<LedgerEntry>();
        var itemized = new List<LedgerEntry>();
        foreach (var sale in sales)
        {
            var listing = sale.Listing;
            var gross = listing.UnitPrice * listing.Quantity;
            var matches = notices.Where(e => e.ItemId == listing.ItemId && e.IsHq == listing.IsHq &&
                e.Quantity == listing.Quantity && (e.TotalGil == sale.Net ||
                    (e.RetainerSaleLogId == 0 && e.ReportedSaleGil == gross))).ToList();
            if (matches.Any(e => e.Retainer == retainer)) return RetainerPayoutStatus.Ambiguous;
            var free = matches.Where(e => e.Retainer.Length == 0 && !consumed.Contains(e)).OrderBy(e => e.TimeUtc).ToList();
            var notice = free.FirstOrDefault();
            // Identical notices are interchangeable as evidence, but their timestamps do not identify a retainer.
            var uncertainTime = notice != null && matches.Count > 1;
            if (uncertainTime && matches.Any(e => e.TotalGil != notice!.TotalGil ||
                e.ReportedSaleGil != notice.ReportedSaleGil || e.RetainerSaleLogId != notice.RetainerSaleLogId))
                return RetainerPayoutStatus.Ambiguous;
            if (notice != null) consumed.Add(notice);

            itemized.Add(new LedgerEntry
            {
                Id = notice?.Id ?? Guid.NewGuid(),
                TimeUtc = uncertainTime ? payouts.Max(p => p.TimeUtc) : notice?.TimeUtc ?? details.AfterUtc,
                RetainerNoticeTimeUtc = uncertainTime ? notice!.TimeUtc : null,
                Kind = EntryKind.Sale,
                ItemId = listing.ItemId,
                ItemName = notice?.ItemName ?? Items.NameOf(listing.ItemId),
                IsHq = listing.IsHq,
                Quantity = listing.Quantity,
                TotalGil = sale.Net,
                ReportedSaleGil = notice?.ReportedSaleGil,
                RetainerSaleLogId = notice?.RetainerSaleLogId ?? 0,
                Paired = notice?.Paired ?? false,
                ListingGrossGil = notice == null ? gross : null,
                RetainerBalanceBeforeUtc = payouts.Min(p => p.RetainerBalanceBeforeUtc),
                BalanceEvidence = payouts.Count == 1 ? payouts[0].BalanceEvidence : null,
                Character = character,
                Source = EntrySources.Retainer,
                Retainer = retainer,
            });
        }

        return ReplaceEntries(payouts.Concat(consumed), itemized) ? RetainerPayoutStatus.Unknown : RetainerPayoutStatus.Ambiguous;
    }

    internal bool TryItemizePayout(Guid id, IReadOnlyList<PayoutItem> items)
    {
        lock (sync)
        {
            var payout = Data.Entries.Find(e => e.Id == id && e.Source == EntrySources.Retainer &&
                e.Kind == EntryKind.Sale && SpecialItems.IsRetainerLump(e.ItemName));
            if (payout == null || payout.PossibleDuplicatePayout || items.Count == 0 ||
                items.Any(i => string.IsNullOrWhiteSpace(i.Name) || i.Quantity <= 0 || i.Net <= 0 ||
                    i.Net > payout.TotalGil || i.Name.TrimStart().StartsWith('@')) ||
                items.Sum(i => (decimal)i.Net) != payout.TotalGil) return false;

            var retainer = SpecialItems.RetainerNameOf(payout.ItemName);
            return ReplaceEntries([payout], items.Select((item, index) => new LedgerEntry
            {
                Id = index == 0 ? payout.Id : Guid.NewGuid(),
                TimeUtc = payout.TimeUtc,
                Kind = EntryKind.Sale,
                Source = EntrySources.Retainer,
                Character = payout.Character,
                Retainer = retainer,
                ItemId = item.ItemId,
                ItemName = item.Name.Trim(),
                Quantity = item.Quantity,
                IsHq = item.IsHq,
                TotalGil = item.Net,
                ManuallyItemized = true,
            }));
        }
    }

    private static bool IsPayoutNotice(LedgerEntry payout, LedgerEntry notice) =>
        notice.Source == EntrySources.Retainer && notice.ReportedSaleGil > 0 && notice.Retainer.Length == 0 &&
        notice.Character == payout.Character &&
        notice.TimeUtc <= payout.TimeUtc + (payout.RetainerBalanceBeforeUtc.HasValue ? LateRetainerNoticeWindow : RetainerMatchWindow) &&
        notice.TimeUtc >= (payout.RetainerBalanceBeforeUtc ?? payout.TimeUtc - RetainerMatchWindow) &&
        (notice.RetainerSaleLogId != 0 ? notice.TotalGil : notice.TotalGil - notice.TotalGil / 20) <= payout.TotalGil;

    private static long NoticeNet(LedgerEntry notice, int rate) =>
        notice.RetainerSaleLogId != 0 ? notice.TotalGil : notice.TotalGil - (long)((decimal)notice.TotalGil * rate / 100);

    private static List<LedgerEntry> MatchRetainerPayout(LedgerEntry payout, List<LedgerEntry> notices, out int matchedRate,
        out bool ambiguous)
    {
        var candidates = notices.Where(n => IsPayoutNotice(payout, n)).ToList();
        matchedRate = 0;
        ambiguous = candidates.Count > 16;
        if (ambiguous) return [];
        List<LedgerEntry>? match = null;
        // Exact fee schedules. A native notice already reports net and never gets taxed again.
        foreach (var rate in new[] { 0, 3, 5 })
        {
            var totals = new Dictionary<long, int> { [0] = 0 };
            for (var i = 0; i < candidates.Count; i++)
            {
                var net = NoticeNet(candidates[i], rate);
                foreach (var (total, mask) in totals.ToArray())
                {
                    if (net > payout.TotalGil - total) continue;
                    if (!totals.TryAdd(total + net, mask < 0 ? -1 : mask | (1 << i)))
                        totals[total + net] = -1;
                }
            }

            if (!totals.TryGetValue(payout.TotalGil, out var result)) continue;
            if (result < 0) { ambiguous = true; return []; }
            var sales = candidates.Where((_, i) => (result & (1 << i)) != 0).ToList();
            if (match != null && !match.SequenceEqual(sales)) { ambiguous = true; return []; }
            match = sales;
            matchedRate = rate;
        }
        return match ?? [];
    }

    public void RemoveEntry(Guid id)
    {
        if (ProtectSales) return;
        lock (sync)
        {
            var removed = Data.Entries.Find(e => e.Id == id);
            if (removed == null) return;
            Data.Entries.RemoveAll(e => e.Id == id);
            ClearTransferLink(removed);
            ReconcileTransferBooks();
            MarkDirty();
        }
    }

    public void AddSnapshot(string character, long gil, long retainerGil, DateTime? observedUtc = null)
    {
        lock (sync)
        {
            if (!Data.Snapshots.TryGetValue(character, out var list))
                Data.Snapshots[character] = list = new List<GilSnapshot>();
            list.Add(new GilSnapshot { TimeUtc = observedUtc ?? DateTime.UtcNow, Gil = gil, RetainerGil = retainerGil });
            MarkDirty();
        }
    }

    /// <summary>
    /// Gil-Stand zu Beginn des heutigen Tages. Beim ersten Aufruf des Tages wird der aktuelle Stand gemerkt,
    /// ein Relog startet also keine neue Sitzung.
    /// </summary>
    public long DayStart(string character, long gilNow, long gilPrevious = -1, DateTime? observedUtc = null)
    {
        // Tag = lokaler Kalendertag (siehe Clock). Das Format der gespeicherten Schlüssel ("yyyy-MM-dd") ist unverändert.
        var today = observedUtc is { } at ? Clock.DayKey(Clock.LocalDay(at)) : Clock.TodayKey;
        lock (sync)
        {
            if (Data.Sessions.TryGetValue(character, out var s))
            {
                if (s.Day == today) return s.StartGil;

                // Liegt der gespeicherte Tag in der Zukunft (Zeitzone/Systemuhr wurde zurückgestellt), den Stand behalten
                // statt "Heute" fälschlich zurückzusetzen. Der Schlüssel ist ein sortierbares Datum.
                if (string.CompareOrdinal(s.Day, today) > 0) return s.StartGil;
            }

            // Neuer Tag: lief die Sitzung durch Mitternacht, zählt der Stand des letzten Checks als Tagesbeginn,
            // damit Gil-Änderungen kurz nach Mitternacht nicht verloren gehen. Nach einem Relog gilt der aktuelle Stand.
            var start = gilPrevious >= 0 ? gilPrevious : gilNow;
            Data.Sessions[character] = new DaySession { Day = today, StartGil = start };
            MarkDirty();
            return start;
        }
    }

    public void SetRetainers(string character, Dictionary<string, long> retainers)
    {
        lock (sync)
        {
            // Nur bei echter Änderung speichern, sonst würde jede Abfrage einen Schreibvorgang auslösen.
            if (Data.Retainers.TryGetValue(character, out var old) &&
                old.Count == retainers.Count &&
                old.All(kv => retainers.TryGetValue(kv.Key, out var v) && v == kv.Value))
                return;

            Data.Retainers[character] = retainers;
            MarkDirty();
        }
    }

    public void ClearAll()
    {
        if (ProtectSales) return;
        lock (sync)
        {
            Data = new LedgerData();
            MarkDirty();
        }
        SaveIfDue(true);
    }

    /// <summary>Dünnt alte Gil-Snapshots aus: älter als N Tage bleibt nur der letzte Punkt pro Tag.</summary>
    public void Thin(int afterDays)
    {
        lock (sync)
        {
            var limit = DateTime.UtcNow.AddDays(-Math.Max(7, afterDays));
            foreach (var key in Data.Snapshots.Keys.ToList())
            {
                var list = Data.Snapshots[key];
                var old = list.Where(s => s.TimeUtc < limit)
                              .GroupBy(s => s.TimeUtc.Date)
                              .Select(g => g.OrderBy(s => s.TimeUtc).Last());
                var recent = list.Where(s => s.TimeUtc >= limit);
                var merged = old.Concat(recent).OrderBy(s => s.TimeUtc).ToList();
                if (merged.Count != list.Count)
                {
                    Data.Snapshots[key] = merged;
                    MarkDirty();
                }
            }
        }
    }

    // ---------- Lesen / Auswerten ----------

    /// <summary>
    /// Entfernt alle Daten eines Charakters (Einträge, Gil-Verlauf, Retainer, Tagesstand).
    /// Bei aktivem Datenschutz (ProtectSales) wird nichts gelöscht, denn die Einträge enthalten Verkäufe und Käufe;
    /// das Ergebnis ist dann false und der Aufrufer zeigt einen Hinweis.
    /// </summary>
    public bool RemoveCharacter(string character)
    {
        if (ProtectSales) return false;
        lock (sync)
        {
            Data.Entries.RemoveAll(e => (e.Correction?.Character ?? e.Character) == character);
            foreach (var transfer in Data.Transfers.Where(t => t.From == character || t.To == character).ToList())
                RemoveTransferLocked(transfer);
            Data.UnresolvedPurchaseEvidence.RemoveAll(e => e.Character == character);
            Data.Snapshots.Remove(character);
            Data.Retainers.Remove(character);
            foreach (var id in Data.RetainerMarkets.Where(p => p.Value.Character == character).Select(p => p.Key).ToArray())
                Data.RetainerMarkets.Remove(id);
            foreach (var id in Data.ActiveRetainerBalances.Where(p => p.Value.Character == character).Select(p => p.Key).ToArray())
                Data.ActiveRetainerBalances.Remove(id);
            foreach (var id in Data.PendingRetainerListings.Where(p => p.Value.Before.Character == character).Select(p => p.Key).ToArray())
                Data.PendingRetainerListings.Remove(id);
            Data.Sessions.Remove(character);
            MarkDirty();
        }
        return true;
    }

    /// <summary>Anzahl der Gehilfen-Einnahmen, die noch nicht in Items aufgeschlüsselt sind (optional nur ein Charakter).</summary>
    public int CountRetainerLumps(string? character)
    {
        lock (sync)
            return EffectiveEntries().Count(e => e.Source == EntrySources.Retainer && SpecialItems.IsRetainerLump(e.ItemName)
                                           && (character == null || e.Character == character));
    }

    internal bool TryEditEntry(Guid id, EntryFields expected, EntryFields? edited)
    {
        lock (sync)
        {
            var index = Data.Entries.FindIndex(e => e.Id == id);
            if (index < 0) return false;
            var entry = Data.Entries[index];
            if (EntryFields.From(entry.Effective()) != expected) return false;

            EntryCorrection? correction = null;
            if (edited != null)
            {
                if ((edited.TimeUtc != expected.TimeUtc && (edited.TimeUtc.Kind != DateTimeKind.Utc || edited.TimeUtc > DateTime.UtcNow)) ||
                    string.IsNullOrWhiteSpace(edited.Character) || string.IsNullOrWhiteSpace(edited.Source) ||
                    !Enum.IsDefined(edited.Kind) || edited.Quantity <= 0 ||
                    (edited.TotalGil <= 0 && edited.TotalGil != expected.TotalGil)) return false;

                var original = EntryFields.From(entry);
                if (edited != original)
                    correction = new EntryCorrection(
                        edited.TimeUtc == original.TimeUtc ? null : edited.TimeUtc,
                        edited.Character == original.Character ? null : edited.Character,
                        edited.Kind == original.Kind ? null : edited.Kind,
                        edited.Source == original.Source ? null : edited.Source,
                        edited.ItemName == original.ItemName ? null : edited.ItemName,
                        edited.ItemId == original.ItemId && edited.ItemName == original.ItemName ? null : edited.ItemId,
                        edited.IsHq == original.IsHq ? null : edited.IsHq,
                        edited.Quantity == original.Quantity ? null : edited.Quantity,
                        edited.TotalGil == original.TotalGil ? null : edited.TotalGil,
                        edited.Note == original.Note ? null : edited.Note);
            }
            if (correction == entry.Correction) return true;
            Data.Entries[index] = entry.WithCorrection(correction);
            MarkDirty();
            return true;
        }
    }

    private IEnumerable<LedgerEntry> EffectiveEntries() => Data.Entries.Select(e => e.Effective());

    internal void KeepUnresolvedPurchases(IEnumerable<LedgerEntry> evidence)
    {
        var entries = evidence.ToArray();
        if (entries.Length == 0) return;
        lock (sync)
        {
            Data.UnresolvedPurchaseEvidence.AddRange(entries);
            var excess = Data.UnresolvedPurchaseEvidence.Count - 160;
            if (excess > 0) Data.UnresolvedPurchaseEvidence.RemoveRange(0, excess);
            MarkDirty();
        }
    }

    internal List<LedgerEntry> UnresolvedPurchases()
    {
        lock (sync) return Data.UnresolvedPurchaseEvidence.ToList();
    }

    internal List<(LedgerEntry Debit, LedgerEntry Log)> PreviewMarketRepair()
    {
        lock (sync)
            return PurchaseTracker.FindMarketPairs(Data.Entries, Data.UnresolvedPurchaseEvidence)
                .Where(pair => pair.Debit.Correction == null).ToList();
    }

    internal bool TryRepairMarketPurchases(IReadOnlyList<(LedgerEntry Debit, LedgerEntry Log)> preview)
    {
        lock (sync)
        {
            if (preview.Count == 0 || !preview.SequenceEqual(PreviewMarketRepair())) return false;

            var replacements = preview.ToDictionary(pair => pair.Debit.Id, pair => pair.Debit.WithPurchaseItem(pair.Log));
            for (var i = 0; i < Data.Entries.Count; i++)
            {
                if (replacements.TryGetValue(Data.Entries[i].Id, out var entry)) Data.Entries[i] = entry;
            }
            var consumed = preview.Select(pair => pair.Log.Id).ToHashSet();
            Data.UnresolvedPurchaseEvidence.RemoveAll(entry => consumed.Contains(entry.Id));
            MarkDirty();
            return true;
        }
    }

    /// <summary>
    /// Tauscht Sammelbeträge gegen Item-Einträge. Sind nicht mehr alle zu entfernenden Einträge vorhanden (wurden schon
    /// ersetzt oder gelöscht), passiert nichts und das Ergebnis ist false: so kann dieselbe Gil-Erhöhung nie doppelt gebucht werden.
    /// </summary>
    private bool ReplaceEntries(IEnumerable<LedgerEntry> remove, IEnumerable<LedgerEntry> add)
    {
        lock (sync)
        {
            var ids = new HashSet<Guid>(remove.Select(e => e.Id));
            if (ids.Count == 0) return false;
            var existing = Data.Entries.Where(e => ids.Contains(e.Id)).ToList();
            if (existing.Count != ids.Count) return false;
            var replacements = add.ToList();
            var corrected = existing.Where(e => e.Correction != null).ToList();
            if (corrected.Count > 0)
            {
                if (existing.Count == 1 && replacements.Count == 1)
                {
                    replacements[0] = replacements[0].WithCorrection(corrected[0].Correction);
                    replacements[0].Id = corrected[0].Id;
                }
                else
                    // A correction to one transaction cannot be assigned to a split or combined payout.
                    return false;
            }

            Data.Entries.RemoveAll(e => ids.Contains(e.Id));
            // A transfer link follows a one-to-one replacement. A split or merged payout needs a new match.
            var tagged = existing.Where(e => e.IsTransfer).ToList();
            if (tagged.Count == 1 && replacements.Count == 1 && !replacements[0].IsTransfer)
            {
                var transfer = Data.Transfers.Find(t => t.Id == tagged[0].TransferId);
                replacements[0] = replacements[0].WithTransfer(tagged[0].TransferId);
                if (transfer != null)
                {
                    if (transfer.PurchaseEntryId == tagged[0].Id) transfer.PurchaseEntryId = replacements[0].Id;
                    if (transfer.SaleEntryId == tagged[0].Id) transfer.SaleEntryId = replacements[0].Id;
                }
            }
            else
            {
                foreach (var entry in tagged)
                {
                    var transfer = Data.Transfers.Find(t => t.Id == entry.TransferId);
                    if (transfer?.PurchaseEntryId == entry.Id) transfer.PurchaseEntryId = null;
                    if (transfer?.SaleEntryId == entry.Id) transfer.SaleEntryId = null;
                }
            }
            Data.Entries.AddRange(replacements);
            MarkDirty();
            MatchTransfers();
            return true;
        }
    }

    // ---------- Gil consolidation transfers ----------

    public List<GilTransfer> TransfersSnapshot()
    {
        lock (sync) return Data.Transfers.Select(t => t.Copy()).OrderByDescending(t => t.CreatedUtc).ToList();
    }

    /// <summary>Records a planned move. Nothing is listed or bought by the plugin.</summary>
    public GilTransfer? CreateTransfer(string from, string to, uint itemId, string itemName, int quantity,
        long unitPrice, int taxPercent, int buyerTaxPercent = 0)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || from == to || quantity < 1 ||
            unitPrice < 1 || unitPrice > Consolidation.MaxUnitPrice) return null;
        lock (sync)
        {
            // Open transfers may share an item, but never the same item, quantity and price, so each purchase
            // identifies one listing.
            if (itemId == 0 || Data.Transfers.Any(t => !t.Complete && t.ItemId == itemId && t.Quantity == quantity &&
                    t.UnitPrice == unitPrice)) return null;
            var transfer = new GilTransfer
            {
                From = from, To = to, ItemId = itemId, ItemName = itemName, Quantity = quantity,
                UnitPrice = unitPrice, TaxPercent = Math.Clamp(taxPercent, 0, 100), BuyerTaxPercent = Math.Clamp(buyerTaxPercent, 0, 100),
            };
            Data.Transfers.Add(transfer);
            MarkDirty();
            MatchTransfers();
            return transfer.Copy();
        }
    }

    /// <summary>Items already used by a transfer that isn't finished.</summary>
    public List<(uint Item, int Quantity, long Unit, bool Listed)> OpenTransferListings()
    {
        lock (sync)
            return Data.Transfers.Where(t => !t.Complete).Select(t => (t.ItemId, t.Quantity, t.UnitPrice, t.ListedUtc != null)).ToList();
    }

    /// <summary>Marks a transfer as listed once the listing was seen on the retainer's board.</summary>
    public bool MarkTransferListed(Guid transferId, DateTime listedUtc)
    {
        lock (sync)
        {
            var transfer = Data.Transfers.Find(t => t.Id == transferId);
            if (transfer == null || transfer.ListedUtc != null) return false;
            transfer.ListedUtc = listedUtc;
            MarkDirty();
            return true;
        }
    }

    /// <summary>Entries that could still be linked by hand to one side of a transfer, newest first.</summary>
    public List<LedgerEntry> TransferCandidates(Guid transferId, bool purchaseSide, int max = 20)
    {
        lock (sync)
        {
            var transfer = Data.Transfers.Find(t => t.Id == transferId);
            if (transfer == null) return [];
            return EffectiveEntries().Where(e => !e.IsTransfer && !e.PossibleDuplicatePayout && !e.IsExpenseEntry &&
                    e.TimeUtc >= transfer.CreatedUtc &&
                    (purchaseSide ? e.Kind == EntryKind.Purchase && e.Character == transfer.From
                                  : e.Kind == EntryKind.Sale && e.Character == transfer.To))
                .OrderByDescending(e => e.TimeUtc).Take(max).ToList();
        }
    }

    /// <summary>Links one entry to the side of a transfer that matches its kind and character.</summary>
    public bool LinkTransferEntry(Guid transferId, Guid entryId)
    {
        lock (sync)
        {
            var transfer = Data.Transfers.Find(t => t.Id == transferId);
            var index = Data.Entries.FindIndex(e => e.Id == entryId);
            if (transfer == null || index < 0 || Data.Entries[index].IsTransfer) return false;
            var effective = Data.Entries[index].Effective();
            if (effective.PossibleDuplicatePayout || effective.IsExpenseEntry) return false;
            if (effective.Kind == EntryKind.Purchase && effective.Character == transfer.From && transfer.PurchaseEntryId == null)
                transfer.PurchaseEntryId = entryId;
            else if (effective.Kind == EntryKind.Sale && effective.Character == transfer.To && transfer.SaleEntryId == null)
                transfer.SaleEntryId = entryId;
            else return false;
            Data.Entries[index] = Data.Entries[index].WithTransfer(transferId);
            ReconcileTransferBooks();
            MarkDirty();
            return true;
        }
    }

    /// <summary>Removes a transfer and returns its linked entries to normal income and expenses.</summary>
    public bool RemoveTransfer(Guid transferId)
    {
        lock (sync)
        {
            var transfer = Data.Transfers.Find(t => t.Id == transferId);
            if (transfer == null) return false;
            RemoveTransferLocked(transfer);
            MarkDirty();
            return true;
        }
    }

    private void RemoveTransferLocked(GilTransfer transfer)
    {
        for (var i = 0; i < Data.Entries.Count; i++)
            if (Data.Entries[i].TransferId == transfer.Id) Data.Entries[i] = Data.Entries[i].WithTransfer(null);
        Data.Entries.RemoveAll(e => transfer.TaxEntryIds.Contains(e.Id));
        Data.Transfers.Remove(transfer);
    }

    private void ClearTransferLink(LedgerEntry entry)
    {
        if (entry.TransferId is not { } id || Data.Transfers.Find(t => t.Id == id) is not { } transfer) return;
        if (transfer.PurchaseEntryId == entry.Id) transfer.PurchaseEntryId = null;
        if (transfer.SaleEntryId == entry.Id) transfer.SaleEntryId = null;
    }

    /// <summary>
    /// Links a transfer side only when exactly one entry fits and no other open transfer could claim it.
    /// Anything else stays untagged so it can be linked by hand.
    /// </summary>
    private void MatchTransfers()
    {
        var open = Data.Transfers.Where(t => !t.Complete).ToList();
        var changed = false;
        foreach (var transfer in open)
        {
            changed |= LinkSide(transfer, open, purchaseSide: true);
            changed |= LinkSide(transfer, open, purchaseSide: false);
        }
        changed |= ReconcileTransferBooks();
        if (changed) MarkDirty();
    }

    /// <summary>
    /// Keeps the books of linked transfers right: a linked purchase takes the transfer's item, and a finished transfer
    /// books its taxes as "Other" expenses. A transfer that is no longer finished loses them again.
    /// </summary>
    private bool ReconcileTransferBooks()
    {
        var changed = false;
        foreach (var transfer in Data.Transfers)
        {
            var purchaseIndex = transfer.PurchaseEntryId is { } pid ? Data.Entries.FindIndex(e => e.Id == pid) : -1;
            if (purchaseIndex >= 0 && Data.Entries[purchaseIndex].ItemId == 0 &&
                string.IsNullOrWhiteSpace(Data.Entries[purchaseIndex].ItemName) &&
                Data.Entries[purchaseIndex].Correction == null)
            {
                Data.Entries[purchaseIndex].ItemId = transfer.ItemId;
                Data.Entries[purchaseIndex].ItemName = transfer.ItemName;
                Data.Entries[purchaseIndex].Quantity = Math.Max(1, transfer.Quantity);
                Plugin.Log?.Debug($"[Consolidation] named the purchase of transfer {transfer.ItemName} ({transfer.From})");
                changed = true;
            }

            if (!transfer.Complete)
            {
                if (transfer.TaxEntryIds.Count > 0)
                {
                    Data.Entries.RemoveAll(e => transfer.TaxEntryIds.Contains(e.Id));
                    transfer.TaxEntryIds.Clear();
                    changed = true;
                }
                continue;
            }
            if (transfer.TaxEntryIds.Count > 0) continue;

            var purchase = Data.Entries.Find(e => e.Id == transfer.PurchaseEntryId)?.Effective();
            var sale = Data.Entries.Find(e => e.Id == transfer.SaleEntryId)?.Effective();
            if (purchase == null || sale == null) continue;
            var buyerTax = purchase.TotalGil - transfer.Total;
            var sellerTax = transfer.Total - sale.TotalGil;
            string Detail(string kind) =>
                $"Consolidation: {transfer.Quantity} × {transfer.ItemName}, {transfer.From} → {transfer.To} ({kind})";
            Plugin.Log?.Debug($"[Consolidation] booking taxes for {transfer.ItemName}: buyer {Math.Max(0, buyerTax)}, seller {Math.Max(0, sellerTax)}");
            if (buyerTax > 0) BookTax(transfer, purchase.Character, buyerTax, sale.TimeUtc, Detail("buyer tax"));
            if (sellerTax > 0) BookTax(transfer, sale.Character, sellerTax, sale.TimeUtc, Detail("seller tax"));
            changed = true;
        }
        return changed;
    }

    private void BookTax(GilTransfer transfer, string character, long amount, DateTime at, string detail)
    {
        var entry = new LedgerEntry
        {
            TimeUtc = at, Kind = EntryKind.Purchase, ItemName = SpecialItems.Other, Quantity = 1, TotalGil = amount,
            Character = character, Source = EntrySources.Other, Note = detail,
        };
        Data.Entries.Add(entry);
        transfer.TaxEntryIds.Add(entry.Id);
    }

    private bool LinkSide(GilTransfer transfer, List<GilTransfer> open, bool purchaseSide)
    {
        if ((purchaseSide ? transfer.PurchaseEntryId : transfer.SaleEntryId) != null) return false;
        bool Fits(GilTransfer t, LedgerEntry e) => purchaseSide ? Consolidation.IsPurchaseCandidate(t, e) : Consolidation.IsSaleCandidate(t, e);

        var matches = new List<int>();
        for (var i = 0; i < Data.Entries.Count; i++)
            if (Fits(transfer, Data.Entries[i].Effective())) matches.Add(i);
        if (matches.Count != 1) return false;

        var index = matches[0];
        var effective = Data.Entries[index].Effective();
        foreach (var other in open)
        {
            if (other == transfer || (purchaseSide ? other.PurchaseEntryId : other.SaleEntryId) != null) continue;
            if (Fits(other, effective)) return false;
        }

        if (purchaseSide) transfer.PurchaseEntryId = Data.Entries[index].Id;
        else transfer.SaleEntryId = Data.Entries[index].Id;
        Data.Entries[index] = Data.Entries[index].WithTransfer(transfer.Id);
        return true;
    }

    public List<string> Characters()
    {
        lock (sync)
        {
            return EffectiveEntries().Select(e => e.Character)
                       .Concat(Data.Snapshots.Keys)
                       .Concat(Data.Retainers.Keys)
                       .Concat(Data.RetainerMarkets.Values.Select(r => r.Character))
                       .Where(c => !string.IsNullOrEmpty(c))
                       .Distinct()
                       .OrderBy(c => c)
                       .ToList();
        }
    }

    private static bool Match(string? filter, string c) => filter == null || filter == c;

    private static bool CountsInOverview(LedgerEntry entry, string? ch, LedgerPeriod period)
        => !entry.PossibleDuplicatePayout && !entry.IsTransfer && period.Contains(entry.TimeUtc) && Match(ch, entry.Character);

    /// <summary>Net gil an entry moved between the player's own characters (positive = received).</summary>
    private long TransferNet(string? ch, LedgerPeriod period) => EffectiveEntries()
        .Where(e => e.IsTransfer && !e.PossibleDuplicatePayout && period.Contains(e.TimeUtc) && Match(ch, e.Character))
        .Sum(e => e.Kind == EntryKind.Sale ? e.TotalGil : -e.TotalGil);

    public Totals GetTotals(string? ch, LedgerPeriod period)
    {
        lock (sync)
        {
            long income = 0, expenses = 0, sales = 0;
            int incomeCount = 0, expenseCount = 0, saleCount = 0;
            foreach (var e in EffectiveEntries())
            {
                if (!CountsInOverview(e, ch, period)) continue;
                if (e.Kind == EntryKind.Sale)
                {
                    income += e.TotalGil;
                    incomeCount++;
                    if (e.Source is not (EntrySources.Other or EntrySources.Adjustment))
                    {
                        sales += e.TotalGil;
                        saleCount++;
                    }
                }
                else
                {
                    expenses += e.TotalGil;
                    expenseCount++;
                }
            }
            return new Totals(income, expenses, incomeCount, expenseCount, sales, saleCount);
        }
    }

    public List<(DateTime Day, long Income, long Expenses, long? WalletChange)> GetDaily(string? ch, LedgerPeriod period)
    {
        lock (sync)
        {
            var today = Clock.LocalDay(DateTime.UtcNow);
            var fromUtc = period.FromUtc;
            var last = period.UntilUtc is { } end ? Clock.LocalDay(end.AddTicks(-1)) : today;
            var first = fromUtc == DateTime.MinValue
                ? EffectiveEntries().Where(e => CountsInOverview(e, ch, period))
                    .Select(e => Clock.LocalDay(e.TimeUtc))
                    .Concat(Data.Snapshots.Where(kv => Match(ch, kv.Key) && kv.Value.Count > 0)
                        .Select(kv => Clock.LocalDay(kv.Value[0].TimeUtc)))
                    .DefaultIfEmpty(today).Min()
                : Clock.LocalDay(fromUtc);
            var days = Math.Max(1, (last - first).Days + 1);
            var income = new long[days];
            var expenses = new long[days];
            var transfers = new long[days];

            // Ein Durchlauf über alle Einträge statt einem pro Tag.
            foreach (var e in EffectiveEntries())
            {
                if (e.IsTransfer && !e.PossibleDuplicatePayout && period.Contains(e.TimeUtc) && Match(ch, e.Character))
                {
                    var transferIndex = (Clock.LocalDay(e.TimeUtc) - first).Days;
                    if (transferIndex >= 0 && transferIndex < days)
                        transfers[transferIndex] += e.Kind == EntryKind.Sale ? e.TotalGil : -e.TotalGil;
                    continue;
                }
                if (!CountsInOverview(e, ch, period)) continue;
                var idx = (Clock.LocalDay(e.TimeUtc) - first).Days;
                if (idx < 0 || idx >= days) continue;
                if (e.Kind == EntryKind.Sale) income[idx] += e.TotalGil; else expenses[idx] += e.TotalGil;
            }

            var wallet = new long?[days];
            var todayKey = fromUtc == Clock.TodayStartUtc ? Clock.TodayKey : null;
            foreach (var (character, snapshots) in Data.Snapshots)
            {
                if (!Match(ch, character)) continue;

                var hasTodayBaseline = Data.Sessions.TryGetValue(character, out var session) && session.Day == todayKey;
                for (var i = 0; i < snapshots.Count; i++)
                {
                    var snapshot = snapshots[i];
                    if (!period.Contains(snapshot.TimeUtc)) continue;
                    var day = Clock.LocalDay(snapshot.TimeUtc);
                    var index = (day - first).Days;
                    if (index < 0 || index >= days) continue;

                    if (hasTodayBaseline && day == today)
                    {
                        if (i == snapshots.Count - 1 || !period.Contains(snapshots[i + 1].TimeUtc))
                            wallet[index] = (wallet[index] ?? 0) + snapshot.Gil - session!.StartGil;
                    }
                    else if (i > 0 && snapshot.TimeUtc > fromUtc)
                    {
                        wallet[index] = (wallet[index] ?? 0) + snapshot.Gil - snapshots[i - 1].Gil;
                    }
                }
            }

            var result = new List<(DateTime, long, long, long?)>(days);
            // Wallet change is compared with recorded activity, so consolidation transfers are taken out of it.
            for (var i = 0; i < days; i++)
                result.Add((first.AddDays(i), income[i], expenses[i], wallet[i] is long change ? change - transfers[i] : null));
            return result;
        }
    }

    public List<ItemStat> GetItemStats(string? ch, LedgerPeriod period, bool? highQuality = null)
    {
        lock (sync)
        {
            var map = new Dictionary<string, ItemStat>();
            foreach (var e in EffectiveEntries().OrderBy(e => e.TimeUtc))
            {
                if (!period.Contains(e.TimeUtc) || !Match(ch, e.Character) || e.IsTransfer) continue;
                if (highQuality.HasValue && (e.IsHq != highQuality.Value || (e.ItemId == 0 && !e.IsHq))) continue;
                if (e.IsExpenseEntry || SpecialItems.IsRetainerLump(e.ItemName) ||
                    e.ItemName == SpecialItems.MarketPurchaseBatch) continue;
                var key = e.ItemId != 0 ? "#" + e.ItemId : e.ItemName;
                if (!map.TryGetValue(key, out var st))
                    map[key] = st = new ItemStat { Key = key, ItemId = e.ItemId };
                if (!string.IsNullOrEmpty(e.ItemName)) st.Name = e.ItemName;

                if (e.Kind == EntryKind.Sale)
                {
                    st.SoldQty += e.Quantity;
                    st.SoldGil += e.TotalGil;
                    st.SaleCount++;
                }
                else
                {
                    st.BoughtQty += e.Quantity;
                    st.BoughtGil += e.TotalGil;
                }
            }
            return map.Values.ToList();
        }
    }

    /// <summary>Vermögen (Gil + Retainer-Gil) über die Zeit. Bei "Alle" werden die Charaktere aufsummiert.</summary>
    public List<(DateTime T, double V)> GetWealthSeries(string? ch, LedgerPeriod period)
    {
        lock (sync)
        {
            var events = new List<(DateTime T, string C, long W)>();
            foreach (var kv in Data.Snapshots)
            {
                if (!Match(ch, kv.Key)) continue;
                foreach (var s in kv.Value) events.Add((s.TimeUtc, kv.Key, s.Gil + s.RetainerGil));
            }
            events.Sort((a, b) => a.T.CompareTo(b.T));

            var last = new Dictionary<string, long>();
            var res = new List<(DateTime, double)>();
            foreach (var e in events)
            {
                last[e.C] = e.W;
                if (period.Contains(e.T)) res.Add((e.T, last.Values.Sum()));
            }
            return res;
        }
    }

    public (long Gil, long Retainer) LatestWealth(string? ch)
    {
        lock (sync)
        {
            long gil = 0;
            foreach (var kv in Data.Snapshots)
            {
                if (!Match(ch, kv.Key) || kv.Value.Count == 0) continue;
                gil += kv.Value[^1].Gil;
            }
            // Retainer observations can update before the next wallet snapshot.
            var retainerGil = Data.Retainers.Where(kv => Match(ch, kv.Key)).Sum(kv => kv.Value.Values.Sum());
            return (gil, retainerGil);
        }
    }

    public long? GetWalletChange(string? character, LedgerPeriod period)
    {
        lock (sync)
        {
            long? change = null;
            foreach (var (key, snapshots) in Data.Snapshots)
            {
                if (Match(character, key) && GetWalletObservation(key, snapshots, period) is { } wallet)
                    change = (change ?? 0) + wallet.Change;
            }
            return change;
        }
    }

    private WalletObservation? GetWalletObservation(string character, List<GilSnapshot> snapshots, LedgerPeriod period)
    {
        if (snapshots.Count == 0) return null;

        var fromUtc = period.FromUtc;
        var latest = period.UntilUtc.HasValue ? snapshots.FindLast(s => period.Contains(s.TimeUtc)) : snapshots[^1];
        if (latest == null) return null;
        if (fromUtc == Clock.TodayStartUtc && Data.Sessions.TryGetValue(character, out var session) && session.Day == Clock.TodayKey)
            return new WalletObservation(session.StartGil, fromUtc, latest, FromDailyBaseline: true);

        if (snapshots.Count < 2) return null;

        // If history begins within the range, measure only from the first known balance.
        var opening = snapshots.FindLast(s => s.TimeUtc <= fromUtc) ?? snapshots[0];
        if (period.UntilUtc.HasValue && (opening == latest || latest.TimeUtc < fromUtc)) return null;
        return new WalletObservation(opening.Gil, opening.TimeUtc, latest, FromDailyBaseline: false);
    }

    internal List<CharacterReconciliation> GetReconciliation(string? character, LedgerPeriod period)
    {
        lock (sync)
        {
            var fromUtc = period.FromUtc;
            var rows = new List<CharacterReconciliation>();
            foreach (var key in Characters().Where(key => Match(character, key)))
            {
                var wallet = Data.Snapshots.TryGetValue(key, out var snapshots)
                    ? GetWalletObservation(key, snapshots, period)
                    : null;
                var partialCoverage = wallet != null && (fromUtc != DateTime.MinValue
                    ? wallet.OpeningUtc > fromUtc || wallet.Latest.TimeUtc < fromUtc
                    : EffectiveEntries().Any(e => CountsInOverview(e, key, period) && e.TimeUtc < wallet.OpeningUtc));
                rows.Add(new CharacterReconciliation(key, GetTotals(key, period), wallet, partialCoverage,
                    TransferNet(key, period)));
            }
            return rows;
        }
    }

    internal bool TryAddReconciliationAdjustment(string character, DateTime day, LedgerPeriod period,
        long expectedDifference, long amount, string note)
    {
        if (amount <= 0 || expectedDifference == 0) return false;
        lock (sync)
        {
            if (!Data.Snapshots.TryGetValue(character, out var snapshots)) return false;
            var observation = snapshots.FindLast(s => period.Contains(s.TimeUtc) && Clock.LocalDay(s.TimeUtc) == day);
            var activity = GetDaily(character, period).Find(d => d.Day == day);
            if (observation == null || activity.WalletChange - (activity.Income - activity.Expenses) != expectedDifference)
                return false;

            AddEntry(new LedgerEntry
            {
                Character = character,
                TimeUtc = observation.TimeUtc,
                Kind = expectedDifference > 0 ? EntryKind.Sale : EntryKind.Purchase,
                TotalGil = amount,
                Source = EntrySources.Adjustment,
                ItemName = SpecialItems.Adjustment,
                Note = note.Trim(),
            });
            return true;
        }
    }

    internal bool TryRemoveReconciliationAdjustment(Guid id)
    {
        lock (sync)
        {
            if (Data.Entries.RemoveAll(e => e.Id == id && e.Source == EntrySources.Adjustment) == 0) return false;
            MarkDirty();
            return true;
        }
    }

    public (long Repair, int RepairCount, long Teleport, int TeleportCount, long OtherOut, int OtherOutCount, long OtherIn, int OtherInCount)
        GetExpenseTotals(string? ch, DateTime fromUtc)
    {
        lock (sync)
        {
            long rep = 0, teleport = 0, oo = 0, oi = 0;
            int rc = 0, teleportCount = 0, ooc = 0, oic = 0;
            foreach (var e in EffectiveEntries())
            {
                if (!e.IsExpenseEntry || e.TimeUtc < fromUtc || !Match(ch, e.Character)) continue;
                if (e.Source is EntrySources.Other or EntrySources.Adjustment)
                {
                    if (e.Kind == EntryKind.Sale) { oi += e.TotalGil; oic++; }
                    else { oo += e.TotalGil; ooc++; }
                }
                else if (e.Source == EntrySources.Teleport)
                {
                    teleport += e.TotalGil;
                    teleportCount++;
                }
                else { rep += e.TotalGil; rc++; }
            }
            return (rep, rc, teleport, teleportCount, oo, ooc, oi, oic);
        }
    }

    public long RetainerTotal(string character)
    {
        lock (sync)
            return Data.Retainers.TryGetValue(character, out var d) ? d.Values.Sum() : 0;
    }

    public List<(string Character, string Name, long Gil)> RetainerList(string? ch)
    {
        lock (sync)
        {
            var list = new List<(string, string, long)>();
            foreach (var kv in Data.Retainers)
            {
                if (!Match(ch, kv.Key)) continue;
                foreach (var r in kv.Value) list.Add((kv.Key, r.Key, r.Value));
            }
            return list.OrderBy(x => x.Item1).ThenBy(x => x.Item2).ToList();
        }
    }

    public string ExportCsv(string? ch, bool includeTransfers = false)
    {
        var dir = ExportDir;
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"gilbanking_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        var sb = new StringBuilder();
        sb.AppendLine(L.T("csv.header"));
        foreach (var e in EntriesSnapshot().Where(e => Match(ch, e.Character) && (includeTransfers || !e.IsTransfer)).OrderBy(e => e.TimeUtc))
        {
            var combined = e.ItemName == SpecialItems.MarketPurchaseBatch;
            var kind = e.Source == EntrySources.Adjustment
                ? (e.Kind == EntryKind.Sale ? "card.income" : "card.expenses")
                : (e.Kind == EntryKind.Sale ? "kind.sale" : "kind.purchase");
            sb.Append(e.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).Append(';')
              .Append(L.T(kind)).Append(';')
              .Append(Csv(L.ItemName(e.ItemName))).Append(';')
              .Append(e.IsHq ? L.T("yes") : L.T("no")).Append(';')
              .Append(combined ? "" : e.Quantity.ToString()).Append(';')
              .Append(combined || e.PossibleDuplicatePayout ? "" : e.UnitGil.ToString()).Append(';')
              .Append(e.CountedGil).Append(';')
              .Append(Csv(e.Character)).Append(';')
              .Append(Csv(e.Source)).Append(';')
              .AppendLine(Csv(e.PossibleDuplicatePayout ? $"{e.Note} {L.F("payout.excluded", Ui.Gil(e.TotalGil))}".Trim() : e.Note));
        }
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        return file;
    }

    private static string Csv(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
}
