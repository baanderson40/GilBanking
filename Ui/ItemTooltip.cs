using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface.Utility;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;

namespace GilBanking.Windows;

public sealed unsafe class ItemTooltip : IDisposable
{
    private const char GilIcon = (char)SeIconChar.Gil;
    private const char HqIcon = (char)SeIconChar.HighQuality;
    private readonly IGameGui gameGui;
    private readonly IObjectTable objectTable;
    private readonly IDataManager data;
    private readonly IFramework framework;
    private readonly IAddonLifecycle lifecycle;
    private readonly IKeyState keys;
    private readonly UniversalisClient market;
    private readonly Ledger ledger;
    private readonly Configuration config;
    private readonly LocalMarket local;
    private readonly Func<string?> currentCharacter;
    private readonly Func<LedgerPeriod> displayedPeriod;
    private readonly GameItemTooltip native;

    private ulong hover;
    private long hoverSince;
    private long nextLookup;
    private (int Revision, uint ItemId)? ownSalesKey;
    private List<LedgerEntry> ownSales = [];
    private Tooltip? current;
    private volatile Tooltip? floating;
    private volatile float displayHeight;
    private bool reportedError;
    private bool nativeFailed;

    private enum Tone { Normal, Good, Warning }
    private sealed record Line(string Text, Tone Tone = Tone.Normal);
    private sealed record Tooltip(ulong Hover, string Name, bool Hq, Line[] Lines, string NativeKey, byte[] Encoded);
    public static string GameTooltipDebug { get; private set; } = "-";

    public ItemTooltip(IGameGui gameGui, IObjectTable objectTable, IDataManager data, IFramework framework,
        IAddonLifecycle lifecycle, IKeyState keys, UniversalisClient market, Ledger ledger, Configuration config,
        LocalMarket local, Func<string?> currentCharacter, Func<LedgerPeriod> displayedPeriod)
    {
        this.gameGui = gameGui;
        this.objectTable = objectTable;
        this.data = data;
        this.framework = framework;
        this.lifecycle = lifecycle;
        this.keys = keys;
        this.market = market;
        this.ledger = ledger;
        this.config = config;
        this.local = local;
        this.currentCharacter = currentCharacter;
        this.displayedPeriod = displayedPeriod;
        native = new GameItemTooltip(lifecycle);
        lifecycle.RegisterListener(AddonEvent.PostRequestedUpdate, GameItemTooltip.AddonName, AfterLayout);
        lifecycle.RegisterListener(AddonEvent.PostRefresh, GameItemTooltip.AddonName, AfterLayout);
        lifecycle.RegisterListener(AddonEvent.PreDraw, GameItemTooltip.AddonName, AfterLayout);
        framework.Update += Update;
    }

