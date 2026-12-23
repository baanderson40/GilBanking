using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Arrays;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace GilBanking.Tracking;

/// <summary>
/// Liest nur den Gil-Stand des Charakters und der Retainer aus dem Spielspeicher.
/// Zusätzlich werden Gil-Änderungen beim NPC-Händler und bei der Reparatur erkannt.
/// Es wird nichts im Spiel ausgelöst oder gesteuert.
/// </summary>
public sealed unsafe class GilTracker : IDisposable
{
    private const uint GilItemId = 1;
    private const uint TeleportActionId = 5;
    private const uint TeleportGeneralActionId = 7;
    private const float TeleportCastEndTolerance = 0.75f;
    private static readonly TimeSpan TeleportPaymentWindow = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan TeleportLoadingWindow = TimeSpan.FromMinutes(1);

    /// <summary>Fenster, die bei einer Gil-Änderung auf "offen" geprüft werden (für die Zuordnung und die Fehlersuche).</summary>
    private static readonly string[] CandidateAddons =
    {
        "Shop", "Repair", "InclusionShop", "FreeShop", "ShopExchangeItem", "ShopExchangeCurrency",
        "Teleport", "TelepotTown", "Bank", "Trade", "LetterViewer", "ItemSearch", "ItemSearchResult",
        "RetainerSellList", "RetainerSell", "SelectString", "SelectYesno", "MateriaAttach", "Materialize",
        "FreeCompanyChest", "RetainerList",
    };

    /// <summary>
    /// Fenster, die laufend beobachtet werden. Wie bei GilDelta zählt ein Fenster auch noch ca. 2 Sekunden nach dem Schließen,
    /// weil sich Gil-Änderung und Fensterwechsel zeitlich überschneiden können.
    /// </summary>
    private static readonly string[] WatchedAddons =
    {
        "Shop", "InclusionShop", "Repair", "ItemSearch", "ItemSearchResult", "Bank", "FreeCompanyChest",
    };

    private static readonly TimeSpan AddonWindow = TimeSpan.FromSeconds(2);

    private readonly Dictionary<string, DateTime> addonSeen = new();

    // Zwischenspeicher für IsAddonVisible (nur Spiel-Thread): Eigenschaften des Rückgabetyps von GetAddonByName.
    private readonly Dictionary<Type, (System.Reflection.PropertyInfo? IsNull, System.Reflection.PropertyInfo? IsVisible)> addonProps = new();

    // Sonstige Gil-Änderungen warten kurz, ob eine Retainer-Bewegung dazu passt (Ein-/Auszahlung).
    private readonly List<(long Delta, DateTime At, string Note, string Key, Guid? MarketDebit,
        DateTime Before, ulong RetainerId)> pendingOther = new();
    private readonly List<(string Character, long Signed, DateTime At)> retainerMoves = new();
    private readonly TradeGilEvidence tradeGil = new();

    private readonly IFramework framework;
    private readonly IChatGui chat;
    private readonly IObjectTable objectTable;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IGameGui gameGui;
    private readonly IToastGui toastGui;
    private readonly IDataManager data;
    private readonly Ledger ledger;
    private readonly PurchaseTracker purchases;
    private readonly Configuration config;

    private DateTime nextCheck = DateTime.MinValue;
    private DateTime lastSnapUtc = DateTime.MinValue;
    private long lastSnapshotGil = -1;
    private long lastRet = -1;
    private DateTime walletDay;

    // Schnelle Erkennung von Gil-Änderungen (alle ~250 ms, nur ein Zahlenvergleich).
    private DateTime nextFast = DateTime.MinValue;
    private long fastLast = -1;
    private DateTime lastWalletReadUtc;
    private int fastZeroStrikes;
    private Guid? previousMarketDebit;
    private readonly List<string> recentGil = new();
    private static readonly string[] PurchaseAddons = { "Shop", "InclusionShop", "ItemSearch", "ItemSearchResult" };
    private static readonly string[] RetainerCaptureAddons =
    {
        "Bank", "RetainerList", "RetainerSellList", "RetainerSell", "RetainerGrid", "InventoryRetainer",
        "InventoryRetainerLarge", "SelectString",
    };
    private const int PurchaseCaptureLimit = 160;
    private readonly object purchaseCaptureLock = new();
    private readonly List<string> purchaseCapture = new();
    private DateTime purchaseCaptureUntil;
    private bool captureRetainers;
    private bool captureTrade;
    private static readonly TimeSpan TradeCaptureTail = TimeSpan.FromSeconds(5);
    private DateTime tradeLastOpen;
    private string? tradePartner;
    private bool tradeWasOpen;
    private (string Character, DateTime Until, bool Loading)? pendingTeleport;
    private (LedgerEntry Entry, DateTime Until, bool Loading)? pendingTeleportExpense;
    private bool teleportCastCharged;

