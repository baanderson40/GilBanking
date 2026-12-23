using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace GilBanking.Windows;

/// <summary>
/// Plans and tracks gil moves from alts to a main character through market board listings.
/// Nothing is listed or bought automatically; the view only calculates amounts and links ledger entries.
/// </summary>
internal sealed class ConsolidationView
{
    private const string LinkPopup = "##cons_link";

    private readonly Ledger ledger;
    private readonly Configuration config;
    private readonly RetainerLister lister;
    private readonly MarketPurchaser buyer;
    private readonly ConsolidationRun run;
    private readonly MainInventory inventory;

    private int keepDefaultInput;
    private int minimumInput;
    private int taxInput;
    private int buyerTaxInput;
    private int reserveInput;
    private bool planOverride;
    private int planKeep;

    private string? planAlt;
    private bool openPlan;
    private Vector2 planAnchor;
    private const string PlanPopup = "##cons_plan_popup";
    private string itemText = "";
    private uint itemPick;
    private int itemPickQty = 1;
    private string status = "";

    private Guid linkTransfer;
    private bool linkPurchase;
    private bool openLink;
    private GilTransfer? listConfirm;
    private bool openListConfirm;
    private GilTransfer? buyConfirm;
    private bool openBuyConfirm;
    private bool openStartConfirm;
    private (int Alts, long Total, long Received)? runTotals;

    public ConsolidationView(Ledger ledger, Configuration config, RetainerLister lister, MarketPurchaser buyer,
        ConsolidationRun run, MainInventory inventory)
    {
        this.ledger = ledger;
        this.config = config;
        this.lister = lister;
        this.buyer = buyer;
        this.run = run;
        this.inventory = inventory;
        keepDefaultInput = ClampInt(config.ConsolidationKeepDefault);
        minimumInput = ClampInt(config.ConsolidationMinimum);
        taxInput = config.ConsolidationTaxPercent;
        buyerTaxInput = config.ConsolidationBuyerTaxPercent;
        reserveInput = ClampInt(config.ConsolidationTravelReserve);
        // The keep amount is global now. Older per-alt values that equal it are not overrides.
        foreach (var key in config.ConsolidationKeep.Where(k => k.Value == config.ConsolidationKeepDefault).Select(k => k.Key).ToList())
            config.ConsolidationKeep.Remove(key);    }

    private static int ClampInt(long value) => (int)Math.Clamp(value, 0, int.MaxValue);

    private static string NameOf(string character)
    {
        var separator = character.LastIndexOf('@');
        return separator < 0 ? character : character[..separator];
    }

    private static string WorldOf(string character)
    {
        var separator = character.LastIndexOf('@');
        return separator < 0 ? "" : character[(separator + 1)..];
    }

