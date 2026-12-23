using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;

namespace GilBanking.Windows;

public sealed class MainWindow : Window
{
    private const string WindowTitle = "Gil-Banking";
    private const string WindowId = "###GilBankingMain";
    private readonly Ledger ledger;
    private readonly GilTracker tracker;
    private readonly ChatTracker chat;
    private readonly Configuration config;

    private static readonly string[] DefaultCompactCards = ["card.gil", "card.retainer", "card.walletChange", "card.recordedNet"];
    private readonly TitleBarButton overviewToggle;
    private readonly TitleBarButton compactFilters;
    private Vector2? compactFilterAnchor;
    private string[]? compactCards;
    private Vector2? lastWindowSize;
    private Vector2? nextWindowSize;
    private float compactMinWidth = 260;
    private float compactHeight = 160;

    private string? charFilter; // null = alle Charaktere
    private sealed record DisplayPeriod(int Index, (DateTime First, DateTime Last)? CustomDates = null);
    private volatile DisplayPeriod displayPeriod = new(1);
    private const int CustomRange = 4;
    private DateTime calendarMonth;
    private DateTime? calendarFirst;
    private DateTime? calendarLast;
    private bool calendarRange;

    private string search = "";
    private int kindFilter;
    private string? salesSource;
    private EntryKind? itemType;
    private int itemQuality;
    private string itemSearch = "";
    private int expenseType;
    private string expenseSearch = "";
    private LedgerEntry? entryToEdit;
    private EntryEditor? entryEditor;
    private List<(LedgerEntry Debit, LedgerEntry Log)> marketRepairPreview = new();
    private bool marketRepairStale;
    private List<(LedgerEntry Payout, LedgerEntry Sale)> directRetainerRepairPreview = new();
    private bool directRetainerRepairStale;
    private string? retainerWorld;
    private (string Character, string Retainer)? retainerFilter;

    private int manKind;
    private string manName = "";
    private int manQty = 1;
    private int manTotal;
    private string manNote = "";

    private string kwSale;
    private string exportInfo = "";
    private bool selectSettings;

    private readonly ConsolidationView consolidation;
    private string pathData;
    private string pathExport;
    private string pathInfo = "";
    private bool pathOk = true;

    private string scopeCustom;

    // Zwischengespeicherte Auswertungen: nur bei Änderungen (Filter/Daten) oder alle paar Sekunden neu berechnet.
    private readonly Cache<OverviewData> overviewCache = new();
    private readonly Cache<OverviewCharts> overviewChartsCache = new();
    private readonly Cache<string> collapsedWealthCache = new();
    private readonly Cache<ReconcileView> reconcileCache = new();
    private readonly Cache<ReconcileDetails> reconcileDetailsCache = new();
    private readonly Cache<List<LedgerEntry>> salesCache = new();
    private readonly Cache<List<ItemStat>> itemsCache = new();
    private readonly Cache<List<string>> charsCache = new();
    private readonly Cache<RetainerView> retainerCache = new();
    private readonly Cache<List<LedgerEntry>> expenseCache = new();
    private readonly Cache<List<LedgerEntry>> retainerSalesCache = new();
    private readonly Cache<List<LedgerEntry>> directRetainerEvidenceCache = new();
    private readonly Cache<List<(RetainerMarketSnapshot Scan, RetainerMarketListing Listing, string Name)>> marketListingCache = new();
    private string marketSearch = "";
    private string? marketWorld;
    private (string Character, string Retainer)? marketRetainer;
    private int marketQuality;
    private int marketEvidence;
    private readonly ColumnSort salesSort = new(0, descending: true);
    private readonly ColumnSort expensesSort = new(0, descending: true);
    private readonly ColumnSort itemsSort = new(4, descending: true);
    private readonly ColumnSort listingsSort = new();
    private readonly ColumnSort historySort = new(6, descending: true);
    private readonly ColumnSort dealsSort = new();
    private readonly ColumnSort watchSort = new();
    private readonly ColumnSort reconcileDaysSort = new(0, descending: true);
    private string? reconcileCharacter;
    private (DateTime Day, long Difference)? adjustmentDraft;
    private string adjustmentAmount = "";
    private string adjustmentNote = "";
    private bool adjustmentStale;
    private LedgerEntry? adjustmentToRemove;
    private LedgerEntry? payoutToEdit;
    private bool openPayoutEditor;
    private bool payoutChanged;
    private readonly List<PayoutDraft> payoutDrafts = new();

    private sealed class PayoutDraft
    {
        public string Name = "";
        public bool IsHq;
        public int Quantity = 1;
        public string Net = "";
    }

    private sealed class EntryEditor(LedgerEntry entry)
    {
        public LedgerEntry Entry { get; } = entry;
        public EntryFields Expected { get; } = EntryFields.From(entry);
        public string Time = entry.TimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        public string Item = entry.ItemName;
        public bool Hq = entry.IsHq;
        public int Quantity = entry.Quantity;
        public string Total = entry.TotalGil.ToString(CultureInfo.InvariantCulture);
        public string Note = entry.Note ?? "";
        public List<string> Characters = [];
        public int Kind = (int)entry.Kind;
        public int CharacterIndex;
        public int SourceIndex;
        public bool Stale;
    }
    private readonly DealScanner deals;
    private string dealsMessage = "";
    private readonly PriceCache prices;
    private readonly LocalMarket local;

    // Watchlist-Eingabe
    private string watchText = "";
    private string watchSearched = "";
    private List<(uint Id, string Name)> watchResults = new();
    private uint watchPick;
    private int watchWish = 0;
    private int watchQuality = 0;

    // Speicherorte der Marktdaten
    private string pathPrice;
    private string pathLocal;
    private string pricePathInfo = "";
    private string localPathInfo = "";
    private bool pricePathOk = true;
    private bool localPathOk = true;
    private string settingsSection = "section.language";

    internal MainWindow(Ledger ledger, GilTracker tracker, ChatTracker chat, Configuration config, DealScanner deals,
                      PriceCache prices, LocalMarket local, RetainerLister lister, MarketPurchaser buyer, ConsolidationRun run, MainInventory inventory)
        : base(WindowTitle + WindowId)
    {
        this.ledger = ledger;
        this.tracker = tracker;
        this.chat = chat;
        this.config = config;
        this.deals = deals;
        this.prices = prices;
        this.local = local;
        pathPrice = config.PriceCacheDirectory;
        pathLocal = config.LocalMarketDirectory;
        kwSale = config.SaleKeywords;
        pathData = config.DataDirectory;
        pathExport = config.ExportDirectory;
        scopeCustom = config.TooltipCustomScope;
        consolidation = new ConsolidationView(ledger, config, lister, buyer, run, inventory);

        overviewToggle = new TitleBarButton
        {
            Icon = CompactOverviewIcon(),
            ShowTooltip = () => ImGui.SetTooltip(L.T(config.CompactOverview ? "overview.expand" : "overview.compact")),
            Click = _ => SetCompactOverview(!config.CompactOverview),
        };
        TitleBarButtons.Add(overviewToggle);
        compactFilters = new TitleBarButton
        {
            Icon = FontAwesomeIcon.Filter,
            Priority = -1,
            ShowTooltip = () => ImGui.SetTooltip($"{L.T("header.filters")}\n" +
                $"{L.T("header.character")}: {charFilter ?? L.T("all")}\n{L.T("header.period")}: {PeriodLabel()}"),
            Click = _ => compactFilterAnchor = ImGui.GetItemRectMax(),
        };
        if (config.CompactOverview) TitleBarButtons.Add(compactFilters);
    }