    // Retainer: Gil-Stand wird jede Sekunde mit dem letzten bekannten Wert verglichen.
    private DateTime nextRetainer = DateTime.MinValue;
    private readonly List<(long Amount, DateTime At)> outflows = new();
    private readonly List<(string Character, ulong RetainerId, long Balance, DateTime At)> retainerWithdrawals = new();

    public string? CharacterKey { get; private set; }
    public bool HasSession { get; private set; }

    public GilTracker(IFramework framework, IChatGui chat, IObjectTable objectTable, ICondition condition, IClientState clientState,
                      IGameGui gameGui, IToastGui toastGui, IDataManager data, Ledger ledger, Configuration config)
    {
        this.framework = framework;
        this.chat = chat;
        this.objectTable = objectTable;
        this.condition = condition;
        this.clientState = clientState;
        this.gameGui = gameGui;
        this.toastGui = toastGui;
        this.data = data;
        this.ledger = ledger;
        purchases = new PurchaseTracker(ledger);
        this.config = config;
        framework.Update += OnUpdate;
        chat.LogMessage += ObserveTransactionLog;
        chat.LogMessage += CapturePurchaseLog;
        toastGui.ErrorToast += OnErrorToast;
    }

    /// <summary>Letzte erkannte Gil-Änderungen mit offenen Fenstern (für die Fehlersuche).</summary>
    public List<string> RecentGilChanges() => recentGil.ToList();

    public (bool Active, int Count, bool Trade) PurchaseCaptureStatus()
    {
        lock (purchaseCaptureLock) return (IsPurchaseCaptureActive(DateTime.UtcNow), purchaseCapture.Count, captureTrade);
    }

    public void StartPurchaseCapture(bool retainers = false, bool trade = false)
    {
        lock (purchaseCaptureLock)
        {
            purchaseCapture.Clear();
            captureRetainers = retainers;
            captureTrade = trade;
            tradeLastOpen = default;
            tradePartner = null;
            tradeWasOpen = false;
            purchaseCaptureUntil = DateTime.UtcNow.AddSeconds(90);
        }
    }

    public void StopPurchaseCapture()
    {
        lock (purchaseCaptureLock) purchaseCaptureUntil = default;
    }

    public string CopyPurchaseCapture()
    {
        lock (purchaseCaptureLock)
            return $"GilBanking {(captureTrade ? "trade" : captureRetainers ? "retainer" : "purchase")} capture (UTC)\n" +
                string.Join("\n", purchaseCapture);
    }

    internal void CaptureRetainer(string line)
    {
        var now = DateTime.UtcNow;
        lock (purchaseCaptureLock)
        {
            if (captureRetainers && IsPurchaseCaptureActive(now))
                purchaseCapture.Add($"{now:HH:mm:ss.fff} {line}");
        }
    }

    private bool IsPurchaseCaptureActive(DateTime now)
        => now < purchaseCaptureUntil && purchaseCapture.Count < PurchaseCaptureLimit;

    private void OnErrorToast(ref SeString message, ref bool isHandled)
    {
        var text = message.TextValue.Trim();
        if (text != "Unable to complete market transaction.") return;

        var now = DateTime.UtcNow;
        if (config.TrackMarketBuys && CurrentKey() is { } character)
            purchases.ObserveMarketError(character, now);
        lock (purchaseCaptureLock)
        {
            if (!captureTrade && !captureRetainers && IsPurchaseCaptureActive(now))
                purchaseCapture.Add($"{now:HH:mm:ss.fff} ERROR TOAST {text}");
        }
    }

    internal void ObserveBuybackNotice(LedgerEntry entry) => purchases.Observe(entry, fromLog: false, fromBuybackNotice: true);