    private static void TextDim(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Ui.Dim);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    public void Draw()
    {
        // Everything lives in one child, so the tab scrolls vertically and never widens the window.
        var open = ImGui.BeginChild("##cons_tab", Vector2.Zero, false);
        try
        {
            if (open) DrawContent();
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private void DrawContent()
    {
        var s = ImGuiHelpers.GlobalScale;
        var characters = ledger.Characters();
        DrawSetup(characters, s);

        if (string.IsNullOrEmpty(config.ConsolidationMain))
        {
            ImGui.Spacing();
            TextDim(L.T("cons.noMain"));
            return;
        }

        var transfers = ledger.TransfersSnapshot();
        ImGui.Spacing();
        DrawStart(characters, transfers, s);
        DrawAlts(characters, transfers, s);
        DrawPlan(characters, transfers, s);
        ImGui.Spacing();
        DrawTransfers(transfers, s);
    }

    private void DrawSetup(List<string> characters, float s)
    {
        if (!ImGui.CollapsingHeader(L.T("cons.setup") + "###gl_cons_setup", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var items = new List<string> { L.T("cons.mainNone") };
        items.AddRange(characters);
        var index = Math.Max(0, characters.IndexOf(config.ConsolidationMain) + 1);
        TextDim(L.T("cons.main"));
        if (Combo("##cons_main", 300 * s, items, ref index))
        {
            config.ConsolidationMain = index == 0 ? "" : characters[index - 1];
            if (planAlt == config.ConsolidationMain) planAlt = null;
            config.Save();
        }

        ImGui.SetNextItemWidth(160 * s);
        ImGui.InputInt(L.T("cons.keepDefault") + "##cons_keep_default", ref keepDefaultInput, 0, 0);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            keepDefaultInput = Math.Max(0, keepDefaultInput);
            config.ConsolidationKeepDefault = keepDefaultInput;
            config.Save();
        }

        ImGui.SetNextItemWidth(160 * s);
        ImGui.InputInt(L.T("cons.minimum") + "##cons_minimum", ref minimumInput, 0, 0);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            minimumInput = Math.Max(1, minimumInput);
            config.ConsolidationMinimum = minimumInput;
            config.Save();
        }

        ImGui.SetNextItemWidth(160 * s);
        ImGui.InputInt(L.T("cons.tax") + "##cons_tax", ref taxInput, 0, 0);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            taxInput = Math.Clamp(taxInput, 0, Consolidation.MaxTaxPercent);
            config.ConsolidationTaxPercent = taxInput;
            config.Save();
        }
        TextDim(L.T("cons.taxHelp"));

        ImGui.SetNextItemWidth(160 * s);
        ImGui.InputInt(L.T("cons.buyerTax") + "##cons_buyer_tax", ref buyerTaxInput, 0, 0);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            buyerTaxInput = Math.Clamp(buyerTaxInput, 0, Consolidation.MaxTaxPercent);
            config.ConsolidationBuyerTaxPercent = buyerTaxInput;
            config.Save();
        }
        TextDim(L.T("cons.buyerTaxHelp"));

        ImGui.SetNextItemWidth(160 * s);
        ImGui.InputInt(L.T("cons.reserve") + "##cons_reserve", ref reserveInput, 0, 0);
        if (ImGui.IsItemDeactivatedAfterEdit())
        {
            reserveInput = Math.Max(0, reserveInput);
            config.ConsolidationTravelReserve = reserveInput;
            config.Save();
        }
        TextDim(L.T("cons.reserveHelp"));

        var showRows = config.ShowConsolidationRows;
        if (ImGui.Checkbox(L.T("cons.showRows") + "##cons_show_rows", ref showRows))
        {
            config.ShowConsolidationRows = showRows;
            config.Save();
        }
        TextDim(L.T("cons.showRowsHelp"));
    }

    private long Movable(string alt, List<GilTransfer> transfers) =>
        config.ConsolidationDisabled.Contains(alt) ? 0 : Movable(alt, transfers, Consolidation.KeepFor(config, alt));

    // The alt also keeps a small reserve for the teleports of the trip, so it ends at its keep amount.

    private long Movable(string alt, List<GilTransfer> transfers, long keep)
    {
        var gil = ledger.LatestWealth(alt).Gil;
        // Planned moves that are not bought yet still count as gil on the alt.
        var pending = transfers.Where(t => t.From == alt && t.PurchaseEntryId == null).Sum(t => t.BuyerCost);
        return Consolidation.Transferable(gil - pending, keep + Math.Max(0, config.ConsolidationTravelReserve), config.ConsolidationMinimum);
    }

    /// <summary>The whole stack goes into one listing; its unit price is capped at the board's limit.</summary>
    private long PlannedTotal(long movable, int quantity) => Consolidation.UnitFor(movable, quantity, config.ConsolidationBuyerTaxPercent) * Math.Max(1, quantity);

    private static string StartPopupName => L.T("run.title") + "###cons_start_confirm";

    private List<(string Alt, AltPlan Plan, long Movable)> BatchPlans(List<string> characters, List<GilTransfer> transfers) =>
        run.EnabledPlans(characters).Select(p => (p.Alt, p.Plan, Movable: Movable(p.Alt, transfers)))
            .Where(p => p.Movable > 0).ToList();