    public override void PreDraw()
    {
        var window = ImGuiP.FindWindowByName(WindowTitle + WindowId);
        if (!window.IsNull && window.Collapsed)
        {
            var wealth = collapsedWealthCache.Get($"{ledger.Revision}|{charFilter}|{L.Culture.Name}", () =>
            {
                var (wallet, retainer) = ledger.LatestWealth(SelectedChar());
                return Ui.CompactWealth(wallet + retainer);
            });
            WindowName = $"{WindowTitle} · {wealth}{WindowId}";
        }
        else
        {
            WindowName = WindowTitle + WindowId;
        }

        var compact = config.CompactOverview;
        Size = nextWindowSize ?? (compact ? new Vector2(config.CompactOverviewWidth, compactHeight)
            : new Vector2(config.FullWindowWidth, config.FullWindowHeight));
        SizeCondition = nextWindowSize.HasValue ? ImGuiCond.Always : ImGuiCond.FirstUseEver;
        nextWindowSize = null;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = compact ? new Vector2(compactMinWidth, compactHeight) : new Vector2(760, 480),
            MaximumSize = new Vector2(float.MaxValue, compact ? compactHeight : float.MaxValue),
        };
        Flags = compact ? ImGuiWindowFlags.NoScrollbar : ImGuiWindowFlags.None;
        var theme = WindowTheme.Get(config.Theme);
        theme.PushStyle();
        Ui.Theme = theme;
    }

    public override void PostDraw()
    {
        Ui.Theme?.PopStyle();
        Ui.Theme = null;
    }

    private FontAwesomeIcon CompactOverviewIcon() => config.CompactOverview ? FontAwesomeIcon.Expand : FontAwesomeIcon.Compress;

    private void SetCompactOverview(bool compact)
    {
        if (config.CompactOverview == compact) return;
        if (lastWindowSize is { } previous)
        {
            if (compact)
            {
                config.FullWindowWidth = previous.X;
                config.FullWindowHeight = previous.Y;
            }
            else
            {
                config.CompactOverviewWidth = previous.X;
            }
        }
        lastWindowSize = null;
        nextWindowSize = compact ? new Vector2(config.CompactOverviewWidth, compactHeight)
            : new Vector2(config.FullWindowWidth, config.FullWindowHeight);
        config.CompactOverview = compact;
        overviewToggle.Icon = CompactOverviewIcon();
        if (compact)
            TitleBarButtons.Add(compactFilters);
        else
        {
            TitleBarButtons.Remove(compactFilters);
            compactFilterAnchor = null;
        }
        config.Save();
    }

    public void ShowSettings()
    {
        SetCompactOverview(false);
        selectSettings = true;
        IsOpen = true;
    }

    // ---------- Hilfen ----------

    private sealed class Cache<T> where T : class
    {
        private T? value;
        private string key = "";
        private long at;

        public T Get(string k, Func<T> make, long maxAgeMs = 3000)
        {
            var now = Environment.TickCount64;
            if (value == null || k != key || now - at > maxAgeMs)
            {
                value = make();
                key = k;
                at = now;
            }
            return value;
        }
    }

    private sealed record OverviewData(
        long Gil,
        long Retainer,
        long? WalletChange,
        bool PartialWalletHistory,
        Totals Totals);

    private sealed record OverviewCharts(
        List<(DateTime Day, long Income, long Expenses, long? WalletChange)> Daily,
        List<(DateTime T, double V)> Wealth);

    private sealed record ReconcileView(LedgerPeriod Period, List<CharacterReconciliation> Rows);
    private sealed record ReconcileDetails(List<(DateTime Day, long Income, long Expenses, long? WalletChange)> Days,
        List<LedgerEntry> Adjustments);

    private sealed record RetainerEntry(string Character, string Name, long Gil, long Income, DateTime? Last);

    private sealed record RetainerView(List<RetainerEntry> Cards, long TotalGil, long TotalIncome);
    private sealed record SummaryCard(string Key, string Value, Vector4 Color, string? Detail = null,
        Action? OnClick = null, bool Selected = false, string? Hint = null);

    private static string[] Ranges() => new[]
    {
        L.T("range.today"), L.T("range.7"), L.T("range.30"), L.T("range.all"), L.T("range.custom"),
    };

    private static string[] KindFilters() => new[]
    {
        L.T("all"), L.T("filter.sales"), L.T("filter.purchases"),
    };

    private static string[] KindNames() => new[]
    {
        L.T("kind.sale"), L.T("kind.purchase"),
    };

    private sealed class ColumnSort(int column = -1, bool descending = false)
    {
        public int Column { get; private set; } = column;
        public bool Descending { get; private set; } = descending;

        public void Select(int selected)
        {
            Descending = Column == selected && !Descending;
            Column = selected;
        }

        public IEnumerable<T> Apply<T>(IEnumerable<T> rows, params Func<T, IComparable?>?[] keys)
        {
            if (Column < 0 || keys[Column] is not { } key) return rows;
            return Descending ? rows.OrderByDescending(key) : rows.OrderBy(key);
        }
    }

    private string? SelectedChar() => charFilter;

    private string BaseKey()
    {
        var period = displayPeriod;
        return $"{ledger.Revision}|{charFilter ?? "*"}|{period.Index}|{period.CustomDates}|{Clock.TodayKey}|{L.Culture.Name}|{config.ShowConsolidationRows}";
    }

    private static bool Contains(string? value, string search)
        => (value ?? "").Contains(search, StringComparison.OrdinalIgnoreCase);

    private static string WorldOf(string character)
    {
        var separator = character.LastIndexOf('@');
        return separator < 0 ? "" : character[(separator + 1)..];
    }

    private static string RetainerOf(LedgerEntry entry) => entry.Retainer.Length != 0 ? entry.Retainer
        : SpecialItems.IsRetainerLump(entry.ItemName) ? SpecialItems.RetainerNameOf(entry.ItemName) : "";

    private static string[] QualityFilters() => [L.T("all"), "NQ", "HQ"];

    private static bool MatchesQuality(bool? hq, int filter) => filter == 0 || hq == (filter == 2);

    private static void Summary(params SummaryCard[] cards)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var gap = 10 * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var columns = Math.Min(cards.Length, width >= (170 * scale + gap) * cards.Length - gap ? cards.Length : 2);
        var cardWidth = (width - gap * (columns - 1)) / columns;
        for (var i = 0; i < cards.Length; i++)
        {
            if (i % columns != 0) ImGui.SameLine(0, gap);
            var card = cards[i];
            var buttonId = card.OnClick == null ? null : $"##summary_{card.Key}";
            if (Ui.Card(L.T(card.Key), card.Value, card.Color, cardWidth, card.Color, card.Detail,
                buttonId, card.Selected, card.Hint))
                card.OnClick?.Invoke();
        }
        ImGui.Spacing();
    }

    private const ImGuiTableFlags DataTableFlags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY |
        ImGuiTableFlags.Resizable | ImGuiTableFlags.Hideable | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp;

    private static void FilterSearch(string id, string label, ref string value)
    {
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputTextWithHint(id, L.T(label), ref value, 128, ImGuiInputTextFlags.EnterReturnsTrue))
            ImGui.CloseCurrentPopup();
    }

    private static void FilterOptions(IReadOnlyList<string> values, ref int index)
    {
        for (var i = 0; i < values.Count; i++)
        {
            ImGui.PushID(i);
            if (ImGui.Selectable(values[i], i == index)) index = i;
            if (i == index && ImGui.IsWindowAppearing()) ImGui.SetItemDefaultFocus();
            ImGui.PopID();
        }
    }

    private static void EmptyTableRow(int column)
    {
        if ((ImGui.TableGetColumnFlags(column) & ImGuiTableColumnFlags.IsEnabled) == 0)
        {
            for (column = 0; column < ImGui.TableGetColumnCount(); column++)
                if ((ImGui.TableGetColumnFlags(column) & ImGuiTableColumnFlags.IsEnabled) != 0) break;
        }
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(column);
        TextDimWrapped(L.T("filter.empty"));
    }

    private static void WorldPopup(List<(string Character, string Retainer)> choices, ref string? world)
    {
        var worlds = choices.Select(r => WorldOf(r.Character)).Where(w => w.Length != 0).Distinct().Order().ToList();
        if (world is { } selected && !worlds.Contains(selected)) worlds.Add(selected);
        var worldIndex = world == null ? 0 : worlds.IndexOf(world) + 1;
        FilterOptions([L.T("all"), .. worlds], ref worldIndex);
        world = worldIndex == 0 ? null : worlds[worldIndex - 1];
    }

    private static void RetainerPopup(List<(string Character, string Retainer)> choices, string? world,
        ref (string Character, string Retainer)? retainer)
    {
        var retainers = choices.Where(r => r.Retainer.Length != 0 &&
            (world == null || WorldOf(r.Character) == world))
            .Distinct().OrderBy(r => r.Retainer).ThenBy(r => r.Character).ToList();
        if (retainer is { } selected && !retainers.Contains(selected)) retainers.Add(selected);
        var retainerIndex = retainer.HasValue ? retainers.IndexOf(retainer.Value) + 1 : 0;
        FilterOptions(
            [L.T("all"), .. retainers.Select(r => $"{r.Retainer} ({r.Character})")], ref retainerIndex);
        retainer = retainerIndex == 0 ? null : retainers[retainerIndex - 1];
    }

    private static bool MatchesRetainer(string character, string name, string? world,
        (string Character, string Retainer)? retainer)
        => (world == null || WorldOf(character) == world) &&
           (!retainer.HasValue || retainer.Value == (character, name));

    internal LedgerPeriod SelectedPeriod() => displayPeriod switch
    {
        (0, _) => Clock.TodayStartUtc, // lokaler Kalendertag; die übrigen Zeiträume sind gleitende Fenster
        (1, _) => DateTime.UtcNow.AddDays(-7),
        (2, _) => DateTime.UtcNow.AddDays(-30),
        (CustomRange, { } dates) => LedgerPeriod.LocalDates(dates.First, dates.Last),
        _ => DateTime.MinValue,
    };

    private string PeriodLabel(bool compact = false)
    {
        var period = displayPeriod;
        return period is (CustomRange, { } dates) ? FormatDates(dates.First, dates.Last, compact) : Ranges()[period.Index];
    }

    private static string FormatDates(DateTime first, DateTime last, bool compact)
    {
        var format = !compact || first.Year != last.Year
            ? "d" : L.Culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM", StringComparison.Ordinal);
        var start = first.ToString(format, L.Culture);
        return first == last ? start : $"{start} – {last.ToString(format, L.Culture)}";
    }

    /// <summary>Eingabefeld für einen Speicherordner mit "Übernehmen" und "Standard".</summary>
    private static void StorePathRow(string id, string label, ref string input, ref string info, ref bool ok,
                                     Func<string, (bool Ok, string Error)> apply)
    {
        TextDimWrapped(label);
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputText("##" + id, ref input, 500);
        if (ImGui.Button(L.T("paths.apply") + "##" + id + "a"))
        {
            var r = apply(input);
            ok = r.Ok;
            info = r.Ok ? L.T("store.applied") : r.Error;
        }
        ImGui.SameLine();
        if (ImGui.Button(L.T("paths.reset") + "##" + id + "r"))
        {
            input = "";
            var r = apply("");
            ok = r.Ok;
            info = r.Ok ? L.T("store.applied") : r.Error;
        }
        if (info.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, ok ? Ui.Good : Ui.Bad);
            ImGui.TextWrapped(info);
            ImGui.PopStyleColor();
        }
    }

    private static void TextDimWrapped(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Ui.Dim);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    private static bool Combo(string id, float width, IReadOnlyList<string> items, ref int idx)
    {
        var changed = false;
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo(id, items[Math.Clamp(idx, 0, items.Count - 1)]))
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (ImGui.Selectable(items[i], i == idx))
                {
                    idx = i;
                    changed = true;
                }
            }
            ImGui.EndCombo();
        }
        return changed;
    }

    // ---------- Fenster ----------

    public override void Draw()
    {
        lastWindowSize = ImGui.GetWindowSize() / ImGuiHelpers.GlobalScale;
        if (config.CompactOverview)
        {
            DrawCompactFilters();
            DrawCompactOverview();
            return;
        }

        DrawHeader();
        ImGui.Spacing();

        (string Key, Action Draw)[] tabs =
        [
            ("overview", DrawOverview), ("sales", DrawSales), ("items", DrawItems), ("expenses", DrawExpenses),
            ("retainers", DrawRetainers), ("retainerMarket", DrawRetainerMarket),
            ("consolidation", consolidation.Draw), ("settings", DrawSettings),
        ];
        var style = ImGui.GetStyle();
        var widths = tabs.Select(tab => MathF.Ceiling(ImGui.CalcTextSize(L.T($"tab.{tab.Key}")).X + 2 * style.FramePadding.X)).ToArray();
        var spare = ImGui.GetContentRegionAvail().X - widths.Sum() - (tabs.Length - 1) * style.ItemInnerSpacing.X;
        if (ImGui.BeginTabBar("##gl_tabs", ImGuiTabBarFlags.FittingPolicyScroll))
        {
            var tabBar = ImGui.GetCurrentContext().CurrentTabBar;
            var tabPadding = tabBar.FramePadding;
            var space = Math.Max(0, spare);
            for (var i = 0; i < tabs.Length; i++)
            {
                var (key, draw) = tabs[i];
                var id = key == "retainerMarket" ? "retainer_market" : key;
                var flags = key == "settings" && selectSettings ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
                var extra = MathF.Floor(space * (i + 1) / tabs.Length) - MathF.Floor(space * i / tabs.Length);
                ImGui.SetNextItemWidth(widths[i] + extra);
                // ImGui positions tab labels from the bar's cached left padding.
                tabBar.FramePadding = new Vector2(tabPadding.X + MathF.Floor(extra / 2), tabPadding.Y);
                var selected = ImGui.BeginTabItem(L.T($"tab.{key}") + $"###gl_tab_{id}", flags);
                tabBar.FramePadding = tabPadding;
                if (!selected) continue;
                draw();
                ImGui.EndTabItem();
            }
            selectSettings = false;

            ImGui.EndTabBar();
        }
        DrawPayoutEditor();
        DrawEntryEditor();
    }

    private void DrawRetainerMarket()
    {
        var character = SelectedChar();
        var period = SelectedPeriod();
        var snapshots = ledger.RetainerMarketSnapshots().Where(s => character == null || s.Character == character).ToList();
        var sales = retainerSalesCache.Get(BaseKey(), () => ledger.EntriesSnapshot()
            .Where(e => e.Source == EntrySources.Retainer && e.Kind == EntryKind.Sale &&
                (character == null || e.Character == character) && (config.ShowConsolidationRows || !e.IsTransfer))
            .OrderByDescending(e => e.TimeUtc).ToList());
        var known = ledger.RetainerList(character);
        var retainers = snapshots.Select(s => (s.Character, s.Retainer))
            .Concat(sales.Select(e => (e.Character, RetainerOf(e))))
            .Concat(known.Select(r => (r.Character, r.Name))).ToList();

        if (!ImGui.BeginTabBar("##retainer_market_views")) return;
        if (ImGui.BeginTabItem(L.T("retmarket.active")))
        {
            var listings = marketListingCache.Get(BaseKey(), () => snapshots
                .SelectMany(s => s.Listings.Select(l => (s, l, Market.Items.NameOf(l.ItemId)))).ToList());
            var rows = listings.Where(r => MatchesRetainer(r.Scan.Character, r.Scan.Retainer, marketWorld, marketRetainer) &&
                MatchesQuality(r.Listing.IsHq, marketQuality) && Contains(r.Name, marketSearch)).ToList();
            Summary(new("retmarket.listingCount", Ui.Gil(rows.Count), Ui.Text),
                new("retmarket.listedUnits", Ui.Gil(rows.Sum(r => (long)r.Listing.Quantity)), Ui.Text),
                new("retmarket.askingValue", Ui.Gil(rows.Sum(r => r.Listing.UnitPrice * r.Listing.Quantity)), Ui.Gold));
            var unscanned = known
                .Where(r => MatchesRetainer(r.Character, r.Name, marketWorld, marketRetainer) &&
                    !snapshots.Any(s => s.Character == r.Character && s.Retainer == r.Name))
                .Select(r => $"{r.Name} ({r.Character})").ToList();
            if (unscanned.Count > 0 &&
                ImGui.CollapsingHeader(L.F("retmarket.unscanned", unscanned.Count) + "###retainer_market_unscanned"))
                foreach (var retainer in unscanned) TextDimWrapped(retainer);
            if (snapshots.Count == 0) TextDimWrapped(L.T("retmarket.scanHelp"));
            var ordered = rows.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase);
            DrawRetainerListings(ordered.ThenBy(r => r.Scan.Character).ThenBy(r => r.Scan.Retainer), rows.Count, retainers);
            ImGui.EndTabItem();
        }
        if (ImGui.BeginTabItem(L.T("retmarket.history")))
        {
            var rows = sales.Where(e => period.Contains(e.TimeUtc) && MatchesRetainer(e.Character, RetainerOf(e), marketWorld, marketRetainer) &&
                MatchesQuality(e.ItemId == 0 && !e.IsHq ? null : e.IsHq, marketQuality) &&
                (marketEvidence == 0 || RetainerEvidence(e) == marketEvidence) && Contains(L.ItemName(e.ItemName), marketSearch)).ToList();
            var unitemized = rows.Where(e => SpecialItems.IsRetainerLump(e.ItemName)).ToList();
            Summary(new("retmarket.net", Ui.Gil(rows.Sum(e => e.CountedGil)), Ui.Good),
                new("retmarket.saleCount", Ui.Gil(rows.Count - unitemized.Count), Ui.Text),
                new("retmarket.soldUnits", Ui.Gil(rows.Where(e => !SpecialItems.IsRetainerLump(e.ItemName)).Sum(e => (long)e.Quantity)), Ui.Text),
                new("retmarket.unitemized", Ui.Gil(unitemized.Sum(e => e.TotalGil)), Ui.Gold));
            var matched = DirectRetainerEvidence().Where(e => e.DirectSale != null &&
                period.Contains(e.TimeUtc) && MatchesRetainer(e.Character, e.Retainer, marketWorld, marketRetainer) &&
                (character == null || e.Character == character)).Take(8).ToList();
            if (matched.Count > 0 && ImGui.CollapsingHeader(L.T("payout.recentDirectMatches")))
                foreach (var entry in matched)
                    TextDimWrapped($"{L.ItemName(entry.ItemName)} · {Ui.Gil(entry.TotalGil)} gil\n{RetainerBalanceDetails(entry)}");
            DrawRetainerHistory(rows, retainers);
            ImGui.EndTabItem();
        }
        ImGui.EndTabBar();
    }

    private void DrawMarketFilters(List<(string Character, string Retainer)> retainers, bool history)
    {
        var filters = new List<(int Column, bool Active, Action DrawPopup)>
        {
            (0, marketSearch.Length != 0, () => FilterSearch("##search", "sales.search", ref marketSearch)),
            (1, marketQuality != 0, () => FilterOptions(QualityFilters(), ref marketQuality)),
            (history ? 4 : 5, marketRetainer.HasValue, () => RetainerPopup(retainers, marketWorld, ref marketRetainer)),
            (history ? 5 : 6, marketWorld != null, () =>
            {
                var previous = marketWorld;
                WorldPopup(retainers, ref marketWorld);
                if (marketWorld != previous && marketWorld != null && marketRetainer is { } selected &&
                    WorldOf(selected.Character) != marketWorld) marketRetainer = null;
            }),
        };
        if (history)
            filters.Add((7, marketEvidence != 0, () => FilterOptions(
                [L.T("all"), L.T("retmarket.notice"), L.T("retmarket.inferred"), L.T("retmarket.unitemized"),
                    L.T("retmarket.legacy"), L.T("payout.manual")],
                ref marketEvidence)));
        FilterHeaders(8, history ? historySort : listingsSort, filters.ToArray());
    }

    private static int RetainerEvidence(LedgerEntry e) => e.ListingGrossGil.HasValue ? 2
        : e.ReportedSaleGil.HasValue ? 1 : SpecialItems.IsRetainerLump(e.ItemName) ? 3 : e.ManuallyItemized ? 5 : 4;

    private void DrawRetainerListings(IEnumerable<(RetainerMarketSnapshot Scan, RetainerMarketListing Listing, string Name)> rows,
        int count, List<(string Character, string Retainer)> retainers)
    {
        if (!BeginRetainerMarketTable("##retainer_market_listings",
            ("col.item", 0), ("filter.quality", 58), ("col.qty", 44), ("col.each", 76), ("col.total", 86),
            ("retmarket.retainer", 104), ("retmarket.world", 98), ("retmarket.lastScan", 132))) return;

        DrawMarketFilters(retainers, history: false);
        if (count == 0) EmptyTableRow(0);
        var ordered = listingsSort.Apply(rows, null, null, r => r.Listing.Quantity, r => r.Listing.UnitPrice,
            r => r.Listing.UnitPrice * r.Listing.Quantity, null, null, r => r.Scan.TimeUtc);
        foreach (var (scan, listing, name) in ordered.Take(1000))
        {
            ImGui.TableNextRow();
            MarketCell(name);
            MarketCell(listing.IsHq ? "HQ" : "NQ");
            MarketCell(listing.Quantity.ToString());
            MarketCell(Ui.Gil(listing.UnitPrice));
            MarketCell(Ui.Gil(listing.UnitPrice * listing.Quantity), Ui.Gold);
            MarketCell(scan.Retainer, detail: scan.Character);
            MarketCell(scan.World);
            MarketCell(Ui.Timestamp(scan.TimeUtc), Ui.Dim);
        }
        ImGui.EndTable();
    }

    private void DrawRetainerHistory(List<LedgerEntry> sales, List<(string Character, string Retainer)> retainers)
    {
        if (!BeginRetainerMarketTable("##retainer_market_history",
            ("col.item", 0), ("filter.quality", 58), ("col.qty", 44), ("retmarket.net", 92), ("retmarket.retainer", 100),
            ("retmarket.world", 96), ("col.time", 132), ("retmarket.evidence", 104))) return;

        DrawMarketFilters(retainers, history: true);
        if (sales.Count == 0) EmptyTableRow(0);
        var ordered = historySort.Apply(sales, null, null, e => SpecialItems.IsRetainerLump(e.ItemName) ? null : e.Quantity,
            e => e.TotalGil, null, null, e => e.TimeUtc, null);
        foreach (var e in ordered.Take(1000))
        {
            var evidence = RetainerEvidence(e);
            var retainer = RetainerOf(e);
            var time = Ui.Timestamp(e.TimeUtc);
            ImGui.TableNextRow();
            MarketCell(L.ItemName(e.ItemName), detail: PayoutTooltip(e));
            PayoutContext(e);
            MarketCell(e.IsHq ? "HQ" : e.ItemId != 0 ? "NQ" : "–");
            MarketCell(evidence == 3 ? "–" : e.Quantity.ToString());
            MarketCell(Ui.Gil(e.TotalGil), Ui.Good,
                e.ListingGrossGil is long gross ? L.F("retmarket.askingTotal", Ui.Gil(gross)) : null);
            MarketCell(retainer.Length == 0 ? "–" : retainer, detail: e.Character);
            MarketCell(WorldOf(e.Character));
            MarketCell(time, Ui.Dim, evidence is 2 or 3 || e.RetainerNoticeTimeUtc.HasValue ? L.F("retmarket.detected", time) : null);
            MarketCell(L.T(evidence switch
            {
                1 => "retmarket.notice", 2 => "retmarket.inferred", 3 => "retmarket.unitemized",
                5 => "payout.manual", _ => "retmarket.legacy",
            }));
            EntryRowContext(e);
        }
        ImGui.EndTable();
    }

    private static string? PayoutTooltip(LedgerEntry entry)
    {
        var balance = RetainerBalanceDetails(entry);
        if (entry.Source != EntrySources.Retainer || !SpecialItems.IsRetainerLump(entry.ItemName))
            return entry.PossibleDuplicatePayout ? L.F("payout.excluded", Ui.Gil(entry.TotalGil)) : balance;
        var action = entry.PossibleDuplicatePayout ? L.F("payout.excluded", Ui.Gil(entry.TotalGil)) : L.T("payout.rightClick");
        return balance == null ? $"{PayoutReason(entry)}\n{action}" : $"{PayoutReason(entry)}\n{action}\n{balance}";
    }

    private static string? RetainerBalanceDetails(LedgerEntry entry) => entry.BalanceEvidence is { } balance
        ? L.F("payout.balanceEvidence", entry.Retainer, Ui.Gil(balance.BeforeGil), Ui.Timestamp(balance.BeforeUtc),
            Ui.Gil(balance.AfterGil), Ui.Timestamp(entry.DirectSale?.SettledUtc ?? entry.TimeUtc),
            Ui.Gil(balance.CandidateDirectGil), Ui.Gil(balance.DirectGil))
        : null;

    private static string PayoutReason(LedgerEntry entry) => L.T(entry.AwaitingDirectSale ? "payout.directPending" : entry.PayoutStatus switch
    {
        RetainerPayoutStatus.NoBaseline => "payout.noBaseline",
        RetainerPayoutStatus.WaitingForListings => "payout.waiting",
        RetainerPayoutStatus.NoMatch => "payout.noMatch",
        RetainerPayoutStatus.Ambiguous => "payout.ambiguous",
        RetainerPayoutStatus.DirectSaleOverlap => "payout.directOverlap",
        _ => "payout.unknown",
    });

    private void PayoutContext(LedgerEntry entry)
    {
        if (entry.Source != EntrySources.Retainer || !SpecialItems.IsRetainerLump(entry.ItemName)) return;
        var openMenu = !ImGui.GetIO().KeyShift && ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right);
        const string menu = "##payout_row";
        ImGui.PushID(entry.Id.ToString());
        if (openMenu) ImGui.OpenPopup(menu);

        var label = L.T("payout.edit");
        var copyLabel = L.T("payout.copyDetails");
        if (ImGui.IsPopupOpen(menu))
        {
            var style = ImGui.GetStyle();
            var width = ImGui.CalcTextSize(label).X + 2 * (style.WindowPadding.X + style.FramePadding.X);
            var height = ImGui.GetFrameHeight();
            if (entry.MatchingDetails != null || entry.BalanceEvidence != null)
            {
                width = Math.Max(width, ImGui.CalcTextSize(copyLabel).X + 2 * (style.WindowPadding.X + style.FramePadding.X));
                height += ImGui.GetTextLineHeightWithSpacing();
            }
            ImGui.SetNextWindowSize(new Vector2(width, height + 2 * style.WindowPadding.Y));
        }
        if (ImGui.BeginPopup(menu, ImGuiWindowFlags.NoScrollbar))
        {
            ImGui.BeginDisabled(entry.PossibleDuplicatePayout || entry.Correction != null);
            if (ImGui.Selectable(label))
            {
                payoutToEdit = entry;
                payoutDrafts.Clear();
                payoutDrafts.Add(new PayoutDraft { Net = entry.TotalGil.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                payoutChanged = false;
                openPayoutEditor = true;
            }
            ImGui.EndDisabled();
            if (entry.PossibleDuplicatePayout && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(PayoutReason(entry));
            if ((entry.MatchingDetails != null || entry.BalanceEvidence != null) && ImGui.Selectable(copyLabel))
            {
                string Listing(RetainerMarketListing l) =>
                    $"slot={l.Slot} item={l.ItemId} ({Items.NameOf(l.ItemId)}) hq={l.IsHq} qty={l.Quantity} unit={l.UnitPrice}";
                var report = $"{entry.Retainer} ({entry.Character}) payout={entry.TotalGil} at={entry.TimeUtc:O}\n" +
                    $"{PayoutReason(entry)}\n{RetainerBalanceDetails(entry)}";
                if (entry.MatchingDetails is { } details)
                    report += $"\nBefore={details.BeforeUtc:O} After={details.AfterUtc:O} Compared gil={details.ComparedGil}\n" +
                        $"Candidates ({details.Candidates.Count}):\n{string.Join("\n", details.Candidates.Select(Listing))}\n" +
                        $"Excluded ({details.Exclusions.Count}):\n" +
                        string.Join("\n", details.Exclusions.Select(e => $"{Listing(e.Listing)} — {e.Reason}"));
                ImGui.SetClipboardText(report);
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    private void DrawPayoutEditor()
    {
        if (payoutToEdit is not { } payout) return;
        var title = L.T("payout.edit") + "###gilbanking_payout_editor";
        if (openPayoutEditor)
        {
            ImGui.OpenPopup(title);
            openPayoutEditor = false;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var viewport = ImGui.GetWindowViewport();
        var size = Vector2.Min(new Vector2(525 * scale, 430 * scale), viewport.WorkSize);
        ImGui.SetNextWindowPos(viewport.WorkPos + (viewport.WorkSize - size) / 2, ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(size, ImGuiCond.Appearing);
        if (!ImGui.BeginPopupModal(title)) return;
        ImGui.TextWrapped(L.F("payout.total", RetainerOf(payout), Ui.Gil(payout.TotalGil)));
        ImGui.TextWrapped(L.T("payout.instructions"));
        ImGui.Spacing();

        decimal total = 0;
        var valid = true;
        var remove = -1;
        if (ImGui.BeginChild("##payout_items", new Vector2(0, Math.Max(80 * scale, ImGui.GetContentRegionAvail().Y - 100 * scale)), true))
        {
            for (var i = 0; i < payoutDrafts.Count; i++)
            {
                var draft = payoutDrafts[i];
                ImGui.PushID(i);
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##item_name", L.T("man.item"), ref draft.Name, 128);
                ImGui.SetNextItemWidth(85 * scale);
                ImGui.InputInt("##qty", ref draft.Quantity, 0);
                ImGui.SameLine();
                ImGui.TextUnformatted(L.T("col.qty"));
                ImGui.SameLine();
                ImGui.Checkbox("HQ", ref draft.IsHq);
                ImGui.SameLine();
                ImGui.SetNextItemWidth(130 * scale);
                ImGui.InputTextWithHint("##net", L.T("retmarket.net"), ref draft.Net, 24, ImGuiInputTextFlags.CharsDecimal);
                ImGui.SameLine();
                ImGui.BeginDisabled(payoutDrafts.Count == 1);
                if (ImGui.SmallButton("X")) remove = i;
                ImGui.EndDisabled();
                ImGui.Separator();
                ImGui.PopID();

                var hasAmount = long.TryParse(draft.Net, out var amount) && amount > 0 && amount <= payout.TotalGil;
                if (hasAmount) total += amount;
                valid &= hasAmount && draft.Quantity > 0 && !string.IsNullOrWhiteSpace(draft.Name) &&
                    !draft.Name.TrimStart().StartsWith('@');
            }
        }
        else valid = false;
        ImGui.EndChild();

        if (remove >= 0) payoutDrafts.RemoveAt(remove);
        var added = ImGui.Button(L.T("payout.add"));
        if (added) payoutDrafts.Add(new PayoutDraft());
        var remaining = (decimal)payout.TotalGil - total;
        ImGui.TextUnformatted(L.F("payout.remaining", remaining.ToString("N0", L.Culture)));
        if (payoutChanged) TextDimWrapped(L.T("payout.changed"));
        ImGui.BeginDisabled(!valid || remaining != 0 || remove >= 0 || added || payoutChanged);
        if (ImGui.Button(L.T("payout.save")))
        {
            var items = payoutDrafts.Where(d => long.TryParse(d.Net, out _)).Select(d =>
            {
                var name = d.Name.Trim();
                return new PayoutItem(Items.IdByName(name), name, d.IsHq, d.Quantity, long.Parse(d.Net));
            }).ToList();
            if (ledger.TryItemizePayout(payout.Id, items))
            {
                payoutToEdit = null;
                ImGui.CloseCurrentPopup();
            }
            else payoutChanged = true;
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(L.T("payout.cancel")))
        {
            payoutToEdit = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static bool BeginRetainerMarketTable(string id, params (string Key, float Width)[] columns)
    {
        if (!ImGui.BeginTable(id, columns.Length, DataTableFlags,
            new Vector2(0, ImGui.GetContentRegionAvail().Y)))
            return false;
        foreach (var (key, width) in columns)
            ImGui.TableSetupColumn(L.T(key), width == 0 ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed,
                width * ImGuiHelpers.GlobalScale);
        return true;
    }

    private static void FilterHeaders(int columns, params (int Column, bool Active, Action DrawPopup)[] filters)
        => FilterHeaders(columns, null, filters);

    private static void FilterHeaders(int columns, ColumnSort? sort, params (int Column, bool Active, Action DrawPopup)[] filters)
    {
        var showVisibility = false;
        var fitColumns = DrawColumnFitOption();
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        for (var column = 0; column < columns; column++)
        {
            if (!ImGui.TableSetColumnIndex(column)) continue;
            ImGui.PushID(column);
            var label = TableHeaderLabel(column);
            var filter = Array.Find(filters, f => f.Column == column);
            if (filter.DrawPopup != null)
                DrawHeaderWithArrow(label, filter.Active, FontAwesomeIcon.CaretDown);
            else if (sort?.Column == column)
                DrawHeaderWithArrow(label, true, sort.Descending ? FontAwesomeIcon.CaretDown : FontAwesomeIcon.CaretUp);
            else
                ImGui.TableHeader(label);

            if (ImGui.GetIO().KeyShift && ImGui.IsMouseReleased(ImGuiMouseButton.Right) && ImGui.IsItemHovered())
                showVisibility = true;

            if (filter.DrawPopup != null)
            {
                if (ImGui.IsItemClicked())
                {
                    ImGui.OpenPopup("##column_filter");
                    ImGui.SetNextWindowPos(new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y), ImGuiCond.Appearing);
                }
                if (ImGui.IsPopupOpen("##column_filter"))
                    ImGui.SetNextWindowSizeConstraints(new Vector2(100 * ImGuiHelpers.GlobalScale, 0),
                        new Vector2(float.MaxValue, 320 * ImGuiHelpers.GlobalScale));
                if (ImGui.BeginPopup("##column_filter"))
                {
                    filter.DrawPopup();
                    ImGui.EndPopup();
                }
            }
            else if (sort != null && label.Length > 0 && !label.StartsWith("##", StringComparison.Ordinal) && ImGui.IsItemClicked())
                sort.Select(column);
            ImGui.PopID();
        }

        DrawColumnVisibility(columns, showVisibility);
        if (fitColumns) FitColumns(filters, sort);
    }

    private static string TableHeaderLabel(int column)
        => (ImGui.TableGetColumnFlags(column) & ImGuiTableColumnFlags.NoHeaderLabel) != 0
            ? ""
            : ImGui.TableGetColumnName(column);

    private static void DrawColumnVisibility(int count, bool open)
    {
        var table = ImGuiP.GetCurrentTable();
        if ((table.Flags & ImGuiTableFlags.Hideable) == 0) return;

        const string popup = "##column_visibility";
        if (open) ImGui.OpenPopup(popup);
        if (!ImGui.IsPopupOpen(popup)) return;

        var columns = new (string Name, ImGuiTableColumnFlags Flags)[count];
        for (var i = 0; i < count; i++)
            columns[i] = (ImGui.TableGetColumnName(i), ImGui.TableGetColumnFlags(i));
        var enabled = columns.Count(c => (c.Flags & ImGuiTableColumnFlags.IsEnabled) != 0);

        if (!ImGui.BeginPopup(popup)) return;
        ImGui.TextUnformatted(L.T("table.columns"));
        ImGui.Separator();
        var changed = -1;
        var visible = false;
        for (var i = 0; i < count; i++)
        {
            var (name, flags) = columns[i];
            if ((flags & ImGuiTableColumnFlags.Disabled) != 0) continue;
            var shown = (flags & ImGuiTableColumnFlags.IsEnabled) != 0;
            var locked = (flags & ImGuiTableColumnFlags.NoHide) != 0 || (shown && enabled == 1);
            ImGui.PushID(i);
            ImGui.BeginDisabled(locked);
            if (ImGui.Checkbox(name.StartsWith("##", StringComparison.Ordinal) ? L.T("table.actions") : name, ref shown))
            {
                changed = i;
                visible = shown;
            }
            ImGui.EndDisabled();
            ImGui.PopID();
        }
        ImGui.EndPopup();
        if (changed >= 0) ImGui.TableSetColumnEnabled(changed, visible);
    }

    private static bool DrawColumnFitOption()
    {
        var table = ImGuiP.GetCurrentTable();
        if ((table.Flags & ImGuiTableFlags.Resizable) == 0 || !table.IsContextPopupOpen)
            return false;

        // The first table row triggers layout, which appends ImGui's sizing and visibility options.
        var popup = ImGuiP.ImHashStr("##ContextMenu", table.ID);
        if (!ImGuiP.BeginPopupEx(popup, ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoTitleBar |
            ImGuiWindowFlags.NoSavedSettings))
            return false;

        var fit = ImGui.MenuItem(L.T("table.fitAll"));
        ImGui.EndPopup();
        return fit;
    }

    private static unsafe void FitColumns((int Column, bool Active, Action DrawPopup)[] filters, ColumnSort? sort)
    {
        var table = ImGuiP.GetCurrentTable();
        for (var i = 0; i < table.ColumnsCount; i++)
        {
            var column = new ImGuiTableColumnPtr(table.Columns.Data + i);
            if ((column.Flags & ImGuiTableColumnFlags.NoResize) != 0 || !column.IsEnabled) continue;

            var header = TableHeaderLabel(i);
            var headerWidth = header.StartsWith("##", StringComparison.Ordinal) ? 0 : ImGui.CalcTextSize(header).X;
            if (sort?.Column == i || filters.Any(f => f.Column == i))
                headerWidth += ImGui.GetFontSize() + ImGui.GetStyle().CellPadding.X;
            var width = Math.Max(column.WidthAuto, headerWidth);
            if ((column.Flags & ImGuiTableColumnFlags.WidthStretch) != 0)
                column.StretchWeight = width;
            else
                column.WidthRequest = width;
        }
        table.IsSettingsDirty = true;
    }

    private static void DrawHeaderWithArrow(string label, bool active, FontAwesomeIcon arrow)
    {
        var textPosition = ImGui.GetCursorScreenPos();
        ImGui.TableHeader("##filter_header");
        var cellEnd = ImGui.GetItemRectMax();
        var size = ImGui.GetFontSize();
        var iconPosition = new Vector2(cellEnd.X - size - ImGui.GetStyle().CellPadding.X, textPosition.Y);
        var color = ImGui.GetColorU32(active ? Ui.Accent : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);
        var drawList = ImGui.GetWindowDrawList();
        if (iconPosition.X > textPosition.X)
        {
            drawList.PushClipRect(textPosition, new Vector2(iconPosition.X, cellEnd.Y), true);
            drawList.AddText(textPosition, color, label);
            drawList.PopClipRect();
        }
        if (iconPosition.X >= textPosition.X)
            drawList.AddText(UiBuilder.IconFont, size, iconPosition, color, arrow.ToIconString());
    }

    private static void MarketCell(string value, Vector4? color = null, string? detail = null)
        => TableCell(value, color, detail, showValueWithDetail: true);

    private static void TableCell(string value, Vector4? color = null, string? detail = null,
        bool showValueWithDetail = false, bool rightAlign = false)
    {
        ImGui.TableNextColumn();
        DrawTableCell(value, color, detail, showValueWithDetail, rightAlign);
    }

    private static void DrawTableCell(string value, Vector4? color = null, string? detail = null,
        bool showValueWithDetail = false, bool rightAlign = false)
    {
        var availableWidth = ImGui.GetContentRegionAvail().X;
        var textWidth = rightAlign ? ImGui.CalcTextSize(value).X : 0;
        if (rightAlign && textWidth < availableWidth)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + availableWidth - textWidth);
        if (color.HasValue) ImGui.PushStyleColor(ImGuiCol.Text, color.Value);
        ImGui.TextUnformatted(value);
        if (color.HasValue) ImGui.PopStyleColor();

        if (!ImGui.IsItemHovered()) return;
        var clipped = (rightAlign ? textWidth : ImGui.CalcTextSize(value).X) > availableWidth;
        if (!string.IsNullOrEmpty(detail))
            ImGui.SetTooltip(detail != value && (clipped || showValueWithDetail) ? $"{value}\n{detail}" : detail);
        else if (clipped)
            ImGui.SetTooltip(value);
    }

    private void DrawHeader()
    {
        var s = ImGuiHelpers.GlobalScale;
        var start = ImGui.GetCursorPosX();
        var available = ImGui.GetContentRegionAvail().X;
        var gap = ImGui.GetStyle().ItemSpacing.X;
        var characterLabel = L.T("header.character");
        var periodLabel = L.T("header.period");
        var periodWidth = 120 * s;
        var periodGroup = ImGui.CalcTextSize(periodLabel).X + gap + periodWidth;
        var characterFixed = ImGui.CalcTextSize(characterLabel).X + gap;
        var wrapFilters = available < characterFixed + 100 * s + periodGroup + 2 * gap;
        var characterWidth = Math.Max(1, available - characterFixed - (wrapFilters ? 0 : periodGroup + gap));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Ui.Dim, characterLabel);
        ImGui.SameLine();
        DrawCharacterPicker(characterWidth);

        if (!wrapFilters) ImGui.SameLine(start + available - periodGroup);
        else ImGui.SetCursorPosX(start + Math.Max(0, available - periodGroup));
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Ui.Dim, periodLabel);
        ImGui.SameLine();
        DrawCalendar(DrawPeriodPicker(periodWidth));
    }

    private void DrawCompactFilters()
    {
        const string popup = "##compact_filters";
        if (compactFilterAnchor is { } anchor)
        {
            compactFilterAnchor = null;
            ImGui.OpenPopup(popup);
            ImGui.SetNextWindowPos(anchor, ImGuiCond.Appearing, new Vector2(1, 0));
        }

        var openCalendar = false;
        if (ImGui.BeginPopup(popup))
        {
            var pickerWidth = 220 * ImGuiHelpers.GlobalScale;
            ImGui.TextUnformatted(L.T("header.character"));
            DrawCharacterPicker(pickerWidth);
            ImGui.TextUnformatted(L.T("header.period"));
            openCalendar = DrawPeriodPicker(pickerWidth);
            if (openCalendar) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        DrawCalendar(openCalendar);
    }

    private void DrawCharacterPicker(float width)
    {
        var items = new List<string> { L.T("all") };
        items.AddRange(charsCache.Get(ledger.Revision.ToString(), ledger.Characters, 5000));
        var character = charFilter ?? items[0];
        var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##gl_char", Ellipsize(character, width - ImGui.GetFrameHeight() - 2 * gap)))
        {
            for (var i = 0; i < items.Count; i++)
                if (ImGui.Selectable(items[i], charFilter == (i == 0 ? null : items[i])))
                    charFilter = i == 0 ? null : items[i];
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(character);
    }

    private bool DrawPeriodPicker(float width)
    {
        var gap = ImGui.GetStyle().ItemSpacing.X;
        ImGui.SetNextItemWidth(width);
        var openCalendar = false;
        if (ImGui.BeginCombo("##gl_range", Ellipsize(PeriodLabel(compact: true), width - ImGui.GetFrameHeight() - 2 * gap)))
        {
            var ranges = Ranges();
            for (var i = 0; i < ranges.Length; i++)
            {
                if (!ImGui.Selectable(ranges[i], displayPeriod.Index == i)) continue;
                if (i == CustomRange) openCalendar = true;
                else displayPeriod = displayPeriod with { Index = i };
            }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(PeriodLabel());
        return openCalendar;
    }

    private static string Ellipsize(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width) return text;
        for (var length = text.Length - 1; length > 0; length--)
        {
            if (char.IsHighSurrogate(text[length - 1])) continue;
            var shortened = text[..length] + "…";
            if (ImGui.CalcTextSize(shortened).X <= width) return shortened;
        }
        return "…";
    }

    private void DrawCalendar(bool open)
    {
        var title = L.T("range.custom") + "###gilbanking_calendar";
        var today = DateTime.Today;
        if (open)
        {
            var dates = displayPeriod.CustomDates ?? (today, today);
            calendarFirst = dates.Item1;
            calendarLast = dates.Item2;
            calendarRange = dates.Item1 != dates.Item2;
            calendarMonth = new DateTime(dates.Item1.Year, dates.Item1.Month, 1);
            ImGui.OpenPopup(title);
        }
        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize)) return;

        if (ImGui.RadioButton(L.T("calendar.single"), !calendarRange))
        {
            calendarRange = false;
            calendarLast = calendarFirst;
        }
        ImGui.SameLine();
        if (ImGui.RadioButton(L.T("calendar.range"), calendarRange)) calendarRange = true;
        TextDimWrapped(L.T(calendarRange ? "calendar.pickRange" : "calendar.pickDay"));

        ImGui.BeginDisabled(calendarMonth.Year == 1 && calendarMonth.Month == 1);
        if (ImGui.ArrowButton("##previous_month", ImGuiDir.Left)) calendarMonth = calendarMonth.AddMonths(-1);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.TextUnformatted(calendarMonth.ToString("Y", L.Culture));
        ImGui.SameLine();
        ImGui.BeginDisabled(calendarMonth >= new DateTime(today.Year, today.Month, 1));
        if (ImGui.ArrowButton("##next_month", ImGuiDir.Right)) calendarMonth = calendarMonth.AddMonths(1);
        ImGui.EndDisabled();

        var firstWeekday = (int)L.Culture.DateTimeFormat.FirstDayOfWeek;
        var offset = ((int)calendarMonth.DayOfWeek - firstWeekday + 7) % 7;
        var count = DateTime.DaysInMonth(calendarMonth.Year, calendarMonth.Month);
        var cellWidth = Math.Max(32 * ImGuiHelpers.GlobalScale, ImGui.GetFrameHeight());
        if (ImGui.BeginTable("##calendar_days", 7, ImGuiTableFlags.SizingFixedSame))
        {
            for (var i = 0; i < 7; i++)
                ImGui.TableSetupColumn(L.Culture.DateTimeFormat.GetAbbreviatedDayName((DayOfWeek)((firstWeekday + i) % 7)),
                    ImGuiTableColumnFlags.WidthFixed, cellWidth);
            ImGui.TableHeadersRow();
            for (var i = 0; i < 42; i++)
            {
                if (!ImGui.TableNextColumn()) continue;
                var dayOfMonth = i - offset + 1;
                if (dayOfMonth < 1 || dayOfMonth > count) continue;
                var day = calendarMonth.AddDays(dayOfMonth - 1);
                var selected = calendarFirst is { } first && day >= first && day <= (calendarLast ?? first);
                ImGui.BeginDisabled(day > today);
                if (ImGui.Selectable(dayOfMonth.ToString(L.Culture) + $"##day_{dayOfMonth}", selected,
                    ImGuiSelectableFlags.DontClosePopups))
                {
                    if (!calendarRange) calendarFirst = calendarLast = day;
                    else if (calendarFirst == null || calendarLast.HasValue)
                    {
                        calendarFirst = day;
                        calendarLast = null;
                    }
                    else if (day < calendarFirst.Value)
                    {
                        calendarLast = calendarFirst;
                        calendarFirst = day;
                    }
                    else calendarLast = day;
                }
                ImGui.EndDisabled();
            }
            ImGui.EndTable();
        }

        ImGui.BeginDisabled(!calendarFirst.HasValue || !calendarLast.HasValue);
        if (ImGui.Button(L.T("paths.apply")) && calendarFirst is { } begin && calendarLast is { } end)
        {
            displayPeriod = new DisplayPeriod(CustomRange, (begin, end));
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button(L.T("payout.cancel"))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    // ---------- Übersicht ----------

    private SummaryCard[] OverviewCards()
    {
        var ch = SelectedChar();
        var range = SelectedPeriod();

        var d = overviewCache.Get(BaseKey(), () =>
        {
            var (g, r) = ledger.LatestWealth(ch);
            var coverage = range.UntilUtc.HasValue ? ledger.GetReconciliation(ch, range) : null;
            return new OverviewData(
                g, r,
                ledger.GetWalletChange(ch, range),
                coverage?.Any(row => row.PartialCoverage || row.Wallet == null) == true,
                ledger.GetTotals(ch, range));
        });

        var totals = d.Totals;
        var period = PeriodLabel();
        var avg = totals.SaleCount > 0 ? totals.Sales / totals.SaleCount : 0;
        return
        [
            new("card.gil", Ui.Gil(d.Gil), Ui.Gold, L.T("filter.currentBalance")),
            new("card.retainer", Ui.Gil(d.Retainer), Ui.Accent, L.T("card.retainerSub")),
            new("card.wealth", Ui.Gil(d.Gil + d.Retainer), Ui.Accent, L.T("filter.currentBalance")),
            new("card.walletChange", d.WalletChange is long change ? Ui.Signed(change) : "–",
                Ui.SignColor(d.WalletChange.GetValueOrDefault()), !range.UntilUtc.HasValue ? period
                    : d.WalletChange == null ? L.T("reconcile.unavailable")
                    : d.PartialWalletHistory ? L.T("reconcile.partial") : period),
            new("card.income", Ui.Gil(totals.Income), Ui.Good, L.F("card.transactionCount", totals.IncomeCount)),
            new("card.expenses", Ui.Gil(totals.Expenses), Ui.Bad, L.F("card.transactionCount", totals.ExpenseCount)),
            new("card.recordedNet", Ui.Signed(totals.Net), Ui.SignColor(totals.Net), period),
            new("card.avg", Ui.Gil(avg), Ui.Accent),
        ];
    }

    private void DrawOverview()
    {
        var cards = OverviewCards();
        Summary(cards[..4]);
        Summary(cards[4..]);

        var ch = SelectedChar();
        var range = SelectedPeriod();
        var charts = overviewChartsCache.Get(BaseKey(), () => new OverviewCharts(
            ledger.GetDaily(ch, range), ledger.GetWealthSeries(ch, range)));

        ImGui.Spacing();
        TextDimWrapped(L.F("chart.daily", PeriodLabel()));
        Ui.DailyActivityChart("##gl_bars", charts.Daily, 150);

        ImGui.Spacing();
        ImGui.TextColored(Ui.Dim, L.T("chart.wealth"));
        Ui.LineChart("##gl_wealth", charts.Wealth, 190, Ui.Gold);
    }

    private void DrawCompactOverview()
    {
        var cards = OverviewCards();
        var slots = compactCards ??= LoadCompactCards(cards);
        var visible = slots.Select(key => cards.First(card => card.Key == key)).ToArray();
        var scale = ImGuiHelpers.GlobalScale;
        var gap = 10 * scale;
        var width = ImGui.GetContentRegionAvail().X;
        var padding = ImGui.GetStyle().WindowPadding;
        var textWidth = MathF.Ceiling(visible.Max(card => Ui.CardTextWidth(L.T(card.Key), card.Value)));
        var minCardWidth = Math.Max(170 * scale, textWidth);
        var columns = Math.Clamp((int)((width + gap) / (minCardWidth + gap)), 1, slots.Length);
        var cardWidth = (width - gap * (columns - 1)) / columns;
        var hint = L.T("overview.replaceHint");

        for (var i = 0; i < visible.Length; i++)
        {
            if (i % columns != 0) ImGui.SameLine(0, gap);
            ImGui.PushID(i);
            var card = visible[i];
            Ui.Card(L.T(card.Key), card.Value, card.Color, cardWidth, card.Color, card.Detail, hint: hint);
            if (ImGui.BeginPopupContextItem("##compactCard", ImGuiPopupFlags.MouseButtonRight))
            {
                ImGui.TextDisabled(L.T("overview.replace"));
                ImGui.Separator();
                foreach (var choice in cards)
                {
                    if (slots.Contains(choice.Key) || !ImGui.MenuItem(L.T(choice.Key))) continue;
                    slots[i] = choice.Key;
                    config.CompactOverviewCards = slots.ToArray();
                    config.Save();
                    break;
                }
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }

        // Apply the measured height next frame so wrapping follows the window width without locking the resize grip.
        var viewport = ImGui.GetWindowViewport();
        compactMinWidth = Math.Max(260, (textWidth + 2 * padding.X) / scale);
        compactHeight = MathF.Ceiling(Math.Min(ImGui.GetCursorPosY() + padding.Y, viewport.WorkSize.Y) / scale);
    }

    private string[] LoadCompactCards(SummaryCard[] cards)
    {
        var saved = config.CompactOverviewCards;
        return saved is { Length: 4 } && saved.Distinct().Count() == saved.Length &&
            saved.All(key => cards.Any(card => card.Key == key)) ? saved.ToArray() : DefaultCompactCards.ToArray();
    }

    // ---------- Retainer ----------

    private void DrawRetainers()
    {
        var s = ImGuiHelpers.GlobalScale;
        var ch = SelectedChar();
        var range = SelectedPeriod();

        var known = ledger.RetainerList(ch);
        var v = retainerCache.Get($"{BaseKey()}|{retainerWorld}|{retainerFilter}", () =>
        {
            // Einnahmen je Retainer im gewählten Zeitraum (aus den erfassten Retainer-Verkäufen).
            var income = new Dictionary<string, (long Sum, DateTime Last)>();
            foreach (var e in ledger.EntriesSnapshot())
            {
                // Consolidation sales are not retainer income; they are counted on the Consolidation tab only.
                if (e.Source != EntrySources.Retainer || e.Kind != EntryKind.Sale || e.IsTransfer || !range.Contains(e.TimeUtc)) continue;
                if (ch != null && e.Character != ch) continue;

                var rn = RetainerOf(e);
                if (rn.Length == 0) continue;
                var k = e.Character + "|" + SpecialItems.Retainer(rn);
                income.TryGetValue(k, out var cur);
                if (!e.PossibleDuplicatePayout)
                    income[k] = (cur.Sum + e.TotalGil, e.TimeUtc > cur.Last ? e.TimeUtc : cur.Last);
            }

            var cards = new List<RetainerEntry>();
            long totalGil = 0, totalIncome = 0;
            foreach (var r in known.Where(r => MatchesRetainer(r.Character, r.Name, retainerWorld, retainerFilter)))
            {
                income.TryGetValue(r.Character + "|" + SpecialItems.Retainer(r.Name), out var inc);
                cards.Add(new RetainerEntry(r.Character, r.Name, r.Gil, inc.Sum, inc.Sum > 0 ? inc.Last : null));
                totalGil += r.Gil;
                totalIncome += inc.Sum;
            }
            return new RetainerView(cards, totalGil, totalIncome);
        });

        Summary(new("card.retainer", Ui.Gil(v.TotalGil), Ui.Gold, L.T("card.retainerSub")),
            new("ret.sumIncome", Ui.Signed(v.TotalIncome), Ui.Good, PeriodLabel()),
            new("tab.retainers", Ui.Gil(v.Cards.Count), Ui.Accent));
        if (ImGui.BeginTable("##retainer_card_header", 3, ImGuiTableFlags.PadOuterX |
            ImGuiTableFlags.SizingStretchSame))
        {
            ImGui.TableSetupColumn(L.T("retmarket.world"), ImGuiTableColumnFlags.WidthStretch, 1);
            ImGui.TableSetupColumn("##gap", ImGuiTableColumnFlags.WidthFixed, 10 * s);
            ImGui.TableSetupColumn(L.T("retmarket.retainer"), ImGuiTableColumnFlags.WidthStretch, 1);
            var choices = known.Select(r => (r.Character, r.Name)).ToList();
            FilterHeaders(3,
                (0, retainerWorld != null, () =>
                {
                    var previous = retainerWorld;
                    WorldPopup(choices, ref retainerWorld);
                    if (retainerWorld != previous && retainerWorld != null && retainerFilter is { } selected &&
                        WorldOf(selected.Character) != retainerWorld) retainerFilter = null;
                }),
                (2, retainerFilter.HasValue, () => RetainerPopup(choices, retainerWorld, ref retainerFilter)));
            ImGui.TableSetBgColor(ImGuiTableBgTarget.CellBg, ImGui.GetColorU32(ImGuiCol.WindowBg), 1);
            ImGui.EndTable();
        }

        ImGui.Spacing();
        if (v.Cards.Count == 0)
        {
            ImGui.TextWrapped(L.T(known.Count == 0 ? "ret.empty" : "filter.empty"));
            return;
        }

        // Kästchen: so viele Spalten wie passen, Breite füllt die Zeile.
        var gap = 10 * s;
        var avail = ImGui.GetContentRegionAvail().X;
        var minW = 270 * s;
        var cols = Math.Max(1, (int)((avail + gap) / (minW + gap)));
        var w = (avail - gap * (cols - 1)) / cols;

        for (var i = 0; i < v.Cards.Count; i++)
        {
            var c = v.Cards[i];
            if (i % cols != 0) ImGui.SameLine(0, gap);

            var incomeLine = c.Income > 0 ? L.F("ret.income", Ui.Gil(c.Income)) : L.T("ret.none");
            var lastLine = c.Last != null ? L.F("ret.last", L.Age(c.Last.Value)) : "";
            Ui.RetainerCard(c.Name, ch == null ? c.Character : "", Ui.Gil(c.Gil),
                incomeLine, c.Income > 0 ? Ui.Good : Ui.Dim, lastLine, w);
        }
    }

    // ---------- Verkäufe ----------

    private void DrawSales()
    {
        var s = ImGuiHelpers.GlobalScale;
        var ch = SelectedChar();
        var range = SelectedPeriod();
        var kindNames = KindNames();

        var all = salesCache.Get(BaseKey(), () => ledger.EntriesSnapshot()
            .Where(e => !e.IsExpenseEntry && range.Contains(e.TimeUtc) && (ch == null || e.Character == ch) &&
                (config.ShowConsolidationRows || !e.IsTransfer))
            .OrderByDescending(e => e.TimeUtc).ToList());
        var matching = all.Where(e => (salesSource == null || e.Source == salesSource) &&
            (Contains(L.ItemName(e.ItemName), search) ||
             (e.ItemName == SpecialItems.MarketPurchaseBatch && Contains(e.Note, search)))).ToList();
        var sold = matching.Where(e => e.Kind == EntryKind.Sale).Sum(e => e.CountedGil);
        var bought = matching.Where(e => e.Kind == EntryKind.Purchase).Sum(e => e.CountedGil + (e.PossibleDuplicatePayout ? e.TotalGil : 0));
        bool MatchesType(LedgerEntry e) => kindFilter == 0 || (int)e.Kind == kindFilter - 1;
        Summary(TypeCard("card.revenue", sold, Ui.Good, EntryKind.Sale, "filter.showSales"),
            TypeCard("card.expenses", bought, Ui.Bad, EntryKind.Purchase, "filter.showPurchases"),
            new("card.profit", Ui.Signed(sold - bought), Ui.SignColor(sold - bought)),
            new("filter.transactions", Ui.Gil(matching.Count(MatchesType)), Ui.Accent));
        var rows = matching.Where(MatchesType).ToList();

        var sources = all.Select(e => e.Source).Distinct().OrderBy(e => L.Source(e)).ToList();
        if (salesSource is { } selectedSource && !sources.Contains(selectedSource))
            sources.Add(selectedSource);
        var sourceIndex = salesSource == null ? 0 : sources.IndexOf(salesSource) + 1;

        if (ImGui.CollapsingHeader(L.T("sales.add") + "###gl_manual"))
        {
            Combo("##gl_mankind", 120 * s, kindNames, ref manKind);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(220 * s);
            ImGui.InputText("##gl_manname", ref manName, 128);
            ImGui.SameLine();
            ImGui.TextColored(Ui.Dim, L.T("man.item"));

            ImGui.SetNextItemWidth(110 * s);
            ImGui.InputInt("##gl_manqty", ref manQty);
            ImGui.SameLine();
            ImGui.TextColored(Ui.Dim, L.T("man.qty"));
            ImGui.SameLine();
            ImGui.SetNextItemWidth(160 * s);
            ImGui.InputInt("##gl_mantotal", ref manTotal, 0, 0);
            ImGui.SameLine();
            ImGui.TextColored(Ui.Dim, L.T("man.total"));

            ImGui.SetNextItemWidth(340 * s);
            ImGui.InputText("##gl_mannote", ref manNote, 200);
            ImGui.SameLine();
            ImGui.TextColored(Ui.Dim, L.T("man.note"));

            var canAdd = manTotal > 0 && !string.IsNullOrWhiteSpace(manName) && tracker.CharacterKey != null;
            if (!canAdd) ImGui.BeginDisabled();
            if (ImGui.Button(L.T("man.addBtn") + "##gl_manadd"))
            {
                ledger.AddEntry(new LedgerEntry
                {
                    Kind = manKind == 0 ? EntryKind.Sale : EntryKind.Purchase,
                    ItemName = manName.Trim(),
                    Quantity = Math.Max(1, manQty),
                    TotalGil = manTotal,
                    Character = tracker.CharacterKey ?? L.T("unknown.char"),
                    Source = EntrySources.Manual,
                    Note = manNote.Trim(),
                });
                manName = "";
                manNote = "";
                manQty = 1;
                manTotal = 0;
            }
            if (!canAdd) ImGui.EndDisabled();
            if (tracker.CharacterKey == null)
            {
                ImGui.SameLine();
                ImGui.TextColored(Ui.Dim, L.T("man.loginOnly"));
            }
        }

        var lumps = rows.Count(e => SpecialItems.IsRetainerLump(e.ItemName));
        if (lumps > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Ui.Gold);
            ImGui.TextWrapped(L.F("sales.unresolved", lumps));
            ImGui.PopStyleColor();
        }

        ImGui.Spacing();

        Guid? toDelete = null;
        if (ImGui.BeginTable("##gl_sales", 9, DataTableFlags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
        {
            ImGui.TableSetupColumn(L.T("col.time"), ImGuiTableColumnFlags.WidthFixed, 125 * s);
            ImGui.TableSetupColumn(L.T("col.type"), ImGuiTableColumnFlags.WidthFixed, 97 * s);
            ImGui.TableSetupColumn(L.T("col.item"), ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(L.T("col.qty"), ImGuiTableColumnFlags.WidthFixed, 55 * s);
            ImGui.TableSetupColumn(L.T("col.each"), ImGuiTableColumnFlags.WidthFixed, 95 * s);
            ImGui.TableSetupColumn(L.T("col.total"), ImGuiTableColumnFlags.WidthFixed, 105 * s);
            ImGui.TableSetupColumn(L.T("col.char"), ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn(L.T("col.source"), ImGuiTableColumnFlags.WidthFixed, 105 * s);
            ImGui.TableSetupColumn(L.T("table.actions"), ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoHeaderLabel, 28 * s);
            FilterHeaders(9, salesSort,
                (1, kindFilter != 0, () => FilterOptions(KindFilters(), ref kindFilter)),
                (2, search.Length != 0, () => FilterSearch("##search", "sales.search", ref search)),
                (7, salesSource != null, () =>
                {
                    FilterOptions([L.T("all"), .. sources.Select(L.Source)], ref sourceIndex);
                    salesSource = sourceIndex == 0 ? null : sources[sourceIndex - 1];
                }));
            if (rows.Count == 0) EmptyTableRow(2);

            var ordered = salesSort.Apply(rows, e => e.TimeUtc, null, null,
                e => e.ItemName == SpecialItems.MarketPurchaseBatch ? null : e.Quantity,
                e => e.ItemName == SpecialItems.MarketPurchaseBatch ? null : e.UnitGil,
                e => e.TotalGil, e => e.Character);
            foreach (var e in ordered.Take(1000))
            {
                ImGui.PushID(e.Id.ToString());
                ImGui.TableNextRow();

                var amountColor = e.Kind == EntryKind.Sale ? Ui.Good : Ui.Bad;
                TableCell(Ui.Timestamp(e.TimeUtc), Ui.Dim);
                TableCell(kindNames[(int)e.Kind], amountColor);
                var itemDetail = PayoutTooltip(e);
                if (!string.IsNullOrEmpty(e.Note))
                    itemDetail = itemDetail == null ? e.Note : $"{e.Note}\n{itemDetail}";
                if (e.IsTransfer)
                    itemDetail = itemDetail == null ? L.T("transfer.rowNote") : $"{L.T("transfer.rowNote")}\n{itemDetail}";
                TableCell(L.ItemName(e.ItemName) + Ui.HqSuffix(e.IsHq), e.IsTransfer ? Ui.Dim : null, itemDetail);
                PayoutContext(e);
                var combined = e.ItemName == SpecialItems.MarketPurchaseBatch;
                TableCell(combined ? "–" : e.Quantity.ToString());
                TableCell(combined ? "–" : Ui.Gil(e.UnitGil));
                var priceDetail = e.ReportedSaleGil is long reported && reported != e.TotalGil
                    ? L.F("sales.reportedPrice", Ui.Gil(reported)) : null;
                if (e.PossibleDuplicatePayout)
                    priceDetail = L.F("payout.excluded", Ui.Gil(e.TotalGil));
                if (e.IsTransfer) priceDetail = L.F("transfer.excluded", Ui.Gil(e.TotalGil));
                TableCell(Ui.Gil(e.TotalGil), e.PossibleDuplicatePayout || e.IsTransfer ? Ui.Dim : amountColor, priceDetail);
                TableCell(e.Character, Ui.Dim);
                TableCell(L.Source(e.Source), Ui.Dim);
                if (ImGui.TableNextColumn()) EntryActions(e, ref toDelete);
                EntryRowContext(e);

                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        if (toDelete != null) ledger.RemoveEntry(toDelete.Value);
    }

    private SummaryCard TypeCard(string key, long total, Vector4 color, EntryKind kind, string hint)
    {
        var filter = (int)kind + 1;
        return FilterCard(key, total, color, kindFilter == filter, hint, () => kindFilter = kindFilter == filter ? 0 : filter);
    }

    private static SummaryCard FilterCard(string key, long total, Vector4 color, bool selected, string hint,
        Action toggle, string? detail = null) =>
        new(key, Ui.Gil(total), color, detail, toggle, selected, L.T(selected ? "filter.clearType" : hint));

    // ---------- Schnäppchen ----------

    private void DrawDeals()
    {
        var s = ImGuiHelpers.GlobalScale;
        var cooldowns = new[] { 30, 60, 120 };

        ImGui.PushStyleColor(ImGuiCol.Text, Ui.Gold);
        ImGui.TextWrapped(L.T("deals.alpha"));
        ImGui.PopStyleColor();
        ImGui.Spacing();

        // Neu laden (mit Wartezeit, damit Universalis nicht belastet wird)
        var can = deals.CanStart;
        var label = deals.Running ? L.T("deals.loading")
            : can ? L.T("deals.reload")
            : L.F("deals.wait", ((int)Math.Ceiling(deals.SecondsUntilAllowed)).ToString());
        ImGui.BeginDisabled(!can);
        if (ImGui.Button(label + "##gl_deals_reload", new Vector2(200 * s, 0)))
        {
            var home = tracker.HomeWorldName();
            if (string.IsNullOrEmpty(home))
            {
                dealsMessage = L.T("deals.noHome");
            }
            else
            {
                dealsMessage = "";
                var own = new List<uint>();
                if (config.DealsUseOwnItems)
                {
                    own = ledger.EntriesSnapshot()
                        .Where(e => e.Kind == EntryKind.Sale && e.ItemId != 0 && !e.IsExpenseEntry && !e.IsTransfer)
                        .GroupBy(e => e.ItemId)
                        .OrderByDescending(g => g.Max(x => x.TimeUtc))
                        .Take(40)
                        .Select(g => g.Key)
                        .ToList();
                }

                var dc = Worlds.DataCenterOf(home);
                deals.Start(new DealRequest
                {
                    Scope = config.DealsScope == 1 ? "Europe" : (dc ?? home),
                    HomeWorld = home,
                    HomeDc = dc,
                    OwnIds = own,
                    Watch = config.Watchlist.ToList(),
                    UseRecent = config.DealsUseRecent,
                    MinProfit = config.DealsMinProfit,
                    MinMargin = config.DealsMinMargin,
                    MinVelocity = config.DealsMinVelocity,
                    CooldownSeconds = config.DealsCooldownSeconds,
                });
            }
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (dealsMessage.Length > 0) ImGui.TextColored(Ui.Bad, dealsMessage);
        else if (deals.StatusKey.Length > 0)
            ImGui.TextColored(deals.StatusKey == "deals.st.error" ? Ui.Bad : Ui.Dim, L.F(deals.StatusKey, deals.StatusArg));
        if (deals.LastScanUtc != null)
        {
            ImGui.SameLine();
            ImGui.TextColored(Ui.Dim, L.F("deals.last", L.Age(deals.LastScanUtc.Value)));
        }

        // Einstellungen
        var scopeIdx = config.DealsScope;
        ImGui.TextColored(Ui.Dim, L.T("deals.scope"));
        ImGui.SameLine();
        if (Combo("##gl_dscope", 220 * s, new List<string> { L.T("deals.scopeDc"), L.T("deals.scopeEu") }, ref scopeIdx))
        {
            config.DealsScope = scopeIdx;
            config.Save();
        }
        ImGui.SameLine(0, 18 * s);
        var cdIdx = Math.Max(0, Array.IndexOf(cooldowns, config.DealsCooldownSeconds));
        ImGui.TextColored(Ui.Dim, L.T("deals.cooldown"));
        ImGui.SameLine();
        if (Combo("##gl_dcd", 110 * s, cooldowns.Select(c => c + " s").ToList(), ref cdIdx))
        {
            config.DealsCooldownSeconds = cooldowns[cdIdx];
            config.Save();
        }

        var minProfit = config.DealsMinProfit;
        ImGui.SetNextItemWidth(240 * s);
        if (ImGui.SliderInt(L.T("deals.minProfit") + "##gl_dmp", ref minProfit, 0, 20000))
        {
            config.DealsMinProfit = minProfit;
            config.Save();
        }
        var minMargin = config.DealsMinMargin;
        ImGui.SetNextItemWidth(240 * s);
        if (ImGui.SliderInt(L.T("deals.minMargin") + "##gl_dmm", ref minMargin, 0, 200))
        {
            config.DealsMinMargin = minMargin;
            config.Save();
        }
        var minVel = config.DealsMinVelocity;
        ImGui.SetNextItemWidth(240 * s);
        if (ImGui.SliderFloat(L.T("deals.minVelocity") + "##gl_dmv", ref minVel, 0f, 10f, "%.1f"))
        {
            config.DealsMinVelocity = minVel;
            config.Save();
        }

        var own2 = config.DealsUseOwnItems;
        if (ImGui.Checkbox(L.T("deals.useOwn"), ref own2)) { config.DealsUseOwnItems = own2; config.Save(); }
        ImGui.SameLine(0, 18 * s);
        var rec = config.DealsUseRecent;
        if (ImGui.Checkbox(L.T("deals.useRecent"), ref rec)) { config.DealsUseRecent = rec; config.Save(); }

        ImGui.TextColored(Ui.Dim, L.T("deals.hint"));
        ImGui.Spacing();

        DrawWatchlist();
        ImGui.Spacing();

        var rows = deals.Rows;
        if (rows.Count == 0)
        {
            ImGui.TextColored(Ui.Dim, L.T("deals.empty"));
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable |
                                      ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp;
        if (ImGui.BeginTable("##gl_deals", 9, flags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
        {
            ImGui.TableSetupColumn(L.T("col.item"), ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(L.T("deals.colWorld"), ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn(L.T("deals.colBuy"), ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn(L.T("deals.colHome"), ImGuiTableColumnFlags.WidthStretch, 1.4f);
            ImGui.TableSetupColumn(L.T("deals.colProfit"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
            ImGui.TableSetupColumn(L.T("deals.colMargin"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(L.T("deals.colVelocity"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(L.T("deals.colAge"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn(L.T("deals.colNote"), ImGuiTableColumnFlags.WidthStretch, 1.3f);
            FilterHeaders(9, dealsSort);

            var ordered = dealsSort.Apply(rows, r => r.Name, r => r.BuyWorld, r => r.BuyPrice, r => r.HomePrice,
                r => r.Profit, r => r.Margin, r => r.Velocity, r => -r.Updated?.Ticks, r => r.Suspicious);
            foreach (var r in ordered)
            {
                ImGui.PushID($"{r.ItemId}:{r.BuyWorld}:{r.Hq}");
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                if (ImGui.Selectable(r.Name + (r.Hq ? " \u2605" : "") + "##row", false, ImGuiSelectableFlags.SpanAllColumns))
                    ImGui.SetClipboardText(r.Name);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("deals.copyTip"));
                ImGui.TableNextColumn();
                ImGui.Text(r.BuyWorld);
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Gold, $"{Ui.Gil(r.BuyPrice)} \u00d7{r.BuyQty}");
                ImGui.TableNextColumn();
                ImGui.Text(Ui.Gil(r.HomePrice) + (r.HomeIsAverage ? " \u00d8" : r.Capped ? " ~" : ""));
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(r.HomeIsAverage ? L.T("deals.homeAvg") : r.Capped ? L.T("deals.homeCapped") : L.T("deals.homeMin"));
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Good, "+" + Ui.Gil(r.Profit));
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Good, r.Margin.ToString("0", L.Culture) + " %");
                ImGui.TableNextColumn();
                ImGui.Text(r.Velocity.ToString("0.#", L.Culture));
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Dim, r.Updated != null ? L.Age(r.Updated.Value) : "–");
                ImGui.TableNextColumn();
                if (r.Suspicious)
                {
                    ImGui.TextColored(Ui.Gold, "\u26a0 " + L.T("deals.check"));
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(string.Join("\n", new[]
                        {
                            r.Unusual ? L.T("deals.flag.unusual") : "",
                            r.Capped ? L.T("deals.flag.capped") : "",
                            r.NoAverage ? L.T("deals.flag.noAvg") : "",
                        }.Where(x => x.Length > 0)));
                }
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
    }

    // ---------- Watchlist ----------

    private void DrawWatchlist()
    {
        var s = ImGuiHelpers.GlobalScale;
        if (!ImGui.CollapsingHeader(L.T("watch.title") + $" ({config.Watchlist.Count})###gl_watch", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        ImGui.TextColored(Ui.Dim, L.T("watch.help"));

        // Item suchen
        ImGui.SetNextItemWidth(260 * s);
        ImGui.InputText(L.T("watch.search") + "##gl_wtext", ref watchText, 80);
        if (watchText != watchSearched)
        {
            watchSearched = watchText;
            watchResults = Items.Search(watchText, 8);
        }
        if (watchText.Trim().Length >= 2 && watchResults.Count == 0)
            ImGui.TextColored(Ui.Dim, L.T("watch.noResults"));
        foreach (var r in watchResults)
        {
            if (ImGui.Selectable(r.Name + "##gl_wres" + r.Id, watchPick == r.Id))
                watchPick = r.Id;
        }

        if (watchPick != 0)
        {
            ImGui.TextColored(Ui.Accent, L.F("watch.pick", Items.NameOf(watchPick)));
            ImGui.SetNextItemWidth(160 * s);
            ImGui.InputInt(L.T("watch.wish") + "##gl_wwish", ref watchWish, 0, 0);
            if (watchWish < 0) watchWish = 0;

            var q = new List<string> { L.T("q.any"), L.T("q.nq"), L.T("q.hq") };
            if (Combo("##gl_wq", 140 * s, q, ref watchQuality)) { }
            ImGui.SameLine();
            if (ImGui.Button(L.T("watch.add") + "##gl_wadd"))
            {
                config.Watchlist.RemoveAll(w => w.ItemId == watchPick && w.Quality == watchQuality);
                config.Watchlist.Add(new WatchItem { ItemId = watchPick, MaxPrice = watchWish, Quality = watchQuality });
                config.Save();
                watchPick = 0;
                watchText = "";
                watchSearched = "";
                watchResults = new();
            }
        }

        // Aktuelle Liste mit Ergebnissen des letzten Durchlaufs
        if (config.Watchlist.Count == 0)
        {
            ImGui.TextColored(Ui.Dim, L.T("watch.empty"));
            return;
        }

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerV |
                                      ImGuiTableFlags.SizingStretchProp;
        var rowsH = Math.Min(config.Watchlist.Count, 6) * 24f * s + 30f * s;
        if (ImGui.BeginTable("##gl_watchtable", 6, flags, new Vector2(0, rowsH)))
        {
            ImGui.TableSetupColumn(L.T("col.item"), ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(L.T("watch.colWish"), ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn(L.T("deals.colBuy"), ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn(L.T("deals.colWorld"), ImGuiTableColumnFlags.WidthStretch, 1.2f);
            ImGui.TableSetupColumn(L.T("deals.colAge"), ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableSetupColumn("##x", ImGuiTableColumnFlags.WidthFixed, 80 * s);
            FilterHeaders(6, watchSort);

            var results = deals.WatchRows;
            WatchItem? remove = null;
            // Treffer (Preis auf/unter Wunschpreis) stehen oben, danach in der Reihenfolge der Eingabe.
            var watched = config.Watchlist.Select((item, index) => (Item: item, Index: index,
                    Result: results.FirstOrDefault(r => r.ItemId == item.ItemId && r.Quality == item.Quality)))
                .OrderByDescending(r => r.Result?.Hit == true);
            var ordered = watchSort.Apply(watched, r => Items.NameOf(r.Item.ItemId),
                r => r.Item.MaxPrice > 0 ? r.Item.MaxPrice : null,
                r => r.Result is { Found: true } found ? found.Price : null,
                r => r.Result is { Found: true } found ? found.World : null,
                r => -r.Result?.Updated?.Ticks);
            foreach (var (w, index, row) in ordered)
            {
                ImGui.PushID(index);
                ImGui.TableNextRow();

                var qLabel = w.Quality == 1 ? " NQ" : w.Quality == 2 ? " HQ" : "";
                ImGui.TableNextColumn();
                ImGui.Text(Items.NameOf(w.ItemId) + qLabel);
                ImGui.TableNextColumn();
                ImGui.Text(w.MaxPrice > 0 ? Ui.Gil(w.MaxPrice) : "–");

                ImGui.TableNextColumn();
                if (row == null) ImGui.TextColored(Ui.Dim, L.T("watch.notScanned"));
                else if (!row.Found) ImGui.TextColored(Ui.Dim, L.T("watch.noListing"));
                else ImGui.TextColored(row.Hit ? Ui.Good : Ui.Gold, $"{Ui.Gil(row.Price)} \u00d7{row.Qty}" + (row.Hq ? " HQ" : ""));

                ImGui.TableNextColumn();
                ImGui.Text(row != null && row.Found ? row.World : "");
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Dim, row?.Updated != null ? L.Age(row.Updated.Value) : "–");
                ImGui.TableNextColumn();
                if (ImGui.SmallButton(L.T("watch.remove") + "##gl_wrm")) remove = w;
                ImGui.PopID();
            }
            ImGui.EndTable();

            if (remove != null)
            {
                config.Watchlist.Remove(remove);
                config.Save();
            }
        }
    }

    // ---------- Ausgaben & Sonstiges ----------

    private void DrawExpenses()
    {
        var s = ImGuiHelpers.GlobalScale;
        var ch = SelectedChar();
        var range = SelectedPeriod();

        var all = expenseCache.Get(BaseKey(), () => ledger.EntriesSnapshot()
            .Where(e => e.IsExpenseEntry && range.Contains(e.TimeUtc) && (ch == null || e.Character == ch))
            .OrderByDescending(e => e.TimeUtc).ToList());
        var matching = all.Where(e => Contains(e.Note, expenseSearch)).ToList();
        var cards = new[] { "exp.cardRepair", "exp.cardTeleport", "exp.cardOut", "exp.cardIn" };
        Summary(cards.Select((key, i) =>
        {
            var filter = i + 1;
            var category = matching.Where(e => ExpenseCategory(e) == filter).ToList();
            return FilterCard(key, category.Sum(e => e.CountedGil), i == 3 ? Ui.Good : Ui.Bad,
                expenseType == filter, "filter.showType", () => expenseType = expenseType == filter ? 0 : filter,
                L.F("exp.count", category.Count(e => !e.PossibleDuplicatePayout)));
        }).ToArray());
        ImGui.TextWrapped(L.T("exp.hint"));
        ImGui.Spacing();

        Guid? toDelete = null;
        if (ImGui.BeginTable("##gl_exp", 6, DataTableFlags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
        {
            ImGui.TableSetupColumn(L.T("col.time"), ImGuiTableColumnFlags.WidthFixed, 125 * s);
            ImGui.TableSetupColumn(L.T("col.type"), ImGuiTableColumnFlags.WidthStretch, 2f);
            ImGui.TableSetupColumn(L.T("col.total"), ImGuiTableColumnFlags.WidthFixed, 115 * s);
            ImGui.TableSetupColumn(L.T("col.details"), ImGuiTableColumnFlags.WidthStretch, 4f);
            ImGui.TableSetupColumn(L.T("col.char"), ImGuiTableColumnFlags.WidthStretch, 1.6f);
            ImGui.TableSetupColumn(L.T("table.actions"), ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoHeaderLabel, 28 * s);
            FilterHeaders(6, expensesSort,
                (1, expenseType != 0, () => FilterOptions([L.T("all"), .. cards.Select(L.T)], ref expenseType)),
                (3, expenseSearch.Length != 0, () => FilterSearch("##search", "filter.details", ref expenseSearch)));
            var rows = matching.Where(e => expenseType == 0 || ExpenseCategory(e) == expenseType).ToList();
            if (rows.Count == 0) EmptyTableRow(3);

            var ordered = expensesSort.Apply(rows, e => e.TimeUtc, null,
                e => e.Kind == EntryKind.Sale ? e.TotalGil : -e.TotalGil, null, e => e.Character);
            foreach (var e in ordered.Take(1000))
            {
                var income = e.Kind == EntryKind.Sale;
                ImGui.PushID(e.Id.ToString());
                ImGui.TableNextRow();

                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Dim, Ui.Timestamp(e.TimeUtc));
                ImGui.TableNextColumn();
                var label = e.Source == EntrySources.Adjustment ? L.Source(e.Source) : e.Source == EntrySources.Other
                    ? L.T(income ? "exp.otherIn" : "exp.otherOut")
                    : L.Source(e.Source == EntrySources.Teleport ? EntrySources.Teleport : EntrySources.Repair);
                ImGui.Text(label);
                ImGui.TableNextColumn();
                var exclusion = e.PossibleDuplicatePayout ? L.F("payout.excluded", Ui.Gil(e.TotalGil)) : null;
                DrawTableCell((income ? "+" : "-") + Ui.Gil(e.TotalGil),
                    exclusion != null ? Ui.Dim : income ? Ui.Good : Ui.Bad, exclusion);
                ImGui.TableNextColumn();
                DrawTableCell(string.IsNullOrEmpty(e.Note) ? "–" : e.Note, Ui.Dim, e.Note);
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Dim, e.Character);
                if (ImGui.TableNextColumn()) EntryActions(e, ref toDelete);
                EntryRowContext(e);
                ImGui.PopID();
            }
            ImGui.EndTable();
        }

        if (toDelete != null) ledger.RemoveEntry(toDelete.Value);
    }

    private void EntryActions(LedgerEntry entry, ref Guid? toDelete)
    {
        const string popup = "##entry_actions";
        ImGui.PushFont(UiBuilder.IconFont);
        var open = ImGui.SmallButton(FontAwesomeIcon.Edit.ToIconString() + "##entry_actions_button");
        ImGui.PopFont();
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("table.actions"));
        if (open) ImGui.OpenPopup(popup);
        if (!ImGui.BeginPopup(popup)) return;

        var io = ImGui.GetIO();
        ImGui.BeginDisabled(!io.KeyShift);
        if (ImGui.MenuItem(L.T("entry.edit"), "Shift")) entryToEdit = entry;
        ImGui.EndDisabled();
        ImGui.BeginDisabled(ledger.ProtectSales || !io.KeyCtrl);
        if (ImGui.MenuItem(L.T("entry.delete"), "Ctrl")) toDelete = entry.Id;
        ImGui.EndDisabled();
        if (ledger.ProtectSales && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(L.T("chars.protected"));
        ImGui.EndPopup();
    }

    private unsafe void EntryRowContext(LedgerEntry entry)
    {
        if (!ImGui.GetIO().KeyShift || !ImGui.IsMouseReleased(ImGuiMouseButton.Right)) return;
        var table = ImGuiP.GetCurrentTable();
        var clip = table.InnerClipRect;
        var style = ImGui.GetStyle();
        var rowBottom = Math.Max(table.RowPosY2,
            ImGui.GetCursorScreenPos().Y - style.ItemSpacing.Y + style.CellPadding.Y);
        var min = new Vector2(clip.Min.X, Math.Max(clip.Min.Y, table.RowPosY1));
        var max = new Vector2(clip.Max.X, Math.Min(clip.Max.Y, rowBottom));
        if (ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(min, max)) entryToEdit = entry;
    }

    private void DrawEntryEditor()
    {
        var title = L.T("entry.edit") + "###ledger_entry_editor";
        if (entryToEdit is { } selected)
        {
            var characters = ledger.Characters();
            characters.Remove(selected.Character);
            characters.Insert(0, selected.Character);
            entryEditor = new EntryEditor(selected) { Characters = characters };
            entryToEdit = null;
            ImGui.OpenPopup(title);
        }

        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (entryEditor is { } editor) DrawEntryFields(editor);
        if (ImGui.Button(L.T("payout.cancel"))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawEntryFields(EntryEditor editor)
    {
        var expected = editor.Expected;
        var width = 235 * ImGuiHelpers.GlobalScale;
        var localFormat = "yyyy-MM-dd HH:mm:ss";
        ImGui.SetNextItemWidth(width);
        ImGui.InputText(L.T("entry.localTime") + "###edit_time", ref editor.Time, 32);
        var time = expected.TimeUtc;
        var validTime = editor.Time == time.ToLocalTime().ToString(localFormat, CultureInfo.InvariantCulture);
        if (!validTime && DateTime.TryParseExact(editor.Time, localFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            && !TimeZoneInfo.Local.IsInvalidTime(local) && !TimeZoneInfo.Local.IsAmbiguousTime(local))
        {
            time = local.ToUniversalTime();
            validTime = time <= DateTime.UtcNow;
        }

        var characters = editor.Characters;
        Combo(L.T("header.character") + "###edit_character", width, characters, ref editor.CharacterIndex);
        var sources = new List<string> { expected.Source };
        foreach (var source in new[] { EntrySources.Chat, EntrySources.Manual, EntrySources.Npc, EntrySources.Market,
                     EntrySources.Retainer, EntrySources.SoldToRetainer, EntrySources.Other, EntrySources.Repair, EntrySources.Teleport })
            if (expected.Source != source) sources.Add(source);
        Combo(L.T("col.source") + "###edit_source", width, sources.Select(L.Source).ToArray(), ref editor.SourceIndex);
        var sourceValue = sources[editor.SourceIndex];
        Combo(L.T("col.type") + "###edit_kind", width, [L.T("kind.sale"), L.T("kind.purchase")], ref editor.Kind);
        var kind = (EntryKind)editor.Kind;
        var specialItem = sourceValue switch
        {
            EntrySources.Other => SpecialItems.Other,
            EntrySources.Repair => SpecialItems.Repair,
            EntrySources.Teleport => SpecialItems.Teleport,
            EntrySources.Adjustment => SpecialItems.Adjustment,
            _ => null,
        };
        if (specialItem == null)
        {
            ImGui.SetNextItemWidth(width);
            ImGui.InputText(L.T("col.item") + "###edit_item", ref editor.Item, Math.Max(256, editor.Item.Length + 1));
            ImGui.Checkbox("HQ###edit_hq", ref editor.Hq);
            ImGui.SetNextItemWidth(width);
            ImGui.InputInt(L.T("col.qty") + "###edit_quantity", ref editor.Quantity);
        }

        ImGui.SetNextItemWidth(width);
        ImGui.InputText(L.T("col.total") + "###edit_total", ref editor.Total, 24, ImGuiInputTextFlags.CharsDecimal);
        ImGui.SetNextItemWidth(width);
        ImGui.InputText(L.T("col.details") + "###edit_note", ref editor.Note, Math.Max(4096, editor.Note.Length + 1));
        var validAmount = long.TryParse(editor.Total, out var total) && (total > 0 || total == expected.TotalGil);
        var item = specialItem == null ? editor.Item.Trim() : sourceValue == expected.Source ? expected.ItemName : specialItem;
        var validItem = (item == expected.ItemName && sourceValue == expected.Source) || specialItem != null ||
            (item.Length > 0 && !item.StartsWith('@'));
        var hq = specialItem == null ? editor.Hq : sourceValue == expected.Source && expected.IsHq;
        var quantity = specialItem == null ? editor.Quantity : sourceValue == expected.Source ? expected.Quantity : 1;
        var valid = validTime && validAmount && validItem && quantity > 0 &&
            (kind == EntryKind.Purchase || sourceValue is not (EntrySources.Repair or EntrySources.Teleport));
        if (validAmount)
        {
            var before = expected.Kind == EntryKind.Sale ? expected.TotalGil : -(decimal)expected.TotalGil;
            var after = kind == EntryKind.Sale ? total : -(decimal)total;
            if (editor.Entry.PossibleDuplicatePayout) TextDimWrapped(L.F("payout.excluded", Ui.Gil(expected.TotalGil)));
            else TextDimWrapped(L.F("entry.netChange", (after - before).ToString("+#,0;-#,0;0", L.Culture)));
        }
        if (!valid) TextDimWrapped(L.T("entry.invalid"));
        if (editor.Stale) TextDimWrapped(L.T("entry.stale"));

        ImGui.BeginDisabled(!valid || editor.Stale);
        if (ImGui.Button(L.T("payout.save")) && valid)
        {
            var itemId = item == expected.ItemName ? expected.ItemId : specialItem == null ? Items.IdByName(item) : 0;
            var draft = new EntryFields(time, characters[editor.CharacterIndex], kind, sourceValue, item, itemId, hq, quantity, total, editor.Note.Trim());
            editor.Stale = !ledger.TryEditEntry(editor.Entry.Id, expected, draft);
            if (!editor.Stale) ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (editor.Entry.Correction == null || editor.Stale) return;
        if (ImGui.Button(L.T("entry.undo")))
        {
            editor.Stale = !ledger.TryEditEntry(editor.Entry.Id, expected, null);
            if (!editor.Stale) ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
    }

    private static int ExpenseCategory(LedgerEntry e) => e.Source switch
    {
        EntrySources.Teleport => 2,
        EntrySources.Other or EntrySources.Adjustment => e.Kind == EntryKind.Sale ? 4 : 3,
        _ => 1,
    };

    // ---------- Items ----------

    private void DrawItems()
    {
        var s = ImGuiHelpers.GlobalScale;
        var ch = SelectedChar();
        var range = SelectedPeriod();

        var stats = itemsCache.Get($"{BaseKey()}|{itemQuality}",
            () => ledger.GetItemStats(ch, range, itemQuality == 0 ? null : itemQuality == 2));
        var matching = stats.Where(it => Contains(L.ItemName(it.Name), itemSearch)).ToList();
        var sold = matching.Sum(it => it.SoldGil);
        var bought = matching.Sum(it => it.BoughtGil);
        bool MatchesType(ItemStat item) => itemType switch
        {
            EntryKind.Sale => item.SaleCount > 0,
            EntryKind.Purchase => item.BoughtQty > 0,
            _ => true,
        };
        Summary(FilterCard("card.revenue", sold, Ui.Good, itemType == EntryKind.Sale, "filter.itemsSold",
                () => itemType = itemType == EntryKind.Sale ? null : EntryKind.Sale),
            FilterCard("card.expenses", bought, Ui.Bad, itemType == EntryKind.Purchase, "filter.itemsBought",
                () => itemType = itemType == EntryKind.Purchase ? null : EntryKind.Purchase),
            new("col.net", Ui.Signed(sold - bought), Ui.SignColor(sold - bought)),
            new("filter.distinctItems", Ui.Gil(matching.Count(MatchesType)), Ui.Accent));
        var rows = matching.Where(MatchesType).ToList();

        if (ImGui.BeginTable("##gl_item_financials", 9, DataTableFlags, new Vector2(0, ImGui.GetContentRegionAvail().Y)))
        {
            ImGui.TableSetupColumn(L.T("col.item"), ImGuiTableColumnFlags.WidthStretch, 3f);
            ImGui.TableSetupColumn(L.T("filter.quality"), ImGuiTableColumnFlags.WidthFixed, 58 * s);
            ImGui.TableSetupColumn(L.T("col.sales"), ImGuiTableColumnFlags.WidthFixed, 48 * s);
            ImGui.TableSetupColumn(L.T("col.qty"), ImGuiTableColumnFlags.WidthFixed, 45 * s);
            ImGui.TableSetupColumn(L.T("col.revenue"), ImGuiTableColumnFlags.WidthFixed, 98 * s);
            ImGui.TableSetupColumn(L.T("col.expenses"), ImGuiTableColumnFlags.WidthFixed, 98 * s);
            ImGui.TableSetupColumn(L.T("col.net"), ImGuiTableColumnFlags.WidthFixed, 98 * s);
            ImGui.TableSetupColumn(L.T("col.avgSale"), ImGuiTableColumnFlags.WidthFixed, 76 * s);
            ImGui.TableSetupColumn(L.T("col.avgBuy"), ImGuiTableColumnFlags.WidthFixed, 76 * s);
            FilterHeaders(9, itemsSort,
                (0, itemSearch.Length != 0, () => FilterSearch("##search", "sales.search", ref itemSearch)),
                (1, itemQuality != 0, () => FilterOptions(QualityFilters(), ref itemQuality)));
            if (rows.Count == 0) EmptyTableRow(0);

            var ordered = itemsSort.Apply(rows, null, null, it => it.SaleCount, it => it.SoldQty,
                it => it.SoldGil, it => it.BoughtGil, it => it.Profit,
                it => it.SoldQty > 0 ? it.AvgSale : null, it => it.BoughtQty > 0 ? it.AvgBuy : null);
            foreach (var it in ordered.Take(1000))
            {
                ImGui.TableNextRow();
                TableCell(L.ItemName(it.Name));
                TableCell(itemQuality == 0 ? "–" : itemQuality == 2 ? "HQ" : "NQ");
                TableCell(it.SaleCount.ToString(), rightAlign: true);
                TableCell(it.SoldQty.ToString(), rightAlign: true);
                TableCell(Ui.Gil(it.SoldGil), it.SoldGil > 0 ? Ui.Good : Ui.Dim, rightAlign: true);
                TableCell(Ui.Gil(it.BoughtGil), it.BoughtGil > 0 ? Ui.Bad : Ui.Dim, rightAlign: true);
                TableCell(Ui.Signed(it.Profit), Ui.SignColor(it.Profit), rightAlign: true);
                TableCell(it.SoldQty > 0 ? Ui.Gil(it.AvgSale) : "–", rightAlign: true);
                TableCell(it.BoughtQty > 0 ? Ui.Gil(it.AvgBuy) : "–", rightAlign: true);
            }
            ImGui.EndTable();
        }
    }

    // ---------- Einstellungen ----------

    private void ApplyPaths()
    {
        var (ok, msg) = ledger.SetPaths(pathData, pathExport);
        pathOk = ok;
        pathInfo = msg;
        if (ok)
        {
            config.DataDirectory = pathData.Trim();
            config.ExportDirectory = pathExport.Trim();
            config.Save();
        }
    }

    private void DrawSettings()
    {
        (string Key, string Label, Action Draw)[] sections =
        [
            ("section.appearance", L.T("section.appearance"), DrawAppearanceSettings),
            ("section.chars", L.T("section.chars"), DrawCharacterSettings),
            ("section.data", L.T("section.data"), DrawDataSettings),
            ("section.detection", L.T("section.detection"), DrawDetectionSettings),
            ("section.language", L.T("section.language"), DrawLanguageSettings),
            ("section.market", L.T("settings.nav.market"), DrawMarketSettings),
            ("section.reconcile", L.T("section.reconcile"), DrawReconcileSettings),
            ("section.tooltip", L.T("settings.nav.tooltip"), DrawTooltipSettings),
            ("section.paths", L.T("settings.nav.storage"), DrawStorageSettings),
            ("section.tracking", L.T("section.tracking"), DrawTrackingSettings),
            ("section.debug", L.T("section.debug"), DrawTroubleshootingSettings),
        ];
        Array.Sort(sections, (a, b) => L.Culture.CompareInfo.Compare(a.Label, b.Label));

        var scale = ImGuiHelpers.GlobalScale;
        var width = Math.Min(sections.Max(section => ImGui.CalcTextSize(section.Label).X) + 32 * scale,
            ImGui.GetContentRegionAvail().X * 0.35f);
        var nextSection = settingsSection;
        if (ImGui.BeginChild("##settings_nav", new Vector2(width, 0), true))
        {
            foreach (var section in sections)
                if (ImGui.Selectable($"{section.Label}###{section.Key}", section.Key == settingsSection))
                    nextSection = section.Key;
        }
        ImGui.EndChild();

        ImGui.SameLine();
        var current = sections.First(section => section.Key == settingsSection);
        if (ImGui.BeginChild($"##settings_{current.Key}", Vector2.Zero, true))
        {
            ImGui.TextColored(Ui.Accent, L.T(current.Key));
            ImGui.Separator();
            ImGui.Spacing();
            current.Draw();
        }
        ImGui.EndChild();
        settingsSection = nextSection;
    }

    private void DrawAppearanceSettings()
    {
        var selected = WindowTheme.Get(config.Theme);
        var theme = selected == WindowTheme.EorzeaDark ? 0 : 1;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(L.T("appearance.theme"));
        ImGui.SameLine();
        if (Combo("##theme", 180 * ImGuiHelpers.GlobalScale,
            [L.T(WindowTheme.EorzeaDark.Label), L.T(WindowTheme.IshgardFrost.Label)], ref theme))
        {
            config.Theme = (theme == 0 ? WindowTheme.EorzeaDark : WindowTheme.IshgardFrost).Id;
            config.Save();
        }
    }

    private void DrawReconcileSettings()
    {
        var key = BaseKey();
        var view = reconcileCache.Get(key, () =>
        {
            var range = SelectedPeriod();
            return new ReconcileView(range, ledger.GetReconciliation(SelectedChar(), range)
                .OrderByDescending(row => row.Difference is long difference ? Math.Abs((decimal)difference) : (decimal?)null).ToList());
        });

        ImGui.TextUnformatted(PeriodLabel());
        if (view.Rows.Count == 0)
        {
            TextDimWrapped(L.T("reconcile.empty"));
            return;
        }

        var measured = view.Rows.Count(row => row.Difference.HasValue);
        var difference = view.Rows.Sum(row => row.Difference.GetValueOrDefault());
        var summary = measured == 0 ? L.T("reconcile.noWalletHistory")
            : difference > 0 ? L.F("reconcile.walletAhead", Ui.Gil(difference))
            : difference < 0 ? L.F("reconcile.ledgerAhead", Ui.Gil(-difference))
            : view.Rows.Any(row => row.Difference is long gap && gap != 0) ? L.T("reconcile.offset")
            : L.T("reconcile.noDifference");
        ImGui.TextWrapped(summary);
        if (measured > 0 && measured < view.Rows.Count)
            TextDimWrapped(L.F("reconcile.measured", measured, view.Rows.Count));
        if (view.Rows.Any(row => row.PartialCoverage))
            TextDimWrapped(L.T("reconcile.partialHelp"));
        ImGui.Spacing();

        var expandedCharacter = reconcileCharacter;
        foreach (var row in view.Rows.Where(row => row.Difference != 0 || row.Character == expandedCharacter))
            DrawReconcileCharacter(key, view.Period, row);

        var matches = view.Rows.Where(row => row.Difference == 0 && row.Character != expandedCharacter).ToList();
        if (matches.Count > 0 && ImGui.CollapsingHeader(
                L.F(matches.Count == 1 ? "reconcile.matchOne" : "reconcile.matchMany", matches.Count) + "###reconcile_matches"))
        {
            foreach (var row in matches)
                DrawReconcileCharacter(key, view.Period, row);
        }
    }

    private void DrawReconcileCharacter(string key, LedgerPeriod range, CharacterReconciliation row)
    {
        ImGui.PushID(row.Character);
        ImGui.TextColored(Ui.Accent, row.Character);
        if (row.Difference is long gap && gap != 0)
            ImGui.TextWrapped(L.F(gap > 0 ? "reconcile.walletAhead" : "reconcile.ledgerAhead", Ui.Gil(Math.Abs(gap))));
        else if (row.Wallet == null)
            TextDimWrapped(L.T("reconcile.noWalletHistory"));
        else
            TextDimWrapped(L.T("reconcile.noDifference"));

        if (row.PartialCoverage) TextDimWrapped(L.T("reconcile.partial"));
        var expanded = reconcileCharacter == row.Character;
        if (ImGui.SmallButton(L.T(expanded ? "reconcile.hideDetails" : "reconcile.viewDetails") + "###reconcile_details"))
        {
            reconcileCharacter = expanded ? null : row.Character;
            expanded = !expanded;
        }

        if (expanded) DrawReconcileDetails(key, range, row);
        ImGui.PopID();
        ImGui.Spacing();
    }

    private void DrawReconcileDetails(string key, LedgerPeriod range, CharacterReconciliation row)
    {
        if (row.Wallet is { } wallet)
        {
            var opening = Ui.Timestamp(wallet.OpeningUtc);
            if (wallet.FromDailyBaseline) opening = L.F("reconcile.dailyBaseline", opening);
            TextDimWrapped(L.F("reconcile.opening", Ui.Gil(wallet.OpeningGil), opening));
            TextDimWrapped(L.F("reconcile.latest", Ui.Gil(wallet.Latest.Gil), Ui.Timestamp(wallet.Latest.TimeUtc)));
            TextDimWrapped(L.F("reconcile.walletChange", Ui.Signed(wallet.Change)));
        }
        TextDimWrapped(L.F("reconcile.recorded", Ui.Gil(row.Totals.Income), Ui.Gil(row.Totals.Expenses), Ui.Signed(row.Totals.Net)));

        TextDimWrapped(L.T("reconcile.dailyHelp"));
        var details = reconcileDetailsCache.Get($"{key}|{row.Character}|{range.FromUtc.Ticks}|{range.UntilUtc?.Ticks}", () => new ReconcileDetails(
            ledger.GetDaily(row.Character, range)
                .Where(day => day.WalletChange.HasValue || day.Income != 0 || day.Expenses != 0).ToList(),
            ledger.EntriesSnapshot().Where(e => e.Source == EntrySources.Adjustment && e.Character == row.Character && range.Contains(e.TimeUtc))
                .OrderByDescending(e => e.TimeUtc).ToList()));
        DrawReconcileDays(details.Days);
        DrawReconcileAdjustments(details.Adjustments);
        DrawAdjustmentEditor(row.Character, range);
    }

    private void DrawReconcileDays(List<(DateTime Day, long Income, long Expenses, long? WalletChange)> daily)
    {
        if (daily.Count == 0)
        {
            TextDimWrapped(L.T("chart.noActivity"));
            return;
        }

        const string popup = "###reconcile_adjustment_editor";
        (DateTime Day, long Difference)? toAdjust = null;
        if (!BeginReconcileDayTable(reconcileDaysSort, daily.Count)) return;
        var days = reconcileDaysSort.Apply(daily, day => day.Day, day => day.WalletChange, day => day.Income,
            day => day.Expenses, day => day.Income - day.Expenses, day => day.WalletChange - (day.Income - day.Expenses));
        foreach (var day in days)
        {
            ImGui.TableNextRow();
            if (ImGui.TableSetColumnIndex(0)) DrawTableCell(Ui.DateLabel(day.Day));
            var net = day.Income - day.Expenses;
            var difference = day.WalletChange - net;
            if (ImGui.TableSetColumnIndex(1)) DrawTableCell(day.WalletChange is long change ? Ui.Signed(change) : "—", rightAlign: true);
            if (ImGui.TableSetColumnIndex(2)) DrawTableCell(Ui.Gil(day.Income), rightAlign: true);
            if (ImGui.TableSetColumnIndex(3)) DrawTableCell(Ui.Gil(day.Expenses), rightAlign: true);
            if (ImGui.TableSetColumnIndex(4)) DrawTableCell(Ui.Signed(net), Ui.SignColor(net), rightAlign: true);
            if (!ImGui.TableSetColumnIndex(5)) continue;
            DrawTableCell(difference is long gap ? Ui.Signed(gap) : "—",
                difference is null or 0 ? Ui.Dim : Ui.Gold, rightAlign: true);
            if (difference is long nonzero && nonzero != 0)
            {
                ImGui.PushID(day.Day.Ticks.ToString());
                if (ImGui.SmallButton(L.T("reconcile.addAdjustment"))) toAdjust = (day.Day, nonzero);
                ImGui.PopID();
            }
        }
        ImGui.EndTable();

        if (toAdjust is { } draft)
        {
            adjustmentDraft = draft;
            adjustmentAmount = Math.Abs(draft.Difference).ToString();
            adjustmentNote = "";
            adjustmentStale = false;
            ImGui.OpenPopup(L.T("reconcile.addAdjustment") + popup);
        }
    }

    private static bool BeginReconcileDayTable(ColumnSort sort, int rows)
    {
        string[] keys = ["reconcile.day", "card.walletChange", "card.income", "card.expenses", "card.recordedNet", "reconcile.difference"];
        var scale = ImGuiHelpers.GlobalScale;
        var style = ImGui.GetStyle();
        var rowHeight = ImGui.GetTextLineHeight() + 2 * style.CellPadding.Y;
        var height = Math.Min(rows, 5) * (rowHeight + ImGui.GetTextLineHeightWithSpacing()) + rowHeight + style.ScrollbarSize;
        if (!ImGui.BeginTable("##reconcile_days", keys.Length, DataTableFlags | ImGuiTableFlags.ScrollX, new Vector2(0, height))) return false;
        foreach (var key in keys)
        {
            var label = L.T(key);
            var minWidth = key == "reconcile.difference" ? ImGui.CalcTextSize(L.T("reconcile.addAdjustment")).X + 12 * scale : 88 * scale;
            var width = Math.Max(minWidth, ImGui.CalcTextSize(label).X + 24 * scale);
            ImGui.TableSetupColumn(label, ImGuiTableColumnFlags.WidthFixed, width);
        }
        FilterHeaders(keys.Length, sort);
        return true;
    }

    private void DrawAdjustmentEditor(string character, LedgerPeriod range)
    {
        var title = L.T("reconcile.addAdjustment") + "###reconcile_adjustment_editor";
        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (adjustmentDraft is { } draft)
        {
            ImGui.TextUnformatted($"{character} · {Ui.DateLabel(draft.Day)}");
            var kind = L.T(draft.Difference > 0 ? "card.income" : "card.expenses");
            ImGui.TextUnformatted(L.F("reconcile.adjustmentPreview", kind, Ui.Signed(draft.Difference)));
            ImGui.SetNextItemWidth(135 * ImGuiHelpers.GlobalScale);
            ImGui.InputText(L.T("reconcile.adjustmentAmount") + "###adjustment_amount", ref adjustmentAmount, 20, ImGuiInputTextFlags.CharsDecimal);
            ImGui.SetNextItemWidth(340 * ImGuiHelpers.GlobalScale);
            ImGui.InputText(L.T("man.note") + "###adjustment_note", ref adjustmentNote, 512);
            TextDimWrapped(L.T("reconcile.adjustmentHelp"));
            if (adjustmentStale) ImGui.TextColored(Ui.Bad, L.T("reconcile.adjustmentStale"));
            var valid = long.TryParse(adjustmentAmount, out var amount) && amount > 0;
            ImGui.BeginDisabled(!valid || adjustmentStale);
            if (ImGui.Button(L.T("payout.save")) && valid)
            {
                adjustmentStale = !ledger.TryAddReconciliationAdjustment(character, draft.Day, range, draft.Difference, amount, adjustmentNote);
                if (!adjustmentStale) ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        if (ImGui.Button(L.T("payout.cancel"))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawReconcileAdjustments(List<LedgerEntry> adjustments)
    {
        if (adjustments.Count == 0) return;
        ImGui.Spacing();
        ImGui.TextUnformatted(L.T("reconcile.adjustments"));
        var title = L.T("reconcile.removeAdjustment") + "###reconcile_adjustment_remove";
        LedgerEntry? toRemove = null;
        foreach (var entry in adjustments)
        {
            var amount = Ui.Signed(entry.Kind == EntryKind.Sale ? entry.TotalGil : -entry.TotalGil);
            ImGui.TextUnformatted($"{Ui.DateLabel(Clock.LocalDay(entry.TimeUtc))} · {amount}");
            EntryItemContext(entry);
            ImGui.SameLine();
            ImGui.PushID(entry.Id.ToString());
            if (ImGui.SmallButton(L.T("reconcile.removeAdjustment"))) toRemove = entry;
            ImGui.PopID();
            if (entry.Note.Length > 0)
            {
                TextDimWrapped(entry.Note);
                EntryItemContext(entry);
            }
        }
        if (toRemove != null)
        {
            adjustmentToRemove = toRemove;
            ImGui.OpenPopup(title);
        }
        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (adjustmentToRemove is { } selected)
        {
            var amount = Ui.Signed(selected.Kind == EntryKind.Sale ? selected.TotalGil : -selected.TotalGil);
            ImGui.TextWrapped(L.F("reconcile.removeConfirm", amount, Ui.DateLabel(Clock.LocalDay(selected.TimeUtc))));
            if (ImGui.Button(L.T("reconcile.removeAdjustment")))
            {
                ledger.TryRemoveReconciliationAdjustment(selected.Id);
                adjustmentToRemove = null;
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
        }
        if (ImGui.Button(L.T("payout.cancel")))
        {
            adjustmentToRemove = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void EntryItemContext(LedgerEntry entry)
    {
        if (ImGui.GetIO().KeyShift && ImGui.IsItemHovered() && ImGui.IsMouseReleased(ImGuiMouseButton.Right))
            entryToEdit = entry;
    }

    private void DrawLanguageSettings()
    {
        var langItems = new[] { L.T("lang.auto"), "English", "Deutsch", "Français" };
        var lang = Math.Clamp(config.Language, 0, 3);
        if (Combo("##gl_lang", Math.Min(320 * ImGuiHelpers.GlobalScale, ImGui.GetContentRegionAvail().X), langItems, ref lang))
        {
            config.Language = lang;
            config.Save();
        }
    }

    private void DrawDetectionSettings()
    {
        var track = config.TrackChatSales;
        if (ImGui.Checkbox(L.T("chk.chat"), ref track))
        {
            config.TrackChatSales = track;
            config.Save();
        }

        TextDimWrapped(L.T("kw.sale"));
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputText("##gl_kwsale", ref kwSale, 256);
        if (ImGui.IsItemDeactivatedAfterEdit()) { config.SaleKeywords = kwSale; config.Save(); }
    }

    private void DrawTrackingSettings()
    {
        var npc = config.TrackNpcShop;
        if (ImGui.Checkbox(L.T("chk.npc"), ref npc))
        {
            config.TrackNpcShop = npc;
            config.Save();
        }
        var repair = config.TrackRepairs;
        if (ImGui.Checkbox(L.T("chk.repair"), ref repair))
        {
            config.TrackRepairs = repair;
            config.Save();
        }
        var market = config.TrackMarketBuys;
        if (ImGui.Checkbox(L.T("chk.market"), ref market))
        {
            config.TrackMarketBuys = market;
            config.Save();
        }
        var other = config.TrackOtherGil;
        if (ImGui.Checkbox(L.T("chk.other"), ref other))
        {
            config.TrackOtherGil = other;
            config.Save();
        }
        var retSales = config.TrackRetainerSales;
        if (ImGui.Checkbox(L.T("chk.retainer"), ref retSales))
        {
            config.TrackRetainerSales = retSales;
            config.Save();
        }
        var interval = config.SnapshotIntervalSeconds;
        SetSettingsSliderWidth("slider.gilInterval");
        if (ImGui.SliderInt(L.T("slider.gilInterval"), ref interval, 5, 300))
        {
            config.SnapshotIntervalSeconds = interval;
            config.Save();
        }
        var thinOn = config.ThinHistory;
        if (ImGui.Checkbox(L.T("chk.thin"), ref thinOn))
        {
            config.ThinHistory = thinOn;
            config.Save();
        }
        var thin = config.ThinAfterDays;
        ImGui.BeginDisabled(!config.ThinHistory);
        SetSettingsSliderWidth("slider.thin");
        if (ImGui.SliderInt(L.T("slider.thin"), ref thin, 7, 365))
        {
            config.ThinAfterDays = thin;
            config.Save();
        }
        ImGui.EndDisabled();
        TextDimWrapped(L.T("thin.help"));
    }

    private void DrawStorageSettings()
    {
        ImGui.TextWrapped(L.T("paths.help"));

        TextDimWrapped(L.T("paths.data"));
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputText("##gl_pdata", ref pathData, 500);

        TextDimWrapped(L.T("paths.export"));
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputText("##gl_pexport", ref pathExport, 500);

        if (ImGui.Button(L.T("paths.apply") + "##gl_papply")) ApplyPaths();
        ImGui.SameLine();
        if (ImGui.Button(L.T("paths.reset") + "##gl_preset"))
        {
            pathData = "";
            pathExport = "";
            ApplyPaths();
        }
        if (pathInfo.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, pathOk ? Ui.Good : Ui.Bad);
            ImGui.TextWrapped(pathInfo);
            ImGui.PopStyleColor();
        }
        TextDimWrapped(L.F("paths.current", ledger.DataDir));
        TextDimWrapped(L.F("paths.exports", ledger.ExportDir));

        var saveMin = config.SaveIntervalMinutes;
        SetSettingsSliderWidth("slider.save");
        if (ImGui.SliderInt(L.T("slider.save"), ref saveMin, 1, 60))
        {
            config.SaveIntervalMinutes = saveMin;
            ledger.SaveIntervalMinutes = saveMin;
            config.Save();
        }
        TextDimWrapped(L.T("save.help"));
    }

    private void DrawMarketSettings()
    {
        ImGui.TextWrapped(L.T("market.help"));

        var pcOn = config.PriceCacheEnabled;
        if (ImGui.Checkbox(L.T("cache.enable") + "##gl_pcon", ref pcOn)) { config.PriceCacheEnabled = pcOn; config.Save(); }
        TextDimWrapped(L.T("cache.help"));
        var pcDays = config.PriceCacheDays;
        SetSettingsSliderWidth("cache.days");
        if (ImGui.SliderInt(L.T("cache.days") + "##gl_pcd", ref pcDays, 1, 90)) { config.PriceCacheDays = pcDays; config.Save(); }
        StorePathRow("gl_pcpath", L.T("cache.path"), ref pathPrice, ref pricePathInfo, ref pricePathOk,
            dir => { var ok = prices.Store.SetDir(dir, out var err); if (ok) { config.PriceCacheDirectory = dir.Trim(); config.Save(); } return (ok, err); });
        TextDimWrapped(L.F("cache.info", prices.Count.ToString(), prices.Store.FilePath));
        if (ImGui.Button(L.T("cache.clear") + "##gl_pcclear")) prices.Clear();

        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.Text, Ui.Gold);
        var lmOn = config.LocalMarketEnabled;
        if (ImGui.Checkbox(L.T("local.enable") + "##gl_lmon", ref lmOn)) { config.LocalMarketEnabled = lmOn; config.Save(); }
        ImGui.PopStyleColor();
        ImGui.TextWrapped(L.T("local.help"));
        ImGui.PushStyleColor(ImGuiCol.Text, Ui.Accent);
        ImGui.TextWrapped(L.T("local.tip"));
        ImGui.PopStyleColor();
        var lmDays = config.LocalMarketDays;
        SetSettingsSliderWidth("local.days");
        if (ImGui.SliderInt(L.T("local.days") + "##gl_lmd", ref lmDays, 1, 90)) { config.LocalMarketDays = lmDays; config.Save(); }
        StorePathRow("gl_lmpath", L.T("local.path"), ref pathLocal, ref localPathInfo, ref localPathOk,
            dir => { var ok = local.Store.SetDir(dir, out var err); if (ok) { config.LocalMarketDirectory = dir.Trim(); config.Save(); } return (ok, err); });
        TextDimWrapped(L.F("local.info", local.Count.ToString(), local.Store.FilePath));
        if (config.LocalMarketEnabled) TextDimWrapped(L.F("local.status", MarketReader.Status));
        if (ImGui.Button(L.T("local.clear") + "##gl_lmclear")) local.Clear();
        if (ImGui.CollapsingHeader(L.T("local.debug") + "###gl_lmdebug"))
        {
            foreach (var line in MarketReader.DebugLines)
                TextDimWrapped(line);
        }
    }

    private void DrawTooltipSettings()
    {
        var s = ImGuiHelpers.GlobalScale;
        var showTip = config.ShowMarketTooltip;
        if (ImGui.Checkbox(L.T("chk.tooltip"), ref showTip))
        {
            config.ShowMarketTooltip = showTip;
            config.Save();
        }
        // Feste Heimatwelt
        var worldNames = Worlds.Names;
        var homeItems = new List<string> { L.T("home.auto") };
        homeItems.AddRange(worldNames.Select(Worlds.Label));
        var homeIdx = string.IsNullOrWhiteSpace(config.HomeWorld) ? 0 : worldNames.FindIndex(w => string.Equals(w, config.HomeWorld, StringComparison.OrdinalIgnoreCase)) + 1;
        TextDimWrapped(L.T("home.label"));
        if (Combo("##gl_home", 300 * s, homeItems, ref homeIdx))
        {
            config.HomeWorld = homeIdx <= 0 ? "" : worldNames[homeIdx - 1];
            config.Save();
        }
        TextDimWrapped(L.T("home.help"));

        var scopeItems = new[] { L.T("scope.world"), L.T("scope.dc"), L.T("scope.eu"), L.T("scope.custom") };
        var scopeMode = Math.Clamp(config.TooltipScopeMode, 0, 3);
        TextDimWrapped(L.T("scope.label"));
        if (Combo("##gl_scope", 260 * s, scopeItems, ref scopeMode))
        {
            config.TooltipScopeMode = scopeMode;
            config.Save();
        }
        if (scopeMode == 3)
        {
            ImGui.SetNextItemWidth(Math.Min(260 * s, ImGui.GetContentRegionAvail().X));
            ImGui.InputText("##gl_scopecustom", ref scopeCustom, 64);
            if (ImGui.IsItemDeactivatedAfterEdit())
            {
                config.TooltipCustomScope = scopeCustom.Trim();
                config.Save();
            }
            TextDimWrapped(L.T("scope.customHelp"));
        }
        ImGui.Spacing();
        TextDimWrapped(L.T("tip.visibleLines"));
        var changed = false;
        bool ShowLine(string label, bool enabled)
        {
            changed |= ImGui.Checkbox(L.T(label), ref enabled);
            return enabled;
        }
        config.TooltipShowHoveredQualityPrice = ShowLine("tip.minHoveredQuality", config.TooltipShowHoveredQualityPrice);
        config.TooltipShowOtherQualityPrice = ShowLine("tip.minOtherQuality", config.TooltipShowOtherQualityPrice);
        config.TooltipShowAverageListed = ShowLine("tip.avgCur", config.TooltipShowAverageListed);
        config.TooltipShowAverageSold = ShowLine("tip.avgSold", config.TooltipShowAverageSold);
        config.TooltipShowVelocity = ShowLine("tip.velocity", config.TooltipShowVelocity);
        config.TooltipShowAge = ShowLine("tip.showAge", config.TooltipShowAge);
        config.TooltipCompareHome = ShowLine("chk.compare", config.TooltipCompareHome);
        config.TooltipShowLocal = ShowLine("tip.own", config.TooltipShowLocal);
        config.TooltipShowOwnAverage = ShowLine("tip.ownAvg", config.TooltipShowOwnAverage);
        if (config.TooltipShowOwnAverage)
        {
            ImGui.Indent();
            var characterScope = config.TooltipOwnAverageCurrentCharacter ? 1 : 0;
            TextDimWrapped(L.T("tip.ownAvgCharacter"));
            if (Combo("##gl_ownAvgCharacter", 260 * s, [L.T("tip.ownAvgAllCharacters"), L.T("tip.ownAvgCurrentCharacter")], ref characterScope))
            {
                config.TooltipOwnAverageCurrentCharacter = characterScope == 1;
                changed = true;
            }
            var periodScope = config.TooltipOwnAverageDisplayedPeriod ? 1 : 0;
            TextDimWrapped(L.T("tip.ownAvgPeriod"));
            if (Combo("##gl_ownAvgPeriod", 260 * s, [L.T("range.all"), L.T("tip.ownAvgDisplayedPeriod")], ref periodScope))
            {
                config.TooltipOwnAverageDisplayedPeriod = periodScope == 1;
                changed = true;
            }
            ImGui.Unindent();
        }
        if (changed) config.Save();
        ImGui.Spacing();
        var hideUntradable = config.TooltipHideUntradable;
        if (ImGui.Checkbox(L.T("chk.hideUntradable"), ref hideUntradable))
        {
            config.TooltipHideUntradable = hideUntradable;
            config.Save();
        }
        var hideKey = config.TooltipHideKey;
        TextDimWrapped(L.T("tip.hideKey"));
        if (Combo("##gl_hidekey", Math.Min(200 * s, ImGui.GetContentRegionAvail().X), new List<string> { L.T("hide.off"), "Alt", L.T("hide.ctrl"), L.T("hide.shift"), L.T("hide.ctrlShift") }, ref hideKey))
        {
            config.TooltipHideKey = hideKey;
            config.Save();
        }
        TextDimWrapped(L.T("tip.hideKeyHelp"));
        var delay = config.TooltipDelayMs;
        SetSettingsSliderWidth("slider.delay");
        if (ImGui.SliderInt(L.T("slider.delay"), ref delay, 0, 1000))
        {
            config.TooltipDelayMs = delay;
            config.Save();
        }
        TextDimWrapped(L.T("tip.help"));
        TextDimWrapped(L.T("debug.gameTip") + " " + ItemTooltip.GameTooltipDebug);
    }

    private static void SetSettingsSliderWidth(string labelKey)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var available = ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(L.T(labelKey)).X - ImGui.GetStyle().ItemInnerSpacing.X;
        ImGui.SetNextItemWidth(Math.Clamp(available, 80 * scale, 260 * scale));
    }

    private void DrawDataSettings()
    {
        if (ImGui.Button(L.T("btn.export") + "##gl_export"))
        {
            try { exportInfo = L.F("export.saved", ledger.ExportCsv(SelectedChar(), config.ShowConsolidationRows)); }
            catch (Exception ex) { exportInfo = L.F("export.failed", ex.Message); }
        }
        if (exportInfo.Length > 0) ImGui.TextWrapped(exportInfo);

        ImGui.Spacing();
        var protect = config.KeepSalesForever;
        if (ImGui.Checkbox(L.T("chk.protect"), ref protect))
        {
            config.KeepSalesForever = protect;
            ledger.ProtectSales = protect;
            config.Save();
        }
        TextDimWrapped(L.T("protect.help"));

        ImGui.Spacing();
        ImGui.BeginDisabled(ledger.ProtectSales);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Lerp(ImGui.GetStyle().Colors[(int)ImGuiCol.Button], Ui.Bad, 0.25f));
        if (ImGui.Button(L.T("btn.deleteAll") + "##gl_delall") && ImGui.GetIO().KeyCtrl) ledger.ClearAll();
        ImGui.PopStyleColor();
        ImGui.EndDisabled();
        if (!ledger.ProtectSales && ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("deleteAll.tip"));
    }

    private void DrawCharacterSettings()
    {
        TextDimWrapped(L.T("chars.help"));
        var known = ledger.Characters();
        var current = tracker.CharacterKey;
        string? removeChar = null;
        foreach (var c in known)
        {
            ImGui.PushID("char_" + c);
            ImGui.Text(c);
            ImGui.SameLine();
            var isCurrent = c == current;
            ImGui.BeginDisabled(isCurrent || ledger.ProtectSales);
            ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Lerp(ImGui.GetStyle().Colors[(int)ImGuiCol.Button], Ui.Bad, 0.25f));
            if (ImGui.SmallButton(L.T("btn.removeChar")) && ImGui.GetIO().KeyCtrl && ImGui.GetIO().KeyShift)
                removeChar = c;
            ImGui.PopStyleColor();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(isCurrent ? L.T("chars.current") : ledger.ProtectSales ? L.T("chars.protected") : L.T("chars.tip"));
            ImGui.PopID();
        }
        if (removeChar != null)
        {
            if (ledger.RemoveCharacter(removeChar))
            {
                if (charFilter == removeChar) charFilter = null;
            }
        }
    }

    private void DrawTroubleshootingSettings()
    {
        var debug = config.DebugChat;
        if (ImGui.Checkbox(L.T("chk.debug"), ref debug))
        {
            config.DebugChat = debug;
            config.Save();
        }
        ImGui.TextWrapped(L.T("debug.help"));
        TextDimWrapped(L.F("chat.status", chat.Status));
        if (config.DebugChat) TextDimWrapped(L.T("debug.gameTip") + " " + ItemTooltip.GameTooltipDebug);

        ImGui.Spacing();
        var capture = tracker.PurchaseCaptureStatus();
        if (capture.Active)
        {
            if (ImGui.Button(L.T("purchaseCapture.stop"))) tracker.StopPurchaseCapture();
        }
        else if (ImGui.Button(L.T("purchaseCapture.start")))
        {
            tracker.StartPurchaseCapture();
        }
        if (!capture.Active)
        {
            if (ImGui.Button(L.T("retmarket.capture"))) tracker.StartPurchaseCapture(retainers: true);
            if (ImGui.Button(L.T("tradeCapture.start"))) tracker.StartPurchaseCapture(trade: true);
        }

        capture = tracker.PurchaseCaptureStatus();
        ImGui.BeginDisabled(capture.Count == 0);
        if (ImGui.Button(L.T(capture.Trade ? "tradeCapture.copy" : "purchaseCapture.copy")))
            ImGui.SetClipboardText(tracker.CopyPurchaseCapture());
        ImGui.EndDisabled();
        TextDimWrapped(L.F(capture.Active ? "purchaseCapture.active" : "purchaseCapture.count", capture.Count));
        TextDimWrapped(L.T("purchaseCapture.help"));
        TextDimWrapped(L.T("retmarket.captureHelp"));
        TextDimWrapped(L.T("tradeCapture.help"));
        var unmatchedPurchases = ledger.UnresolvedPurchases();
        ImGui.BeginDisabled(unmatchedPurchases.Count == 0);
        if (ImGui.Button(L.T("purchaseCapture.unmatched")))
            ImGui.SetClipboardText(string.Join("\n", unmatchedPurchases.Select(e =>
                $"{e.TimeUtc:O} {e.Character} {e.Source} {e.Quantity} × {e.ItemName} (#{e.ItemId})")));
        ImGui.EndDisabled();

        DrawMarketRepair();
        DrawDirectRetainerRepair();
        var overlaps = DirectRetainerEvidence().Take(50).ToList();
        if (overlaps.Count > 0 && ImGui.Button(L.T("payout.copyDirectEvidence")))
            ImGui.SetClipboardText(string.Join("\n", overlaps.Select(e =>
                $"{e.TimeUtc:O} {e.Character} {e.Source} {e.ItemName} {e.TotalGil} gil\n{RetainerBalanceDetails(e)}")));
        if (config.DebugChat)
        {
            foreach (var line in chat.Recent())
                TextDimWrapped(line);

            ImGui.Spacing();
            ImGui.TextColored(Ui.Accent, L.T("debug.gil"));
            foreach (var line in tracker.RecentGilChanges())
                ImGui.TextColored(Ui.Dim, line);
        }
    }

    private List<LedgerEntry> DirectRetainerEvidence()
        => directRetainerEvidenceCache.Get(ledger.Revision.ToString(), () => ledger.EntriesSnapshot()
            .Where(e => e.PayoutStatus == RetainerPayoutStatus.DirectSaleOverlap ||
                e.DirectSale is { SettledUtc: not null, Wallet: false })
            .OrderByDescending(e => e.TimeUtc).ToList());

    private void DrawMarketRepair()
    {
        var title = L.T("marketRepair.preview") + "###market_repair";
        if (ImGui.Button(L.T("marketRepair.preview")))
        {
            marketRepairPreview = ledger.PreviewMarketRepair();
            marketRepairStale = false;
            ImGui.OpenPopup(title);
        }
        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize)) return;

        if (marketRepairPreview.Count == 0)
            TextDimWrapped(L.T("marketRepair.none"));
        else
        {
            TextDimWrapped(L.F("marketRepair.summary", marketRepairPreview.Count, Ui.Gil(marketRepairPreview.Sum(pair => pair.Debit.TotalGil))));
            var scale = ImGuiHelpers.GlobalScale;
            if (ImGui.BeginChild("##market_repair_matches", new Vector2(550 * scale,
                    Math.Min(marketRepairPreview.Count, 8) * ImGui.GetTextLineHeightWithSpacing() + 12 * scale), true))
            {
                foreach (var (debit, log) in marketRepairPreview)
                    ImGui.TextUnformatted($"{Ui.Timestamp(debit.TimeUtc)} · {debit.Character} · {log.Quantity} × {L.ItemName(log.ItemName)}" +
                        $"{Ui.HqSuffix(log.IsHq)} · {Ui.Gil(debit.TotalGil)} gil");
            }
            ImGui.EndChild();
            if (marketRepairStale) TextDimWrapped(L.T("marketRepair.stale"));
            ImGui.BeginDisabled(marketRepairStale);
            if (ImGui.Button(L.T("marketRepair.apply")))
            {
                marketRepairStale = !ledger.TryRepairMarketPurchases(marketRepairPreview);
                if (!marketRepairStale) ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        if (ImGui.Button(L.T("payout.cancel"))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawDirectRetainerRepair()
    {
        var title = L.T("directRepair.preview") + "###direct_retainer_repair";
        if (ImGui.Button(L.T("directRepair.preview")))
        {
            directRetainerRepairPreview = ledger.PreviewDirectRetainerRepair();
            directRetainerRepairStale = false;
            ImGui.OpenPopup(title);
        }
        if (!ImGui.BeginPopupModal(title, ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (directRetainerRepairPreview.Count == 0)
            TextDimWrapped(L.T("directRepair.none"));
        else
        {
            TextDimWrapped(L.F("directRepair.summary", directRetainerRepairPreview.Count,
                Ui.Gil(directRetainerRepairPreview.Sum(pair => pair.Payout.TotalGil))));
            var scale = ImGuiHelpers.GlobalScale;
            if (ImGui.BeginChild("##direct_repair_matches", new Vector2(550 * scale,
                    Math.Min(directRetainerRepairPreview.Count, 8) * ImGui.GetTextLineHeightWithSpacing() + 12 * scale), true))
            {
                foreach (var (payout, sale) in directRetainerRepairPreview)
                    ImGui.TextUnformatted($"{Ui.Timestamp(sale.TimeUtc)} · {sale.Character} · {payout.Retainer} · " +
                        $"{L.ItemName(sale.ItemName)} · {Ui.Gil(sale.TotalGil)} gil");
            }
            ImGui.EndChild();
            if (directRetainerRepairStale) TextDimWrapped(L.T("marketRepair.stale"));
            ImGui.BeginDisabled(directRetainerRepairStale);
            if (ImGui.Button(L.T("marketRepair.apply")))
            {
                directRetainerRepairStale = !ledger.TryRepairDirectRetainerPayouts(directRetainerRepairPreview);
                if (!directRetainerRepairStale) ImGui.CloseCurrentPopup();
            }
            ImGui.EndDisabled();
            ImGui.SameLine();
        }
        if (ImGui.Button(L.T("payout.cancel"))) ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }
}