    private void Update(IFramework _)
    {
        try
        {
            var item = gameGui.HoveredItem;
            var now = Environment.TickCount64;
            if (item != hover)
            {
                hover = item;
                hoverSince = now;
                nextLookup = now;
                Clear();
            }
            if (hover == 0 || hover >= 2_000_000 || !config.ShowMarketTooltip || HideKeyHeld() ||
                now - hoverSince < config.TooltipDelayMs)
            {
                Clear();
                return;
            }

            if (now >= nextLookup)
            {
                nextLookup = now + 200;
                current = BuildTooltip(item);
            }
            if (current is not { } tooltip)
            {
                Clear();
                return;
            }

            Present((AtkUnitBase*)gameGui.GetAddonByName(GameItemTooltip.AddonName).Address, tooltip);
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private void AfterLayout(AddonEvent _, AddonArgs args)
    {
        try
        {
            if (current is { } tooltip && tooltip.Hover == gameGui.HoveredItem && config.ShowMarketTooltip &&
                !HideKeyHeld())
                Present((AtkUnitBase*)args.Addon.Address, tooltip);
        }
        catch (Exception ex)
        {
            Report(ex);
        }
    }

    private void Present(AtkUnitBase* addon, Tooltip tooltip)
    {
        var inGame = false;
        if (!nativeFailed)
        {
            try
            {
                // Framework and addon callbacks can run before the first ImGui draw.
                var device = Device.Instance();
                var viewportHeight = device != null && device->Height > 0 ? device->Height : displayHeight;
                inGame = native.TryShow(addon, tooltip.NativeKey, tooltip.Encoded, viewportHeight);
            }
            catch (Exception ex)
            {
                nativeFailed = true;
                Plugin.Log.Error(ex, "GilBanking: could not show prices in ItemDetail. Using the floating tooltip.");
            }
        }
        if (!inGame) native.Hide();
        floating = inGame ? null : tooltip;
        GameTooltipDebug = inGame ? "ItemDetail" :
            nativeFailed ? "ImGui fallback — ItemDetail error (see Dalamud log)" :
            $"ImGui fallback — {native.LastFailure}";
    }

    private void Report(Exception ex)
    {
        Clear();
        GameTooltipDebug = "Tooltip update failed (see Dalamud log)";
        if (!reportedError) Plugin.Log.Error(ex, "GilBanking: could not update the item price tooltip.");
        reportedError = true;
    }

    private void Clear()
    {
        native.Hide();
        current = null;
        floating = null;
    }

    private bool HideKeyHeld() => config.TooltipHideKey switch
    {
        1 => keys[VirtualKey.MENU],
        2 => keys[VirtualKey.CONTROL],
        3 => keys[VirtualKey.SHIFT],
        4 => keys[VirtualKey.CONTROL] && keys[VirtualKey.SHIFT],
        _ => false,
    };

    private Tooltip? BuildTooltip(ulong item)
    {
        var hq = item >= 1_000_000;
        var id = (uint)(item - (hq ? 1_000_000UL : item >= 500_000 ? 500_000UL : 0));
        var sheet = data.GetExcelSheet<Item>();
        if (sheet == null || !sheet.TryGetRow(id, out var row)) return null;
        var tradable = row.ItemSearchCategory.RowId != 0 && !row.IsUntradable;
        if (!tradable && config.TooltipHideUntradable) return null;

        List<Line> lines = [];
        if (tradable)
            AddMarketLines(lines, id, row.CanBeHq, hq);
        else
        {
            lines.Add(new Line(L.T("tip.notTradable"), Tone.Warning));
            if (row.PriceLow > 0) lines.Add(new Line(L.F("tip.npc", Ui.Gil(row.PriceLow))));
        }

        if (config.TooltipShowOwnAverage)
        {
            var own = OwnAverage(id);
            if (own.Count > 0) lines.Add(new Line($"{L.T("tip.ownAvg")}: {Gil(own.Price)} ({own.Count}×)"));
        }
        if (lines.Count == 0) return null;

        if (current is { } previous && lines.SequenceEqual(previous.Lines)) return previous;
        var payloads = new List<Payload>();
        foreach (var line in lines)
        {
            if (payloads.Count != 0) payloads.Add(new TextPayload("\n"));
            var color = line.Tone switch { Tone.Good => 506, Tone.Warning => 20, _ => 0 };
            if (color != 0) payloads.Add(new UIForegroundPayload((ushort)color));
            payloads.Add(new TextPayload(line.Text.Replace("\0", "").Replace("\u0002", "").Replace("\u0003", "")));
            if (color != 0) payloads.Add(new UIForegroundPayload(0));
        }
        return new Tooltip(item, row.Name.ToString(), hq, lines.ToArray(),
            string.Join("\n", lines.Select(line => $"{line.Tone}:{line.Text}")), new SeString(payloads).Encode());
    }

    private (long Price, int Count) OwnAverage(uint itemId)
    {
        var currentOnly = config.TooltipOwnAverageCurrentCharacter;
        var character = currentOnly ? currentCharacter() : null;
        if (currentOnly && character == null) return default;
        var period = config.TooltipOwnAverageDisplayedPeriod ? displayedPeriod() : default;

        var salesKey = (ledger.Revision, itemId);
        if (ownSalesKey != salesKey)
        {
            ownSales = ledger.EntriesSnapshot().Where(e => e.Kind == EntryKind.Sale && e.ItemId == itemId &&
                !e.PossibleDuplicatePayout && !e.IsTransfer).ToList();
            ownSalesKey = salesKey;
        }

        // Apply the live filters to cached item sales so rolling periods can age entries out.
        long totalGil = 0;
        long units = 0;
        var count = 0;
        foreach (var sale in ownSales)
        {
            if ((character != null && sale.Character != character) || !period.Contains(sale.TimeUtc)) continue;
            totalGil += sale.TotalGil;
            units += Math.Max(1, sale.Quantity);
            count++;
        }
        return units > 0 ? (totalGil / units, count) : default;
    }

    private void AddMarketLines(List<Line> lines, uint id, bool canHq, bool hq)
    {
        var homeWorld = string.IsNullOrWhiteSpace(config.HomeWorld) ? null : config.HomeWorld.Trim();
        var world = objectTable.LocalPlayer?.HomeWorld.ValueNullable;
        var playerWorld = world?.Name.ToString();
        homeWorld ??= playerWorld;
        var homeDc = Worlds.DataCenterOf(homeWorld) ??
            (string.Equals(homeWorld, playerWorld, StringComparison.OrdinalIgnoreCase)
                ? world?.DataCenter.ValueNullable?.Name.ToString() : null);
        var scope = config.TooltipScopeMode switch
        {
            1 => homeDc ?? homeWorld,
            2 => "Europe",
            3 when !string.IsNullOrWhiteSpace(config.TooltipCustomScope) => config.TooltipCustomScope.Trim(),
            _ => homeWorld,
        };
        var compare = config.TooltipCompareHome && homeWorld != null &&
            !string.Equals(scope, homeWorld, StringComparison.OrdinalIgnoreCase);
        var showMarket = config.TooltipShowHoveredQualityPrice || (canHq && config.TooltipShowOtherQualityPrice) ||
            config.TooltipShowAverageListed || config.TooltipShowAverageSold || config.TooltipShowVelocity ||
            config.TooltipShowAge || compare;
        if (string.IsNullOrEmpty(scope))
        {
            if (showMarket) lines.Add(new Line(L.T("tip.notLoggedIn")));
            return;
        }

        var info = showMarket ? market.Get(id, scope) : null;
        if (showMarket) AddUniversalisLines(lines, info, id, scope, compare ? homeWorld : null, canHq, hq);

        if (config.LocalMarketEnabled && config.TooltipShowLocal && local.Best(id, scope) is { } observation)
        {
            var price = canHq ? (hq ? observation.MinHq : observation.MinNq) : observation.Min;
            var quality = canHq && price > 0 ? (hq ? $" {HqIcon}" : " NQ") : "";
            if (price <= 0) price = observation.Min;
            var newer = info?.LastUpload is not { } uploaded || observation.SeenUtc > uploaded;
            lines.Add(new Line($"{L.T("tip.own")}{quality}: {Gil(price)} ({observation.World})",
                newer ? Tone.Good : Tone.Normal));
            if (config.TooltipShowAge)
                lines.Add(new Line(L.F(newer ? "tip.ownNewer" : "tip.ownOlder", L.Age(observation.SeenUtc))));
        }
    }

    private void AddUniversalisLines(List<Line> lines, MarketInfo? info, uint id, string scope, string? homeWorld,
        bool canHq, bool hq)
    {
        if (info == null) { lines.Add(new Line(L.F("tip.loading", scope))); return; }
        if (!info.Ok)
        {
            var message = info.Error?.StartsWith("HTTP ", StringComparison.Ordinal) == true
                ? L.F("tip.httpError", info.Error) : L.T("tip.unreachable");
            lines.Add(new Line(message, Tone.Warning));
            return;
        }
        if (info.NoData) { lines.Add(new Line(L.F("tip.noData", scope))); return; }

        var headerIndex = lines.Count;
        hq = canHq && hq;
        var hoveredPrice = Cheapest(info, hq);
        if (config.TooltipShowHoveredQualityPrice && hoveredPrice.Price > 0)
            lines.Add(PriceLine(L.T(hq ? "tip.minHq" : "tip.minNq"), hoveredPrice.Price, hoveredPrice.World, scope));
        if (canHq && config.TooltipShowOtherQualityPrice)
        {
            var otherPrice = Cheapest(info, !hq);
            if (otherPrice.Price > 0)
                lines.Add(PriceLine(L.T(hq ? "tip.minNq" : "tip.minHq"), otherPrice.Price, otherPrice.World, scope));
        }
        if (config.TooltipShowAverageListed && info.AvgCurrent > 0)
            lines.Add(PriceLine(L.T("tip.avgCur"), info.AvgCurrent));
        if (config.TooltipShowAverageSold && info.AvgSold > 0)
            lines.Add(PriceLine(L.T("tip.avgSold"), info.AvgSold));
        if (config.TooltipShowVelocity)
        {
            string Rate(double v) => v.ToString(v >= 100 ? "#,0" : "0.##", L.Culture);
            if (canHq && info.NqVelocity + info.HqVelocity > 0)
            {
                // Same order as the prices: the hovered quality first, the other one when it is shown.
                var own = hq ? info.HqVelocity : info.NqVelocity;
                var other = hq ? info.NqVelocity : info.HqVelocity;
                lines.Add(new Line($"{L.T("tip.velocity")} ({(hq ? "HQ" : "NQ")}): {Rate(own)}"));
                if (config.TooltipShowOtherQualityPrice)
                    lines.Add(new Line($"{L.T("tip.velocity")} ({(hq ? "NQ" : "HQ")}): {Rate(other)}"));
            }
            else if (info.SaleVelocity > 0)
                lines.Add(new Line($"{L.T("tip.velocity")}: {Rate(info.SaleVelocity)}"));
        }
        if (config.TooltipShowAge)
        {
            var age = info.LastUpload ?? (info.Stale ? info.DataUtc : (DateTime?)null);
            if (age is { } time)
            {
                var old = info.Stale || (DateTime.UtcNow - time).TotalHours > 24;
                lines.Add(new Line(L.F(old ? "tip.updatedOld" : "tip.updated", L.Age(time)), old ? Tone.Warning : Tone.Normal));
            }
        }
        if (homeWorld != null)
        {
            var home = market.Get(id, homeWorld, lite: true);
            var homePrice = home is { Ok: true, NoData: false } ? Cheapest(home, hq).Price : 0;
            var value = home == null ? L.F("tip.loading", homeWorld) :
                !home.Ok ? L.T("tip.unreachable") : homePrice > 0 ? Gil((long)homePrice) : null;
            if (value != null)
            {
                var label = L.F("tip.homeWorld", homeWorld) + (canHq ? (hq ? $" {HqIcon}" : " NQ") : "");
                if (homePrice > hoveredPrice.Price && hoveredPrice.Price > 0)
                    value += $" (+{Gil((long)(homePrice - hoveredPrice.Price))})";
                lines.Add(new Line($"{label}: {value}"));
            }
        }
        if (lines.Count > headerIndex) lines.Insert(headerIndex, new Line(L.F("tip.board", scope)));
    }

    private static (double Price, string World) Cheapest(MarketInfo info, bool hq) => hq
        ? info.CheapestHqPrice > 0 ? (info.CheapestHqPrice, info.CheapestHqWorld) : (info.MinHq, "")
        : info.CheapestNqPrice > 0 ? (info.CheapestNqPrice, info.CheapestNqWorld) : (info.MinNq, "");

    private static string Gil(long price) => $"{Ui.Gil(price)}{GilIcon}";

    private static Line PriceLine(string label, double value, string world = "", string? scope = null)
    {
        var price = Gil((long)value);
        if (world.Length > 0 && !string.Equals(world, scope, StringComparison.OrdinalIgnoreCase))
            price += $" ({world})";
        return new Line($"{label}: {price}");
    }

    public void Draw()
    {
        displayHeight = ImGui.GetMainViewport().Size.Y;
        var tooltip = floating;
        if (tooltip == null || tooltip.Hover != gameGui.HoveredItem || !config.ShowMarketTooltip || HideKeyHeld()) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + 380 * ImGuiHelpers.GlobalScale);
        ImGui.TextColored(Ui.Accent, "Gil-Banking · " + tooltip.Name + Ui.HqSuffix(tooltip.Hq));
        ImGui.Separator();
        foreach (var line in tooltip.Lines)
        {
            var text = line.Text.Replace($"{GilIcon}", " Gil").Replace($"{HqIcon}", "HQ");
            ImGui.TextColored(line.Tone switch { Tone.Good => Ui.Good, Tone.Warning => Ui.Bad, _ => Ui.Text }, text);
        }
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    public void Dispose()
    {
        framework.Update -= Update;
        lifecycle.UnregisterListener(AfterLayout);
        _ = framework.RunOnFrameworkThread(native.Dispose);
    }
}