    private void ObserveTransactionLog(ILogMessage message)
    {
        var id = message.LogMessageId;
        if (id is 32 or 33 or 34 or 38 or 10921 or 10923)
        {
            try
            {
                ObserveTradeLog(message);
            }
            catch (Exception ex)
            {
                tradeGil.Reset();
                Plugin.Log.Error(ex, "Failed to read trade log evidence.");
            }
            return;
        }

        if (id == 736)
        {
            var order = ItemOrderModule.Instance();
            var character = CurrentKey();
            if (character != null && order != null && order->ActiveRetainerId != 0)
            {
                var retainerId = order->ActiveRetainerId;
                var balance = ledger.ActiveRetainerGil(character, retainerId);
                if (balance > 0)
                    retainerWithdrawals.Add((character, retainerId, balance.Value, DateTime.UtcNow));
            }
            return;
        }
        var selectedRetainer = id == 1688 ? SelectedRetainerId() : 0;
        var source = id switch
        {
            1687 or 1689 when config.TrackNpcShop => EntrySources.Npc,
            // 734 names the item and a quantity; 735 is the single-item form ("You purchase a ...") with the item only.
            734 or 735 when config.TrackMarketBuys => EntrySources.Market,
            1688 when config.TrackNpcShop && selectedRetainer != 0 => EntrySources.SoldToRetainer,
            1688 when config.TrackNpcShop => EntrySources.Npc,
            745 or 748 when config.TrackRetainerSales => EntrySources.Retainer,
            _ => null,
        };
        if (source == null) return;

        try
        {
            var now = DateTime.UtcNow;
            var character = CurrentKey();
            // 745/748 include the market town first and report net gil in parameter 4.
            var retainerMarket = source == EntrySources.Retainer;
            if (character == null || !message.TryGetIntParameter(retainerMarket ? 1 : 0, out var rawItem) || rawItem <= 0)
                return;

            var quantity = 1;
            if (id == 735) quantity = 1;
            else if (id != 748 && (!message.TryGetIntParameter(retainerMarket ? 2 : 1, out quantity) || quantity <= 0))
                return;
            var total = 0;
            if (source != EntrySources.Market &&
                (!message.TryGetIntParameter(retainerMarket ? 4 : 2, out total) || total <= 0))
                return;

            var itemId = NormalizeItemId((ulong)rawItem);
            if (itemId == 0) return;
            var entry = new LedgerEntry
            {
                Kind = id is 1688 or 745 or 748 ? EntryKind.Sale : EntryKind.Purchase,
                TimeUtc = now,
                ItemId = itemId,
                ItemName = Items.NameOf(itemId),
                IsHq = rawItem >= 1_000_000,
                Quantity = quantity,
                TotalGil = total,
                Character = character,
                Source = source,
                ReportedSaleGil = retainerMarket ? total : null,
                RetainerSaleLogId = retainerMarket ? id : 0,
            };
            if (source == EntrySources.SoldToRetainer)
            {
                entry.DirectSale = new DirectRetainerSale(selectedRetainer, now);
                var manager = RetainerManager.Instance();
                if (manager != null)
                {
                    for (uint i = 0; i < manager->GetRetainerCount(); i++)
                    {
                        var retainer = manager->GetRetainerBySortedIndex(i);
                        if (retainer == null || retainer->RetainerId != selectedRetainer ||
                            string.IsNullOrWhiteSpace(retainer->NameString)) continue;
                        entry.Retainer = retainer->NameString;
                        break;
                    }
                }
            }
            if (entry.Kind == EntryKind.Purchase || source == EntrySources.Npc)
            {
                purchases.Observe(entry, fromLog: true);
                return;
            }

            ledger.AddEntry(entry);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "GilBanking: could not read a transaction log.");
        }
    }

    private void ObserveTradeLog(ILogMessage message)
    {
        if (!config.TrackOtherGil)
        {
            tradeGil.Reset();
            return;
        }

        var id = message.LogMessageId;
        if (id is 32 or 34)
        {
            tradeGil.Reset();
            return;
        }

        var character = CurrentKey();
        if (character == null) return;
        var now = DateTime.UtcNow;
        if (id == 33)
        {
            tradeGil.Reset();
            if (message.TargetEntity is not { IsPlayer: true } target) return;

            var partner = target.Name.ExtractText();
            var visible = IsAddonVisible("Trade");
            if (!visible && !condition[ConditionFlag.TradeOpen]) return;
            var observedPartner = ReadTradePartner(visible);
            if (!string.IsNullOrWhiteSpace(partner) && string.Equals(partner, observedPartner, StringComparison.OrdinalIgnoreCase))
                tradeGil.ObservePartner(character, partner, now);
        }
        else if (id == 38)
        {
            tradeGil.Complete(character, now);
        }
        else if (message.TryGetIntParameter(0, out var amount) && amount > 0)
        {
            // The trade logs report unsigned amounts; 10921 is outgoing and 10923 is incoming.
            tradeGil.ObserveGil(character, id == 10923 ? amount : -amount, now);
        }
    }

    private void CapturePurchaseLog(ILogMessage message)
    {
        var now = DateTime.UtcNow;
        lock (purchaseCaptureLock)
        {
            if (!IsPurchaseCaptureActive(now)) return;

            if (captureTrade)
            {
                if (!ObserveTradeCapture(now)) return;
                var tradeLine = new StringBuilder($"{now:HH:mm:ss.fff} LOG id={message.LogMessageId} tradePartner={JsonSerializer.Serialize(tradePartner)}");
                AppendTradeLogEntity(tradeLine, "source", message.SourceEntity);
                AppendTradeLogEntity(tradeLine, "target", message.TargetEntity);
                AppendLogParameters(tradeLine, message);
                if (IsPurchaseCaptureActive(now)) purchaseCapture.Add(tradeLine.ToString());
                return;
            }

            var selectedRetainer = HasSelectedRetainer();
            var windows = (captureRetainers ? RetainerCaptureAddons : PurchaseAddons).Where(IsAddonVisible).ToArray();
            if (captureRetainers)
            {
                if (!selectedRetainer && message.LogMessageId is not (745 or 748 or 736 or 737 or 1688)) return;
            }
            else if (windows.Length == 0 && message.LogMessageId is not (734 or 735 or 1687 or 1688 or 1689)) return;

            var line = new StringBuilder($"{now:HH:mm:ss.fff} LOG id={message.LogMessageId} windows=[{string.Join(", ", windows)}]");
            if (captureRetainers || message.LogMessageId == 1688)
                line.Append($" retainerSelected={selectedRetainer}");
            AppendLogParameters(line, message);
            purchaseCapture.Add(line.ToString());
        }
    }

    private static void AppendLogParameters(StringBuilder line, ILogMessage message)
    {
        for (var i = 0; i < message.ParameterCount; i++)
        {
            line.Append($" p{i}=");
            if (message.TryGetIntParameter(i, out var number))
                line.Append(number);
            else if (message.TryGetStringParameter(i, out var text))
                line.Append(JsonSerializer.Serialize(text.ExtractText()))
                    .Append(" hex=").Append(Convert.ToHexString(text.Data.Span));
            else
                line.Append("<unsupported>");
        }
    }

    private static void AppendTradeLogEntity(StringBuilder line, string role, ILogMessageEntity? entity)
    {
        if (entity is not { IsPlayer: true }) return;
        line.Append($" {role}Player=").Append(JsonSerializer.Serialize(entity.Name.ExtractText()))
            .Append($" {role}WorldId={entity.HomeWorldId}");
    }

    // Called under purchaseCaptureLock, only while the trade capture is active.
    private bool ObserveTradeCapture(DateTime now)
    {
        var visible = IsAddonVisible("Trade");
        var open = visible || condition[ConditionFlag.TradeOpen];
        if (open)
        {
            if (!tradeWasOpen) tradePartner = null;
            tradeLastOpen = now;
            var partner = ReadTradePartner(visible);
            if (!tradeWasOpen || (partner != null && partner != tradePartner))
            {
                tradePartner = partner;
                purchaseCapture.Add($"{now:HH:mm:ss.fff} TRADE context partner={JsonSerializer.Serialize(tradePartner)}");
            }
        }
        else if (tradeWasOpen)
        {
            tradeLastOpen = now;
            purchaseCapture.Add($"{now:HH:mm:ss.fff} TRADE closed partner={JsonSerializer.Serialize(tradePartner)}");
        }
        tradeWasOpen = open;
        return open || now - tradeLastOpen <= TradeCaptureTail;
    }

    private string? ReadTradePartner(bool visible)
    {
        var inventory = InventoryManager.Instance();
        if (inventory != null && inventory->TradePartnerEntityId != 0 &&
            objectTable.SearchByEntityId(inventory->TradePartnerEntityId) is IPlayerCharacter player)
            return player.Name.TextValue;

        var trade = visible ? TradeStringArray.Instance() : null;
        if (trade == null) return null;
        var name = trade->TradePartnerName.ToString();
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    private static bool HasSelectedRetainer() => SelectedRetainerId() != 0;

    private static ulong SelectedRetainerId()
    {
        var order = ItemOrderModule.Instance();
        return order == null ? 0 : order->ActiveRetainerId;
    }

    internal string? CurrentKey()
    {
        var player = objectTable.LocalPlayer;
        return player == null ? null : CharacterOf(player);
    }

    private static string CharacterOf(IPlayerCharacter player)
    {
        var world = player.HomeWorld.ValueNullable?.Name.ToString() ?? "?";
        return $"{player.Name.TextValue}@{world}";
    }

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;

        try
        {
            FastCheck(now);
            purchases.Flush(now);
            ledger.SaveIfDue(false);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Fehler bei der Erkennung von Gil-Änderungen.");
        }

    }

    // ---------- Gil-Änderungen (NPC-Händler, Reparatur) ----------

    private void FastCheck(DateTime now)
    {
        if (now < nextFast) return;
        nextFast = now.AddMilliseconds(250);

        lock (purchaseCaptureLock)
        {
            if (captureTrade && IsPurchaseCaptureActive(now)) ObserveTradeCapture(now);
        }

        var player = objectTable.LocalPlayer;
        var loading = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
        var key = player == null ? null : CharacterOf(player);
        var sessionEnded = key != null ? key != CharacterKey : !loading && pendingTeleport is not { Loading: true };
        if (HasSession && sessionEnded)
        {
            EndWalletSession();
            ledger.SaveIfDue(true);
        }
        ResolveTeleportExpense(now, loading);
        ProcessPendingOther(now);
        if (!ObserveTeleport(now, player, loading) || loading || key == null)
        {
            previousMarketDebit = null;
            return;
        }

        PollAddons(now);

        if (now >= nextRetainer)
        {
            nextRetainer = now.AddSeconds(1);
            ledger.ReconcileRetainerSales(now);
        }

        var im = InventoryManager.Instance();
        if (im == null) return;
        long gil = im->GetInventoryItemCount(GilItemId);
        var before = lastWalletReadUtc;
        var delta = RecordWalletSample(key, gil, now);
        if (delta != 0) OnGilChanged(key, delta, before, now);
    }

    private long RecordWalletSample(string key, long gil, DateTime now)
    {
        var newSession = CharacterKey != key;
        if (newSession)
        {
            fastLast = -1;
            fastZeroStrikes = 0;
        }
        // Beim Laden kann kurz 0 gelesen werden: Null-Werte werden einige Male ignoriert.
        if (gil == 0 && fastLast < 0) return 0;
        if (gil == 0 && fastLast > 0 && fastZeroStrikes < 4)
        {
            fastZeroStrikes++;
            return 0;
        }
        fastZeroStrikes = 0;

        var firstReading = fastLast < 0;
        var delta = firstReading ? 0 : gil - fastLast;
        var localDay = Clock.LocalDay(now);
        if (newSession || walletDay != localDay)
        {
            ledger.DayStart(key, gil, fastLast, now);
            walletDay = localDay;
        }
        CharacterKey = key;
        HasSession = true;
        fastLast = gil;
        lastWalletReadUtc = now;

        var scheduled = now >= nextCheck;
        if (scheduled) nextCheck = now.AddSeconds(Math.Max(5, config.SnapshotIntervalSeconds));
        if (newSession || firstReading || delta != 0 || scheduled)
        {
            var retainerGil = ledger.RetainerTotal(key);
            if (newSession || gil != lastSnapshotGil || retainerGil != lastRet || (now - lastSnapUtc).TotalMinutes >= 30)
            {
                ledger.AddSnapshot(key, gil, retainerGil, now);
                lastSnapshotGil = gil;
                lastRet = retainerGil;
                lastSnapUtc = now;
            }
        }
        return delta;
    }

    private void EndWalletSession()
    {
        HasSession = false;
        CharacterKey = null;
        fastLast = -1;
        fastZeroStrikes = 0;
        pendingTeleport = null;
        teleportCastCharged = false;
        previousMarketDebit = null;
    }

    /// <summary>Tracks the cast and indicates when it is safe to compare the wallet across a zone change.</summary>
    private bool ObserveTeleport(DateTime now, IPlayerCharacter? player, bool loading)
    {
        if (pendingTeleport is { } expired && now >= expired.Until)
        {
            if (expired.Loading) fastLast = -1;
            pendingTeleport = null;
        }

        if (player == null || (loading && pendingTeleport.HasValue))
        {
            // A teleport can charge on arrival. Keep the pre-zone balance, but never bridge a logout.
            if (pendingTeleport is { Loading: true }) return false;
            if (loading && pendingTeleport is { } teleport)
                pendingTeleport = (teleport.Character, now + TeleportLoadingWindow, true);
            else
            {
                pendingTeleport = null;
                fastLast = -1;
            }
            teleportCastCharged = false;
            return false;
        }

        if (pendingTeleport is { Loading: true } arrival)
        {
            fastZeroStrikes = 0;
            if (arrival.Character == CurrentKey())
                pendingTeleport = (arrival.Character, now + TeleportPaymentWindow, false);
            else
            {
                pendingTeleport = null;
                fastLast = -1;
            }
        }

        if (!IsTeleportCast(player)) teleportCastCharged = false;
        else if (!teleportCastCharged && player.TotalCastTime - player.CurrentCastTime <= TeleportCastEndTolerance &&
                 CurrentKey() is { } character)
            pendingTeleport = (character, now + TeleportPaymentWindow, false);
        return true;
    }

    private static bool IsTeleportCast(IPlayerCharacter player) => player.IsCasting &&
        ((player.CastActionType == (uint)ActionType.Action && player.CastActionId == TeleportActionId) ||
         (player.CastActionType == (uint)ActionType.GeneralAction && player.CastActionId == TeleportGeneralActionId));

    private void ResolveTeleportExpense(DateTime now, bool loading)
    {
        if (pendingTeleportExpense is not { } pending) return;

        // The deduction can arrive before the territory changes. Wait through loading when it does.
        if (loading && !pending.Loading)
        {
            pendingTeleportExpense = (pending.Entry, now + TeleportLoadingWindow, true);
            return;
        }

        var character = loading ? null : CurrentKey();
        if (character == pending.Entry.Character && (pending.Loading || now >= pending.Until))
            SaveTeleportExpense(clientState.TerritoryType);
        else if (now >= pending.Until || (character != null && character != pending.Entry.Character))
            SaveTeleportExpense();
    }

    private void SaveTeleportExpense(uint territoryId = 0)
    {
        if (pendingTeleportExpense is not { } pending) return;
        pendingTeleportExpense = null;

        try
        {
            if (territoryId != 0 && data.GetExcelSheet<TerritoryType>().TryGetRow(territoryId, out var territory))
            {
                var name = territory.PlaceName.ValueNullable?.Name.ToString();
                if (string.IsNullOrWhiteSpace(name))
                    name = territory.PlaceNameZone.ValueNullable?.Name.ToString();
                pending.Entry.Note = name ?? "";
            }
        }
        finally
        {
            ledger.AddEntry(pending.Entry);
        }
    }

    private void OnGilChanged(string key, long delta, DateTime before, DateTime now)
    {
        var marketDebit = previousMarketDebit;
        previousMarketDebit = null;
        var open = OpenAddons(now);
        var hovered = NormalizeItemId(gameGui.HoveredItem);

        // Für die Fehlersuche: zusätzlich alle weiteren bekannten Fenster, die gerade offen sind.
        var visibleNow = CandidateAddons.Where(IsAddonVisible).ToList();
        var shown = open.Union(visibleNow).ToList();
        lock (purchaseCaptureLock)
        {
            if (IsPurchaseCaptureActive(now))
            {
                if (captureTrade)
                {
                    if (ObserveTradeCapture(now) && IsPurchaseCaptureActive(now))
                        purchaseCapture.Add($"{now:HH:mm:ss.fff} WALLET delta={delta:+0;-0;0} tradePartner={JsonSerializer.Serialize(tradePartner)}");
                }
                else
                {
                    var windows = captureRetainers
                        ? RetainerCaptureAddons.Where(IsAddonVisible)
                        : shown.Intersect(PurchaseAddons);
                    var retainerContext = captureRetainers ? $" retainerSelected={HasSelectedRetainer()}" : "";
                    purchaseCapture.Add($"{now:HH:mm:ss.fff} WALLET delta={delta:+0;-0;0} windows=[{string.Join(", ", windows)}] hoveredItem={hovered}{retainerContext}");
                }
            }
        }
        recentGil.Insert(0, $"{(delta > 0 ? "+" : "")}{delta:N0} | {(shown.Count > 0 ? string.Join(", ", shown) : "-")} | item {hovered}");
        if (recentGil.Count > 30) recentGil.RemoveAt(recentGil.Count - 1);

        var total = Math.Abs(delta);
        var retainerId = delta > 0 ? SelectedRetainerId() : 0;

        if (delta < 0 && open.Contains("Bank")) RememberOutflow(total);

        // Reparatur: nur Ausgaben.
        if (open.Contains("Repair"))
        {
            if (delta < 0 && config.TrackRepairs)
            {
                ledger.AddEntry(new LedgerEntry
                {
                    TimeUtc = now,
                    Kind = EntryKind.Purchase,
                    ItemName = SpecialItems.Repair,
                    Quantity = 1,
                    TotalGil = total,
                    Character = key,
                    Source = EntrySources.Repair,
                });
            }
            return;
        }

        // A currently open market board takes precedence over a shop that just closed.
        var marketVisible = visibleNow.Contains("ItemSearch") || visibleNow.Contains("ItemSearchResult");
        var shopVisible = visibleNow.Contains("Shop") || visibleNow.Contains("InclusionShop");
        if (retainerId == 0 && (shopVisible || ((delta > 0 || !marketVisible) &&
            (open.Contains("Shop") || open.Contains("InclusionShop")))))
        {
            if (!config.TrackNpcShop) return;
            if (delta > 0)
            {
                var match = ledger.SettleDirectSaleWallet(key, total, before, now, retainerId);
                if (match == DirectSaleWalletMatch.Matched) return;
                if (match == DirectSaleWalletMatch.Ambiguous)
                {
                    pendingOther.Add((delta, now, string.Join(", ", shown), key, marketDebit, before, retainerId));
                    return;
                }
            }

            uint itemId = 0;
            var name = "";
            var qty = 1;

            // Das Item unter dem Mauszeiger wird nur übernommen, wenn der Betrag zum Händlerpreis passt.
            var sheet = data.GetExcelSheet<Item>();
            if (hovered != 0 && sheet != null && sheet.TryGetRow(hovered, out var row))
            {
                var unit = delta < 0 ? row.PriceMid : row.PriceLow;
                if (unit > 0 && total % unit == 0)
                {
                    itemId = hovered;
                    name = row.Name.ToString();
                    qty = (int)Math.Min(int.MaxValue, total / unit);
                }
            }

            var entry = new LedgerEntry
            {
                Kind = delta < 0 ? EntryKind.Purchase : EntryKind.Sale,
                TimeUtc = now,
                ItemId = itemId,
                ItemName = name,
                Quantity = Math.Max(1, qty),
                TotalGil = total,
                Character = key,
                Source = EntrySources.Npc,
            };
            purchases.Observe(entry, fromLog: false);
            return;
        }

        // Marktbrett-Kauf: Gil sinkt, während die Marktbrett-Suche offen ist.
        if (delta < 0 && (marketVisible || open.Contains("ItemSearch") || open.Contains("ItemSearchResult")))
        {
            if (config.TrackMarketBuys)
            {
                var debit = new LedgerEntry
                {
                    Kind = EntryKind.Purchase,
                    TimeUtc = now,
                    Quantity = 1,
                    TotalGil = total,
                    Character = key,
                    Source = EntrySources.Market,
                };
                purchases.Observe(debit, fromLog: false);
                previousMarketDebit = debit.Id;
            }
            return;
        }

        // Retainer-Gil-Fenster und FC-Kasse: reine Umbuchungen, keine Einnahme/Ausgabe.
        if (open.Contains("Bank") || open.Contains("FreeCompanyChest")) return;

        if (delta < 0 && pendingTeleport is { } teleport && teleport.Character == key && now < teleport.Until)
        {
            pendingTeleport = null;
            teleportCastCharged = objectTable.LocalPlayer is { } player && IsTeleportCast(player);
            if (config.TrackOtherGil)
            {
                SaveTeleportExpense();
                var expense = new LedgerEntry
                {
                    Kind = EntryKind.Purchase,
                    TimeUtc = now,
                    ItemName = SpecialItems.Teleport,
                    TotalGil = total,
                    Character = key,
                    Source = EntrySources.Teleport,
                };
                pendingTeleportExpense = (expense, now + TeleportPaymentWindow, false);
            }
            return;
        }

        // Alles andere (Quests, Post, Handel, Gegenstände …): kurz warten, ob eine Retainer-Bewegung dazu passt, dann als "Sonstiges" erfassen.
        var possibleReturn = delta > 0 ? marketDebit : null;
        if (config.TrackOtherGil || possibleReturn.HasValue || retainerId != 0)
            pendingOther.Add((delta, now, string.Join(", ", shown), key, possibleReturn, before, retainerId));
    }

    private void ProcessPendingOther(DateTime now)
    {
        retainerMoves.RemoveAll(m => (now - m.At).TotalSeconds > 30);
        retainerWithdrawals.RemoveAll(m => (now - m.At).TotalSeconds > 6);

        for (var i = 0; i < pendingOther.Count;)
        {
            var p = pendingOther[i];
            if ((now - p.At).TotalSeconds < 2.2) break;
            pendingOther.RemoveAt(i);

            var withdrawal = p.Delta > 0 && ConsumeRetainerWithdrawal(p.Key, p.Delta, p.At);
            // Passende Gegenbewegung beim Retainer (Ein-/Auszahlung) = Umbuchung.
            var idx = retainerMoves.FindIndex(m => m.Character == p.Key && m.Signed == -p.Delta &&
                Math.Abs((m.At - p.At).TotalSeconds) <= 6);
            if (idx >= 0)
            {
                retainerMoves.RemoveAt(idx);
                continue;
            }

            if (withdrawal) continue;
            var partner = tradeGil.TryMatch(p.Key, p.Delta, p.At, now);
            if (partner == null && p.MarketDebit is Guid debit && purchases.TryDiscardMarketReversal(debit, p.Key, p.Delta, p.At))
                continue;
            var match = p.Delta > 0 && partner == null
                ? ledger.SettleDirectSaleWallet(p.Key, p.Delta, p.Before, p.At, p.RetainerId)
                : DirectSaleWalletMatch.None;
            if (match == DirectSaleWalletMatch.Matched) continue;
            var ambiguous = match == DirectSaleWalletMatch.Ambiguous;
            if (!config.TrackOtherGil && !ambiguous) continue;

            ledger.AddEntry(new LedgerEntry
            {
                TimeUtc = p.At,
                Kind = p.Delta > 0 ? EntryKind.Sale : EntryKind.Purchase,
                ItemName = SpecialItems.Other,
                Quantity = 1,
                TotalGil = Math.Abs(p.Delta),
                Character = p.Key,
                Source = EntrySources.Other,
                PossibleDuplicatePayout = ambiguous,
                Note = partner != null
                    ? L.F(p.Delta > 0 ? "trade.received" : "trade.sent", Ui.Gil(Math.Abs(p.Delta)), partner)
                    : NoteFor(p.At, p.Note),
            });
        }
    }

    private bool ConsumeRetainerWithdrawal(string character, long amount, DateTime at)
    {
        var index = retainerWithdrawals.FindIndex(w => w.Character == character && amount <= w.Balance &&
            (at - w.At).Duration() <= TimeSpan.FromMilliseconds(750));
        if (index < 0) return false;
        var withdrawal = retainerWithdrawals[index];
        retainerWithdrawals.RemoveAt(index);
        ledger.ApplyRetainerWithdrawal(withdrawal.Character, withdrawal.RetainerId, withdrawal.Balance, amount, withdrawal.At, at);
        CaptureRetainer($"TRANSFER withdrawal gil={amount}");
        return true;
    }

    /// <summary>Beschriftung: die passende Systemmeldung (z. B. Pflichtinstanz-Belohnung), sonst die offenen Fenster.</summary>
    private static string NoteFor(DateTime at, string fallback)
    {
        var msgs = GilMessages.Near(at, 5);
        return msgs.Count > 0 ? string.Join("  |  ", msgs) : fallback;
    }

    // ---------- Fenster-Beobachtung ----------

    private void PollAddons(DateTime now)
    {
        foreach (var name in WatchedAddons)
            if (IsAddonVisible(name)) addonSeen[name] = now;
    }

    private List<string> OpenAddons(DateTime now)
    {
        var list = new List<string>();
        foreach (var kv in addonSeen)
            if (now - kv.Value <= AddonWindow) list.Add(kv.Key);
        return list;
    }

    private static uint NormalizeItemId(ulong raw)
    {
        if (raw == 0 || raw >= 2_000_000) return 0;
        if (raw >= 1_000_000) raw -= 1_000_000;
        else if (raw >= 500_000) raw -= 500_000;
        return (uint)raw;
    }

    /// <summary>
    /// Prüft, ob ein Spielfenster geladen und sichtbar ist. Die Rückgabeart von GetAddonByName
    /// unterscheidet sich je nach Dalamud-Version, daher wird sie allgemein ausgewertet.
    /// </summary>
    private bool IsAddonVisible(string name)
    {
        try
        {
            object? r = gameGui.GetAddonByName(name);
            if (r == null) return false;
            if (r is nint p) return p != 0;

            // Die Form des Rückgabetyps ist je Dalamud-Version fest: Reflection-Suche nur einmal pro Typ, danach aus dem Cache.
            var t = r.GetType();
            if (!addonProps.TryGetValue(t, out var props))
            {
                props = (t.GetProperty("IsNull"), t.GetProperty("IsVisible"));
                addonProps[t] = props;
            }
            if (props.IsNull?.GetValue(r) is true) return false;
            var vis = props.IsVisible?.GetValue(r);
            return vis is bool b ? b : true;
        }
        catch
        {
            return false;
        }
    }

    // ---------- Retainer-Einnahmen ----------

    private void RememberOutflow(long amount)
    {
        var now = DateTime.UtcNow;
        outflows.RemoveAll(o => (now - o.At).TotalMinutes > 3);
        outflows.Add((amount, now));
    }

    private bool TakeMatchingOutflow(long amount)
    {
        var now = DateTime.UtcNow;
        var i = outflows.FindIndex(o => o.Amount == amount && (now - o.At).TotalMinutes <= 3);
        if (i < 0) return false;
        outflows.RemoveAt(i);
        return true;
    }

    internal void ObserveRetainerList(ulong character)
    {
        var key = CurrentKey();
        var manager = RetainerManager.Instance();
        if (key == null || manager == null || !manager->IsReady || HasSelectedRetainer()) return;
        var now = DateTime.UtcNow;
        if (character == 0) return;
        var count = manager->GetRetainerCount();
        for (uint i = 0; i < count; i++)
        {
            var retainer = manager->GetRetainerBySortedIndex(i);
            if (retainer == null || retainer->RetainerId == 0 || string.IsNullOrEmpty(retainer->NameString)) continue;
            var sample = new RetainerMarketSnapshot(character, retainer->RetainerId, key, retainer->NameString,
                "", now, retainer->Gil, []);
            ObserveRetainerBalance(sample, fromBellList: true);
        }
    }

    // ---------- Retainer ----------

    internal void ObserveActiveRetainer(RetainerMarketSnapshot snapshot)
        => ObserveRetainerBalance(snapshot, fromBellList: false);

    private void ObserveRetainerBalance(RetainerMarketSnapshot snapshot, bool fromBellList)
    {
        var previous = ledger.ActiveRetainerGil(snapshot.Character, snapshot.RetainerId);
        var bank = !fromBellList && (IsAddonVisible("Bank") || OpenAddons(snapshot.TimeUtc).Contains("Bank"));
        var delta = previous is long before ? snapshot.Gil - before : 0;
        var deposit = delta > 0 && (bank || TakeMatchingOutflow(delta));
        if (!ledger.ObserveRetainerBalance(snapshot, config.TrackRetainerSales, bank || deposit, fromBellList)) return;
        CaptureRetainer($"BALANCE source={(fromBellList ? "bell" : "active")} retainer={snapshot.Retainer} " +
            $"before={previous?.ToString() ?? "unknown"} after={snapshot.Gil} bank={bank}");
        if (delta < 0 || deposit)
            retainerMoves.Add((snapshot.Character, delta, snapshot.TimeUtc));
    }

    // ---------- Gehilfen-Angebote ----------

    public string? HomeWorldName()
    {
        if (!string.IsNullOrWhiteSpace(config.HomeWorld)) return config.HomeWorld.Trim();
        var hw = objectTable.LocalPlayer?.HomeWorld.ValueNullable;
        return hw?.Name.ToString();
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        chat.LogMessage -= ObserveTransactionLog;
        chat.LogMessage -= CapturePurchaseLog;
        toastGui.ErrorToast -= OnErrorToast;
        purchases.Flush(DateTime.UtcNow, force: true);
        SaveTeleportExpense();
    }
}