    private void DrawStart(List<string> characters, List<GilTransfer> transfers, float s)
    {
        var plans = BatchPlans(characters, transfers);
        var tuples = plans.Select(p => new ConsolidationRun.Plan(p.Alt, p.Plan.ItemId, p.Plan.Quantity,
            Consolidation.UnitFor(p.Movable, p.Plan.Quantity, config.ConsolidationBuyerTaxPercent), p.Movable)).ToList();
        var problem = run.Check(tuples);
        var total = plans.Sum(p => PlannedTotal(p.Movable, p.Plan.Quantity));
        var received = plans.Sum(p => Consolidation.AfterTax(PlannedTotal(p.Movable, p.Plan.Quantity), config.ConsolidationTaxPercent));

        // Once Start made the transfers, the alts' movable gil is already spoken for. Keep the figures the pass
        // started with on screen until it finishes.
        if (!run.Busy) runTotals = null;
        var (shownAlts, shownTotal, shownReceived) = run.Busy && runTotals is { } started
            ? started : (plans.Count, total, received);
        TextDim(L.F("run.summary", shownAlts, Ui.Gil(shownTotal), Ui.Gil(shownReceived), Ui.Gil(shownTotal - shownReceived)));
        ImGui.BeginDisabled(problem != null);
        if (ImGui.Button(L.T("run.start") + "##cons_start")) openStartConfirm = true;
        ImGui.EndDisabled();
        if (problem != null && !run.Busy && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(problem);
        if (run.Busy)
        {
            ImGui.SameLine();
            if (ImGui.Button(L.T("buyer.stop") + "##cons_run_stop")) run.Stop();
        }
        // Progress shows only while the pass runs. A failure or stop stays until the next Start.
        if (run.Status.Length > 0 && (run.Busy || !run.StatusOk)) ImGui.TextColored(run.StatusOk ? Ui.Good : Ui.Bad, run.Status);
        foreach (var entry in run.Entries)
        {
            var text = entry.Result.Length > 0 ? entry.Result : entry.Listed ? L.T("cons.listed") : L.T("cons.notListed");
            ImGui.TextColored(entry.Ok ? Ui.Good : entry.Result.Length > 0 ? Ui.Bad : Ui.Dim,
                $"  {NameOf(entry.Alt)} · {L.ItemName(entry.ItemName)} · {text}");
        }
        ImGui.Spacing();

        if (openStartConfirm)
        {
            ImGui.OpenPopup(StartPopupName);
            openStartConfirm = false;
        }
        if (ImGui.BeginPopupModal(StartPopupName, ImGuiWindowFlags.AlwaysAutoResize))
        {
            var altPays = plans.Sum(p => Consolidation.WithBuyerTax(PlannedTotal(p.Movable, p.Plan.Quantity), config.ConsolidationBuyerTaxPercent));
            ImGui.TextUnformatted(L.F(plans.Count == 1 ? "run.confirmOne" : "run.confirm", plans.Count, Ui.Gil(total), Ui.Gil(altPays)));
            ImGui.TextColored(Ui.Dim, L.T("run.confirmNote"));
            if (ImGui.Button(L.T("run.start") + "##cons_start_ok"))
            {
                if (run.Start(plans)) runTotals = (plans.Count, total, received);
                ImGui.CloseCurrentPopup();
            }
            ImGui.SameLine();
            if (ImGui.Button(L.T("payout.cancel") + "##cons_start_cancel")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
    }

    private void DrawAlts(List<string> characters, List<GilTransfer> transfers, float s)
    {
        var alts = characters.Where(c => c != config.ConsolidationMain).ToList();
        if (alts.Count == 0)
        {
            TextDim(L.T("cons.noAlts"));
            return;
        }

        ImGui.TextColored(Ui.Accent, L.F("cons.destination", config.ConsolidationMain));
        // Columns are sized to fit the window's minimum width (760) without sideways scrolling.
        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp;
        if (!ImGui.BeginTable("##cons_alts", 7, flags)) return;
        ImGui.TableSetupColumn(L.T("cons.enabled"), ImGuiTableColumnFlags.WidthFixed, 34 * s);
        ImGui.TableSetupColumn(L.T("cons.alt"), ImGuiTableColumnFlags.WidthStretch, 2.4f);
        ImGui.TableSetupColumn(L.T("cons.gil"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn(L.T("cons.move"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn(L.T("cons.receives"), ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn(L.T("cons.planCol"), ImGuiTableColumnFlags.WidthStretch, 1.5f);
        ImGui.TableSetupColumn("##cons_plan", ImGuiTableColumnFlags.WidthFixed, 52 * s);
        ImGui.TableHeadersRow();

        foreach (var alt in alts)
        {
            ImGui.PushID(alt);
            ImGui.TableNextRow();
            var gil = ledger.LatestWealth(alt).Gil;
            var move = Movable(alt, transfers);

            ImGui.TableNextColumn();
            var enabled = !config.ConsolidationDisabled.Contains(alt);
            if (ImGui.Checkbox("##enabled", ref enabled))
            {
                if (enabled) config.ConsolidationDisabled.Remove(alt);
                else
                {
                    config.ConsolidationDisabled.Add(alt);
                    if (planAlt == alt) planAlt = null;
                }
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("cons.enabledTip"));

            ImGui.TableNextColumn();
            if (enabled) ImGui.TextUnformatted(alt);
            else ImGui.TextColored(Ui.Dim, alt);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(alt);
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(Ui.Gil(gil));

            ImGui.TableNextColumn();
            ImGui.TextColored(move > 0 ? Ui.Good : Ui.Dim, move > 0 ? Ui.Gil(move) : "–");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(move > 0 ? Ui.Gil(Consolidation.AfterTax(move, config.ConsolidationTaxPercent)) : "–");

            ImGui.TableNextColumn();
            if (config.ConsolidationPlans.TryGetValue(alt, out var saved) && saved.ItemId != 0)
            {
                var hasOverride = config.ConsolidationKeep.ContainsKey(alt);
                var text = $"{L.ItemName(saved.ItemName)}{(saved.Quantity > 1 ? $" × {saved.Quantity}" : "")} · " +
                    $"{(move > 0 ? Ui.Gil(PlannedTotal(move, saved.Quantity)) : "–")}{(hasOverride ? " *" : "")}";
                ImGui.TextColored(move > 0 ? Ui.Accent : Ui.Dim, text);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(hasOverride ? L.F("cons.keepOverrideTip", Ui.Gil(Consolidation.KeepFor(config, alt))) : text);
            }
            else TextDim("–");

            ImGui.TableNextColumn();
            if (ImGui.SmallButton(L.T("cons.plan") + "##plan"))
            {
                planAlt = alt;
                var existing = config.ConsolidationPlans.GetValueOrDefault(alt);
                planOverride = config.ConsolidationKeep.ContainsKey(alt);
                planKeep = ClampInt(Consolidation.KeepFor(config, alt));
                status = "";
                itemPick = existing?.ItemId ?? 0;
                itemPickQty = Math.Max(1, existing?.Quantity ?? 1);
                itemText = "";
                openPlan = true;
                planAnchor = new Vector2(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y);
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    private void DrawPlan(List<string> characters, List<GilTransfer> transfers, float s)
    {
        if (planAlt == null) return;
        if (!characters.Contains(planAlt) || planAlt == config.ConsolidationMain || config.ConsolidationDisabled.Contains(planAlt))
        {
            planAlt = null;
            return;
        }

        var width = Math.Min(420 * s, Math.Max(280 * s, ImGui.GetWindowWidth() - 16 * s));
        if (openPlan)
        {
            var left = Math.Min(planAnchor.X, ImGui.GetWindowPos().X + ImGui.GetWindowWidth() - width - 8 * s);
            ImGui.SetNextWindowPos(new Vector2(Math.Max(ImGui.GetWindowPos().X, left), planAnchor.Y), ImGuiCond.Always);
            ImGui.OpenPopup(PlanPopup);
            openPlan = false;
        }
        // The limit follows the game screen, not this window, so all of the content fits.
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, Math.Max(300 * s, viewport.Size.Y * 0.9f)));
        if (!ImGui.BeginPopup(PlanPopup))
        {
            planAlt = null; // closed by Escape or a click outside
            return;
        }

        // Keep the whole popup on screen: move it up when it would run past the bottom.
        var popupPos = ImGui.GetWindowPos();
        var popupSize = ImGui.GetWindowSize();
        var bottom = viewport.Pos.Y + viewport.Size.Y - 8 * s;
        if (popupPos.Y + popupSize.Y > bottom)
            ImGui.SetWindowPos(new Vector2(popupPos.X, Math.Max(viewport.Pos.Y + 8 * s, bottom - popupSize.Y)));

        var alt = planAlt;
        ImGui.TextColored(Ui.Accent, L.F("cons.planTitle", alt));

        ImGui.Checkbox(L.T("cons.keepOverride") + "##cons_override", ref planOverride);
        if (planOverride)
        {
            ImGui.SetNextItemWidth(180 * s);
            ImGui.InputInt(L.T("cons.keep") + "##cons_keep_alt", ref planKeep, 0, 0);
            planKeep = Math.Max(0, planKeep);
        }
        else TextDim(L.F("cons.keepGlobal", Ui.Gil(config.ConsolidationKeepDefault)));
        var move = Movable(alt, transfers, planOverride ? planKeep : config.ConsolidationKeepDefault);
        itemPickQty = Math.Clamp(itemPickQty, 1, Consolidation.MaxListingQuantity);
        var quantity = itemPickQty;
        var unitPrice = Consolidation.UnitFor(move, quantity, config.ConsolidationBuyerTaxPercent);
        var planAmount = unitPrice * quantity;
        if (move <= 0) TextDim(L.T("cons.nothing"));

        // Several alts may share an item, so what matters is how much of it is left for this alt.
        var open = ledger.OpenTransferListings();
        int Left(uint item) => MainInventory.Total(inventory.Stacks, item)
            - open.Where(o => o.Item == item && !o.Listed).Sum(o => o.Quantity)
            - config.ConsolidationPlans.Where(p => p.Key != alt && p.Value.ItemId == item).Sum(p => p.Value.Quantity);
        var maxQuantity = itemPick == 0 ? 1 : Math.Clamp(Left(itemPick), 1, Consolidation.MaxListingQuantity);

        TextDim(L.T("cons.itemSearch"));
        ImGui.SetNextItemWidth(-1);
        var ready = inventory.Character == config.ConsolidationMain && inventory.TimeUtc != null;
        var preview = itemPick != 0 ? Items.NameOf(itemPick) : L.T("cons.itemChoose");
        if (ImGui.BeginCombo("##cons_item_combo", preview))
        {
            // The combo closes itself when an item is picked; the plan popup stays open for Save.
            if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
            ImGui.SetNextItemWidth(-1);
            ImGui.InputTextWithHint("##cons_item", L.T("cons.itemType"), ref itemText, 80);
            if (!ready) TextDim(L.T("cons.noInventory"));
            else
            {
                TextDim(L.F("cons.inventoryAsOf", Ui.Timestamp(inventory.TimeUtc!.Value)));
                var filter = itemText.Trim();
                var shown = MainInventory.Totals(inventory.Stacks).Select(stack => (Stack: stack, Name: Items.NameOf(stack.ItemId)))
                    .Where(x => filter.Length == 0 || x.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList();
                if (shown.Count == 0) TextDim(L.T(inventory.Stacks.Count == 0 ? "cons.inventoryEmpty" : "watch.noResults"));
                foreach (var (stack, name) in shown)
                {
                    var left = Left(stack.ItemId);
                    ImGui.BeginDisabled(left < 1);
                    var label = $"{name} × {stack.Quantity}{(left < stack.Quantity ? $" ({left})" : "")}";
                    if (ImGui.Selectable(label + $"##cons_res{stack.ItemId}", itemPick == stack.ItemId))
                    {
                        itemPick = stack.ItemId;
                        itemPickQty = Math.Clamp(Math.Min(itemPickQty, left), 1, Consolidation.MaxListingQuantity);
                    }
                    ImGui.EndDisabled();
                }
            }
            ImGui.EndCombo();
        }

        if (itemPick != 0)
        {
            ImGui.SetNextItemWidth(160 * s);
            ImGui.InputInt(L.T("cons.quantity") + "##cons_qty", ref itemPickQty, 0, 0);
            itemPickQty = Math.Clamp(itemPickQty, 1, maxQuantity);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.F("cons.quantityTip", maxQuantity));
        }
        quantity = itemPickQty;
        unitPrice = Consolidation.UnitFor(move, quantity, config.ConsolidationBuyerTaxPercent);
        planAmount = unitPrice * quantity;

        var received = Consolidation.AfterTax(planAmount, config.ConsolidationTaxPercent);
        ImGui.Spacing();
        ImGui.TextUnformatted(L.F("cons.where", WorldOf(config.ConsolidationMain), alt));
        ImGui.TextUnformatted(L.F("cons.listingStack", quantity, Ui.Gil(unitPrice), Ui.Gil(planAmount)));
        ImGui.TextUnformatted(L.F("cons.altPays", Ui.Gil(Consolidation.WithBuyerTax(planAmount, config.ConsolidationBuyerTaxPercent))));
        ImGui.TextColored(Ui.Good, L.F("cons.mainReceives", Ui.Gil(received)));
        ImGui.TextColored(Ui.Bad, L.F("cons.taxLost", Ui.Gil(planAmount - received)));
        var altCost = Consolidation.WithBuyerTax(planAmount, config.ConsolidationBuyerTaxPercent);
        if (unitPrice >= Consolidation.MaxUnitPrice && move > altCost) TextDim(L.F("cons.splitNote", Ui.Gil(move - altCost)));
        TextDim(L.T("cons.retainerNote"));

        ImGui.BeginDisabled(itemPick == 0);
        if (ImGui.Button(L.T("cons.savePlan") + "##cons_record"))
        {
            config.ConsolidationPlans[alt] = new AltPlan { ItemId = itemPick, ItemName = Items.NameOf(itemPick), Quantity = Math.Max(1, itemPickQty) };
            if (planOverride) config.ConsolidationKeep[alt] = planKeep;
            else config.ConsolidationKeep.Remove(alt);
            config.Save();
            planAlt = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndDisabled();
        if (config.ConsolidationPlans.ContainsKey(alt))
        {
            ImGui.SameLine();
            if (ImGui.Button(L.T("cons.clearPlan") + "##cons_clear"))
            {
                config.ConsolidationPlans.Remove(alt);
                config.ConsolidationKeep.Remove(alt);
                config.Save();
                planAlt = null;
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button(L.T("payout.cancel") + "##cons_cancel"))
        {
            planAlt = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void DrawTransfers(List<GilTransfer> transfers, float s)
    {
        ImGui.TextColored(Ui.Accent, L.T("cons.transfers"));
        if (status.Length > 0) ImGui.TextColored(Ui.Good, status);
        if (transfers.Count == 0)
        {
            TextDim(L.T("cons.noTransfers"));
            return;
        }

        // These lines duplicate the run's progress, so they only show while a pass is running.
        if (run.Busy && lister.Status.Length > 0) ImGui.TextColored(lister.StatusOk ? Ui.Good : Ui.Bad, lister.Status);
        if (run.Busy && buyer.Status.Length > 0) ImGui.TextColored(buyer.StatusOk ? Ui.Good : Ui.Bad, buyer.Status);
        if (buyer.Busy && ImGui.SmallButton(L.T("buyer.stop") + "##buystop")) buyer.Abort();
        var shopping = transfers.Where(t => t.ListedUtc == null && !t.Complete && t.SaleEntryId == null).ToList();
        if (shopping.Count > 0)
        {
            ImGui.TextColored(Ui.Gold, L.T("cons.shopping"));
            foreach (var t in shopping)
                ImGui.TextUnformatted($"  {t.Quantity} × {L.ItemName(t.ItemName)} · {Ui.Gil(t.Total)}");
            TextDim(L.T("cons.shoppingHelp"));
        }

        var done = transfers.Where(t => t.Complete).ToList();
        TextDim(L.F("cons.summary", done.Count, Ui.Gil(done.Sum(t => t.Total)), Ui.Gil(done.Sum(t => t.Total - t.Received))));

        const ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV |
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollX;
        var rowHeight = 4 * ImGui.GetFrameHeightWithSpacing() + 2 * s;
        var height = (Math.Min(transfers.Count, 6) * rowHeight) + ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ScrollbarSize;
        if (ImGui.BeginTable("##cons_transfers", 4, flags, new Vector2(0, height)))
        {
            ImGui.TableSetupColumn(L.T("col.time"), ImGuiTableColumnFlags.WidthFixed, 100 * s);
            ImGui.TableSetupColumn(L.T("cons.route"), ImGuiTableColumnFlags.WidthStretch, 2.4f);
            ImGui.TableSetupColumn(L.T("cons.status"), ImGuiTableColumnFlags.WidthStretch, 1.5f);
            ImGui.TableSetupColumn("##cons_actions", ImGuiTableColumnFlags.WidthFixed, 112 * s);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();

            Guid? undo = null;
            foreach (var transfer in transfers)
            {
                ImGui.PushID(transfer.Id.ToString());
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextColored(Ui.Dim, Ui.Timestamp(transfer.CreatedUtc));
                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{NameOf(transfer.From)} → {NameOf(transfer.To)}");
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{transfer.From} → {transfer.To}");
                ImGui.TextUnformatted($"{L.ItemName(transfer.ItemName)} · {Ui.Gil(transfer.Total)}");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(L.F("cons.receivesTip", Ui.Gil(transfer.Received), transfer.TaxPercent));

                ImGui.TableNextColumn();
                if (transfer.Complete) ImGui.TextColored(Ui.Good, L.T("cons.complete"));
                else
                {
                    ImGui.TextColored(transfer.ListedUtc != null ? Ui.Good : Ui.Dim,
                        L.T(transfer.ListedUtc != null ? "cons.listed" : "cons.notListed"));
                    ImGui.TextColored(transfer.PurchaseEntryId != null ? Ui.Good : Ui.Dim,
                        L.T(transfer.PurchaseEntryId != null ? "cons.altBought" : "cons.waitPurchase"));
                    ImGui.TextColored(transfer.SaleEntryId != null ? Ui.Good : Ui.Dim,
                        L.T(transfer.SaleEntryId != null ? "cons.mainSold" : "cons.waitSale"));
                }

                ImGui.TableNextColumn();
                if (transfer.ListedUtc == null && transfer.SaleEntryId == null)
                {
                    var problem = lister.Check(transfer);
                    ImGui.BeginDisabled(problem != null);
                    if (ImGui.SmallButton(L.T("cons.listNow") + "##list"))
                    {
                        listConfirm = transfer;
                        openListConfirm = true;
                    }
                    ImGui.EndDisabled();
                    if (problem != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(problem);
                }
                if (transfer.ListedUtc != null && transfer.PurchaseEntryId == null)
                {
                    var problem = buyer.Check(transfer);
                    ImGui.BeginDisabled(problem != null);
                    if (ImGui.SmallButton(L.T("cons.buyNow") + "##buy"))
                    {
                        buyConfirm = transfer;
                        openBuyConfirm = true;
                    }
                    ImGui.EndDisabled();
                    if (problem != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(problem);
                }
                if (transfer.PurchaseEntryId == null && ImGui.SmallButton(L.T("cons.linkPurchase") + "##lp"))
                    BeginLink(transfer.Id, true);
                if (transfer.SaleEntryId == null && ImGui.SmallButton(L.T("cons.linkSale") + "##ls"))
                    BeginLink(transfer.Id, false);
                if (ImGui.SmallButton(L.T("cons.undo") + "##undo")) undo = transfer.Id;
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(L.T("cons.undoTip"));
                ImGui.PopID();
            }
            ImGui.EndTable();
            if (undo != null) ledger.RemoveTransfer(undo.Value);
        }

        if (openLink)
        {
            ImGui.OpenPopup(LinkPopup);
            openLink = false;
        }
        DrawLinkPopup();
        if (openListConfirm)
        {
            ImGui.OpenPopup(ListPopupName);
            openListConfirm = false;
        }
        DrawListConfirm();
        if (openBuyConfirm)
        {
            ImGui.OpenPopup(BuyPopupName);
            openBuyConfirm = false;
        }
        DrawBuyConfirm();
    }

    private static string BuyPopupName => L.T("cons.buyTitle") + "###cons_buy_confirm";

    private void DrawBuyConfirm()
    {
        if (!ImGui.BeginPopupModal(BuyPopupName, ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (buyConfirm is not { } transfer)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.TextUnformatted(L.F("cons.buyConfirm", L.ItemName(transfer.ItemName), Ui.Gil(transfer.UnitPrice),
            WorldOf(transfer.To)));
        ImGui.TextColored(Ui.Dim, L.T("cons.buyConfirmNote"));
        if (ImGui.Button(L.T("cons.buyNow") + "##buy_ok"))
        {
            buyer.Start(transfer);
            buyConfirm = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button(L.T("payout.cancel") + "##buy_cancel"))
        {
            buyConfirm = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static string ListPopupName => L.T("cons.listTitle") + "###cons_list_confirm";

    private void DrawListConfirm()
    {
        if (!ImGui.BeginPopupModal(ListPopupName, ImGuiWindowFlags.AlwaysAutoResize)) return;
        if (listConfirm is not { } transfer)
        {
            ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
            return;
        }

        ImGui.TextUnformatted(L.F("cons.listConfirm", transfer.Quantity, L.ItemName(transfer.ItemName), Ui.Gil(transfer.UnitPrice)));
        ImGui.TextColored(Ui.Dim, L.T("cons.listConfirmNote"));
        if (ImGui.Button(L.T("cons.listNow") + "##list_ok"))
        {
            lister.Start(transfer);
            listConfirm = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button(L.T("payout.cancel") + "##list_cancel"))
        {
            listConfirm = null;
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private void BeginLink(Guid transferId, bool purchase)
    {
        linkTransfer = transferId;
        linkPurchase = purchase;
        openLink = true;
    }

    private void DrawLinkPopup()
    {
        if (!ImGui.BeginPopup(LinkPopup)) return;
        ImGui.TextColored(Ui.Accent, L.T(linkPurchase ? "cons.linkPurchaseTitle" : "cons.linkSaleTitle"));
        var candidates = ledger.TransferCandidates(linkTransfer, linkPurchase);
        if (candidates.Count == 0) TextDim(L.T("cons.noCandidates"));
        foreach (var entry in candidates)
        {
            var label = $"{Ui.Timestamp(entry.TimeUtc)} · {L.ItemName(entry.ItemName)} · {entry.Quantity}× · {Ui.Gil(entry.TotalGil)}" +
                $"##cand{entry.Id}";
            if (!ImGui.Selectable(label)) continue;
            ledger.LinkTransferEntry(linkTransfer, entry.Id);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
    }

    private static bool Combo(string id, float width, IReadOnlyList<string> items, ref int index)
    {
        var changed = false;
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo(id, items[Math.Clamp(index, 0, items.Count - 1)]))
        {
            for (var i = 0; i < items.Count; i++)
            {
                if (!ImGui.Selectable(items[i], i == index)) continue;
                index = i;
                changed = true;
            }
            ImGui.EndCombo();
        }
        return changed;
    }
}
