using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GilBanking.Tracking;

/// <summary>
/// Runs a whole consolidation in one queue: records one transfer per enabled alt, lists them on the main one after
/// another, then visits each alt (Lifestream character switch) and runs the market purchase, and finally returns
/// to the main. It only drives <see cref="RetainerLister"/> and <see cref="MarketPurchaser"/>; every safety check
/// stays in those. A failed alt is skipped and reported. An unverified purchase ends the queue.
/// </summary>
internal sealed unsafe class ConsolidationRun : IDisposable
{
    private enum Phase { Idle, Listing, Exiting, Switching, Settling, Buying, Returning }

    internal sealed class Entry(string alt, Guid transferId, string itemName)
    {
        public string Alt { get; } = alt;
        public Guid TransferId { get; } = transferId;
        public string ItemName { get; } = itemName;
        public bool Listed { get; set; }
        public string Result { get; set; } = "";
        public bool Ok { get; set; }
    }

    private static readonly TimeSpan ListWait = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SwitchWait = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ReadyWait = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LoginSettle = TimeSpan.FromSeconds(4);

    private readonly IFramework framework;
    private readonly IGameGui gui;
    private readonly MainInventory inventory;
    private readonly ICondition condition;
    private readonly IClientState clientState;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly Ledger ledger;
    private readonly Configuration config;
    private readonly RetainerLister lister;
    private readonly MarketPurchaser buyer;
    private readonly Func<string?> currentCharacter;

    private readonly List<Entry> entries = [];
    private Phase phase;
    private string main = "";
    private int index;
    private bool started;
    private bool actionSent;
    private DateTime phaseStarted;
    private DateTime nextAction;

    public string Status { get; private set; } = "";
    public bool StatusOk { get; private set; }
    public bool Busy => phase != Phase.Idle;
    public IReadOnlyList<Entry> Entries => entries;

    public ConsolidationRun(IFramework framework, IGameGui gui, ICondition condition, IClientState clientState, IDalamudPluginInterface pluginInterface, Ledger ledger,
        Configuration config, RetainerLister lister, MarketPurchaser buyer, MainInventory inventory, Func<string?> currentCharacter)
    {
        this.framework = framework;
        this.gui = gui;
        this.inventory = inventory;
        this.condition = condition;
        this.clientState = clientState;
        clientState.TerritoryChanged += OnTerritoryChanged;
        this.pluginInterface = pluginInterface;
        this.ledger = ledger;
        this.config = config;
        this.lister = lister;
        this.buyer = buyer;
        this.currentCharacter = currentCharacter;
        framework.Update += OnUpdate;
    }

    // ---------- Pure helpers (tested offline) ----------

    internal readonly record struct Plan(string Alt, uint ItemId, int Quantity, long Unit, long Movable);

    /// <summary>
    /// Makes every listing distinguishable: two listings of the same item and quantity must not share a unit price, or
    /// an alt's purchase couldn't tell them apart. A clash lowers the later plan's unit price by 1 gil.
    /// </summary>
    internal static List<Plan> Nudge(IReadOnlyList<Plan> plans, IEnumerable<(uint Item, int Quantity, long Unit)> open)
    {
        var taken = new HashSet<(uint, int, long)>(open.Select(o => (o.Item, o.Quantity, o.Unit)));
        var result = new List<Plan>();
        foreach (var plan in plans)
        {
            var unit = plan.Unit;
            while (unit > 1 && !taken.Add((plan.ItemId, plan.Quantity, unit))) unit--;
            result.Add(plan with { Unit = unit });
        }
        return result;
    }

    /// <summary>
    /// Problems that stop a batch before anything is recorded. Empty when the plans are valid.
    /// <paramref name="available"/> is how many of an item the main can still list.
    /// </summary>
    internal static List<string> Validate(IReadOnlyList<Plan> plans, IEnumerable<(uint Item, int Quantity, long Unit)> open,
        Func<uint, int> available)
    {
        var problems = new List<string>();
        if (plans.Count == 0) problems.Add("none");
        var taken = new HashSet<(uint, int, long)>(open.Select(o => (o.Item, o.Quantity, o.Unit)));
        var wanted = new Dictionary<uint, int>();
        foreach (var plan in plans)
        {
            if (plan.ItemId == 0) problems.Add($"item:{plan.Alt}");
            else if (!taken.Add((plan.ItemId, plan.Quantity, plan.Unit))) problems.Add($"duplicate:{plan.Alt}");
            if (plan.Quantity < 1 || plan.Quantity > Consolidation.MaxListingQuantity || plan.Unit < 1 ||
                plan.Unit > Consolidation.MaxUnitPrice || plan.Unit * plan.Quantity > plan.Movable)
                problems.Add($"amount:{plan.Alt}");
            wanted[plan.ItemId] = wanted.GetValueOrDefault(plan.ItemId) + plan.Quantity;
        }
        foreach (var plan in plans)
            if (plan.ItemId != 0 && wanted[plan.ItemId] > available(plan.ItemId)) problems.Add($"notenough:{plan.Alt}");
        return problems;
    }

    /// <summary>Splits "Name@World" into its parts.</summary>
    internal static (string Name, string World)? SplitKey(string? key)
    {
        var at = key?.LastIndexOf('@') ?? -1;
        return key != null && at > 0 && at < key.Length - 1 ? (key[..at], key[(at + 1)..]) : null;
    }

    // ---------- Plans ----------

    /// <summary>The enabled alts with a saved plan, in a stable order.</summary>
    public List<(string Alt, AltPlan Plan)> EnabledPlans(IEnumerable<string> characters) =>
        characters.Where(c => c != config.ConsolidationMain && !config.ConsolidationDisabled.Contains(c))
            .Select(c => (Alt: c, Plan: config.ConsolidationPlans.GetValueOrDefault(c)))
            .Where(x => x.Plan != null).Select(x => (x.Alt, x.Plan!)).OrderBy(x => x.Alt, StringComparer.Ordinal).ToList();

    /// <summary>Returns why the batch can't start now, or null when it can.</summary>
    public string? Check(IReadOnlyList<Plan> plans)
    {
        if (Busy) return L.T("run.busy");
        if (buyer.Busy || lister.Busy) return L.T("run.otherBusy");
        if (string.IsNullOrEmpty(config.ConsolidationMain)) return L.T("cons.noMain");
        if (currentCharacter() != config.ConsolidationMain) return L.F("lister.notMain", config.ConsolidationMain);
        var open = ledger.OpenTransferListings();
        var problems = Validate(Nudge(plans, open.Select(o => (o.Item, o.Quantity, o.Unit))),
            open.Select(o => (o.Item, o.Quantity, o.Unit)), item => Available(item, open));
        if (problems.Count > 0)
        {
            var first = problems[0].Split(':');
            return first[0] switch
            {
                "none" => L.T("run.none"),
                "item" => L.F("run.noItem", first[1]),
                "duplicate" => L.F("run.duplicate", first[1]),
                "notenough" => L.F("run.notEnough", first[1]),
                _ => L.F("run.badAmount", first[1]),
            };
        }
        return LifestreamSwitchReady() ? null : L.T("run.noSwitch");
    }

    /// <summary>What the main can still list of an item: its bags minus units reserved by transfers not listed yet.</summary>
    private int Available(uint item, List<(uint Item, int Quantity, long Unit, bool Listed)> open) =>
        MainInventory.Total(inventory.Stacks, item) - open.Where(o => o.Item == item && !o.Listed).Sum(o => o.Quantity);

    private bool LifestreamSwitchReady()
    {
        try
        {
            return pluginInterface.GetIpcSubscriber<string, string, int>("Lifestream.ChangeCharacter").HasFunction
                && pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy").HasFunction;
        }
        catch { return false; }
    }

    // ---------- Run ----------

    public bool Start(IReadOnlyList<(string Alt, AltPlan Plan, long Movable)> plans)
    {
        inventory.Read(DateTime.UtcNow);
        var raw = plans.Select(p => new Plan(p.Alt, p.Plan.ItemId, p.Plan.Quantity,
            Consolidation.UnitFor(p.Movable, p.Plan.Quantity, config.ConsolidationBuyerTaxPercent), p.Movable)).ToList();
        var problem = Check(raw);
        if (problem != null)
        {
            Report(problem, false);
            return false;
        }

        var resolved = Nudge(raw, ledger.OpenTransferListings().Select(o => (o.Item, o.Quantity, o.Unit)));
        var created = new List<Entry>();
        for (var i = 0; i < plans.Count; i++)
        {
            var (alt, plan, _) = plans[i];
            var transfer = ledger.CreateTransfer(alt, config.ConsolidationMain, plan.ItemId, plan.ItemName, plan.Quantity,
                resolved[i].Unit, config.ConsolidationTaxPercent, config.ConsolidationBuyerTaxPercent);
            if (transfer == null)
            {
                foreach (var entry in created) ledger.RemoveTransfer(entry.TransferId);
                Report(L.F("run.recordFailed", alt), false);
                return false;
            }
            created.Add(new Entry(alt, transfer.Id, plan.ItemName));
        }

        entries.Clear();
        entries.AddRange(created);
        main = config.ConsolidationMain;
        index = 0;
        started = false;
        Enter(Phase.Listing);
        Report(L.F("run.recorded", entries.Count), true);
        return true;
    }

    public void Stop()
    {
        if (!Busy) return;
        lister.Abort();
        buyer.Abort();
        try { pluginInterface.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction(); }
        catch (Exception ex) { Plugin.Log.Warning(ex, "GilBanking: Lifestream abort failed."); }
        phase = Phase.Idle;
        Report(L.T("run.stopped"), false);
    }

    private void Enter(Phase next)
    {
        closeAttempts.Clear();
        settled = 0;
        lastOpenSet = "";
        Log($"phase {phase} -> {next} (index={index}, character={currentCharacter()})");
        phase = next;
        phaseStarted = DateTime.UtcNow;
        nextAction = DateTime.MinValue;
        actionSent = false;
        started = false;
        lastProgress = DateTime.UtcNow;
        lastBeat = DateTime.UtcNow;
        lastWaitState = "";
    }

    private void OnUpdate(IFramework _)
    {
        TrackLogin(DateTime.UtcNow);
        if (!Busy) return;
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "GilBanking: consolidation run failed.");
            phase = Phase.Idle;
            Report(L.T("lister.error"), false);
        }
    }

    private GilTransfer? TransferOf(Entry entry) => ledger.TransfersSnapshot().Find(t => t.Id == entry.TransferId);

    private void Tick()
    {
        var now = DateTime.UtcNow;
        switch (phase)
        {
            case Phase.Listing: TickListing(now); return;
            case Phase.Exiting: TickExiting(now); return;
            case Phase.Switching: TickSwitching(now); return;
            case Phase.Settling: TickSettling(now); return;
            case Phase.Buying: TickBuying(); return;
            case Phase.Returning: TickReturning(now); return;
        }
    }

    private void Skip(Entry entry, string reason)
    {
        Log($"skip {entry.Alt}: {reason}");
        entry.Result = reason;
        entry.Ok = false;
    }

    private void TickListing(DateTime now)
    {
        if (lister.Busy) return;
        if (index >= entries.Count)
        {
            Enter(Phase.Exiting);
            return;
        }

        var entry = entries[index];
        var transfer = TransferOf(entry);
        if (transfer == null)
        {
            Skip(entry, L.T("run.removed"));
            index++;
            started = false;
            return;
        }
        if (currentCharacter() != main)
        {
            Stop();
            Report(L.F("lister.notMain", main), false);
            return;
        }

        if (started)
        {
            started = false;
            if (transfer.ListedUtc != null) entry.Listed = true;
            else Skip(entry, lister.Status);
            index++;
            phaseStarted = now;
            return;
        }

        var problem = lister.Check(transfer);
        if (problem == null)
        {
            lister.Start(transfer);
            started = true;
            Report(L.F("run.listing", entry.Alt, entry.ItemName), true);
            return;
        }
        Report(L.F("run.waitRetainer", entry.ItemName, problem), true);
        if (now - phaseStarted > ListWait)
        {
            Skip(entry, problem);
            index++;
            phaseStarted = now;
        }
    }

    // ---------- Closing the retainer windows before the character switch ----------

    /// <summary>
    /// Windows to close, in the order Retainer Repricer closes them: market windows, a context menu, the sell window,
    /// the sell list, the retainer menu, the farewell dialog and finally the bell's list.
    /// </summary>
    private static readonly string[] CloseOrder =
    [
        "ItemSearchResult", "ItemHistory", "ItemSearch", "ContextMenu", "RetainerSell", "RetainerSellList",
        "RetainerTaskAsk", "RetainerTaskResult", "RetainerTaskList", "SelectString", "Talk", "RetainerList",
    ];

    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ExitGap = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan PollGap = TimeSpan.FromMilliseconds(250);
    private const int SettlePolls = 6; // about 1.5 seconds with nothing open
    private const int RetryClose = 5;
    private const int GiveUpClose = 10;

    private readonly Dictionary<string, int> closeAttempts = [];
    private int settled;
    private string lastOpenSet = "";

    private AtkUnitBase* Open(string name)
    {
        var unit = (AtkUnitBase*)gui.GetAddonByName(name).Address;
        return unit != null && unit->IsVisible ? unit : null;
    }

    private List<string> OpenWindows() => CloseOrder.Where(name => Open(name) != null).ToList();

    private bool Occupied() =>
        condition[ConditionFlag.OccupiedSummoningBell] || condition[ConditionFlag.OccupiedInEvent] ||
        condition[ConditionFlag.OccupiedInQuestEvent] || condition[ConditionFlag.Occupied] ||
        condition[ConditionFlag.OccupiedInCutSceneEvent];

    private void TickExiting(DateTime now)
    {
        if (now < nextAction) return;
        nextAction = now + PollGap;

        var open = OpenWindows();
        var occupied = Occupied();
        var snapshot = $"open=[{string.Join(", ", open)}] occupied={occupied} lifestreamBusy={LifestreamBusy()}";
        if (snapshot != lastOpenSet)
        {
            Debug($"exit poll: {snapshot}");
            lastOpenSet = snapshot;
        }

        if (now - phaseStarted > ExitWait)
        {
            Log($"exit timed out: {snapshot}");
            Stop();
            Report(L.F("run.exitTimeout", open.Count > 0 ? string.Join(", ", open) : "-"), false);
            return;
        }

        // A yes/no dialog is never answered here, because its text hasn't been read.
        if (Open("SelectYesno") != null)
        {
            Stop();
            Report(L.T("run.exitDialog"), false);
            return;
        }

        if (open.Count > 0)
        {
            settled = 0;
            var name = open[0];
            var unit = Open(name)!;
            var attempts = closeAttempts.GetValueOrDefault(name) + 1;
            closeAttempts[name] = attempts;
            if (attempts > GiveUpClose)
            {
                Log($"{name} ignored {GiveUpClose} close attempts");
                Stop();
                Report(L.F("run.exitStuck", name), false);
                return;
            }

            Debug($"closing {name} (attempt {attempts})");
            if (name == "Talk") AdvanceTalk(unit);
            else if (attempts > RetryClose) unit->Close(true);
            else RetainerLister.Fire(unit, -1);
            nextAction = now + ExitGap;
            Report(L.T("run.closing"), true);
            return;
        }

        // Nothing is open. Wait until that stays true and the player is free, so the windows have really settled.
        if (occupied || LifestreamBusy())
        {
            settled = 0;
            return;
        }
        settled++;
        if (settled < SettlePolls) return;

        Log($"windows settled after {(now - phaseStarted).TotalSeconds:F1}s");
        index = NextToBuy(0);
        if (index < 0) Finish(); else Enter(Phase.Switching);
    }

    /// <summary>Advances a dialog box the way a mouse click does (the same events ECommons sends).</summary>
    private static void AdvanceTalk(AtkUnitBase* talk)
    {
        var evt = stackalloc AtkEvent[1];
        *evt = default;
        evt->Listener = (AtkEventListener*)talk;
        evt->Target = &AtkStage.Instance()->AtkEventTarget;
        evt->State.StateFlags = (AtkEventStateFlags)132;
        var data = stackalloc AtkEventData[1];
        *data = default;
        talk->ReceiveEvent(AtkEventType.MouseDown, 0, evt, data);
        talk->ReceiveEvent(AtkEventType.MouseClick, 0, evt, data);
        talk->ReceiveEvent(AtkEventType.MouseUp, 0, evt, data);
    }

    private int NextToBuy(int from)
    {
        for (var i = from; i < entries.Count; i++)
            if (entries[i].Listed && entries[i].Result.Length == 0) return i;
        return -1;
    }

    private bool Lifestream(Func<string, string, int> call, string key, out int code)
    {
        code = -1;
        var parts = SplitKey(key);
        if (parts == null) return false;
        code = call(parts.Value.Name, parts.Value.World);
        return code == 0;
    }

    private bool LifestreamBusy() => pluginInterface.GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc();

    private bool Change(string key, out int code)
    {
        var subscriber = pluginInterface.GetIpcSubscriber<string, string, int>("Lifestream.ChangeCharacter");
        var accepted = Lifestream((name, world) => subscriber.InvokeFunc(name, world), key, out code);
        Log($"Lifestream.ChangeCharacter({key}) -> code {code} ({(accepted ? "accepted" : "refused")}); open=[{string.Join(", ", OpenWindows())}] occupied={Occupied()}");
        return accepted;
    }

    private void NextAlt(DateTime now)
    {
        index = NextToBuy(index + 1);
        if (index < 0) ReturnToMain();
        else Enter(Phase.Switching);
    }

    private void ReturnToMain()
    {
        if (currentCharacter() == main) Finish();
        else Enter(Phase.Returning);
    }

    private static readonly TimeSpan HardCap = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan BlockedAfter = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(30);

    private DateTime lastProgress;
    private DateTime lastBeat;
    private string lastWaitState = "";

    /// <summary>
    /// True while a character switch is still in progress: logged out or in the login queue, between areas, or
    /// Lifestream busy. The idle timer restarts during that time, so a long queue never counts as a failure.
    /// </summary>
    private bool InProgress(DateTime now)
    {
        var character = currentCharacter();
        var busy = LifestreamBusy();
        var between = condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51];
        var state = $"character={character ?? "(logged out)"} lifestreamBusy={busy} betweenAreas={between}";
        if (state != lastWaitState)
        {
            Debug($"switch state: {state}");
            lastWaitState = state;
        }
        var waiting = character == null || busy || between;
        if (waiting) lastProgress = now;
        if (waiting && now - lastBeat > Heartbeat)
        {
            lastBeat = now;
            Log($"still waiting ({(now - phaseStarted).TotalSeconds:F0}s): {state}");
        }
        return waiting;
    }

    /// <summary>Asks Lifestream to switch. Returns true when accepted; 'retry' when it should be asked again later.</summary>
    private bool TryChange(string key, DateTime now, out bool retry, out int code)
    {
        retry = false;
        if (Change(key, out code)) return true;
        // 1 = not logged in yet, 3 = Lifestream busy: wait and ask again instead of failing.
        retry = code is 1 or 3;
        return false;
    }

    private void TickSwitching(DateTime now)
    {
        var entry = entries[index];
        if (currentCharacter() == entry.Alt)
        {
            Enter(Phase.Settling);
            nextAction = now + LoginSettle;
            return;
        }
        if (now - phaseStarted > HardCap)
        {
            Skip(entry, L.T("run.switchTimeout"));
            NextAlt(now);
            return;
        }
        if (InProgress(now)) return;

        if (!actionSent)
        {
            if (now < nextAction) return;
            if (TryChange(entry.Alt, now, out var retry, out var code))
            {
                actionSent = true;
                lastProgress = now;
                Report(L.F("run.switching", entry.Alt), true);
            }
            else if (retry) nextAction = now + TimeSpan.FromSeconds(2);
            else
            {
                Skip(entry, L.F("run.switchRefused", code));
                NextAlt(now);
            }
            return;
        }

        // Accepted, but nothing is happening. Only a still-logged-in main with a retainer window open counts as blocked.
        var idle = now - lastProgress;
        var blocking = OpenWindows();
        if (currentCharacter() == main && blocking.Count > 0 && idle > BlockedAfter)
        {
            Skip(entry, L.F("run.switchBlocked", string.Join(", ", blocking)));
            NextAlt(now);
        }
        else if (idle > SwitchWait)
        {
            Skip(entry, L.T("run.switchTimeout"));
            NextAlt(now);
        }
    }

    private void TickSettling(DateTime now)
    {
        var entry = entries[index];
        if (currentCharacter() != entry.Alt)
        {
            if (!InProgress(now) && now - lastProgress > SwitchWait)
            {
                Skip(entry, L.T("run.switchTimeout"));
                NextAlt(now);
            }
            return;
        }
        if (now - phaseStarted > HardCap)
        {
            Skip(entry, L.T("run.switchTimeout"));
            NextAlt(now);
            return;
        }
        InProgress(now); // keeps the idle timer honest while the login finishes
        if (now < nextAction || !LoginStable(now, TerritoryQuiet, MinAfterLogin)) return;
        var transfer = TransferOf(entry);
        if (transfer == null)
        {
            Skip(entry, L.T("run.removed"));
            NextAlt(now);
            return;
        }

        var problem = buyer.Check(transfer);
        if (problem == null)
        {
            buyer.Start(transfer);
            Enter(Phase.Buying);
            Report(L.F("run.buying", entry.Alt), true);
            return;
        }
        Report(L.F("run.waitBuy", entry.Alt, problem), true);
        if (now - phaseStarted > ReadyWait)
        {
            Skip(entry, problem);
            NextAlt(now);
        }
    }

    private void TickBuying()
    {
        if (buyer.Busy) return;
        var entry = entries[index];
        if (buyer.LastSucceeded == true)
        {
            entry.Ok = true;
            entry.Result = L.T("run.done");
            NextAlt(DateTime.UtcNow);
            return;
        }
        if (buyer.Uncertain)
        {
            Skip(entry, L.T("buyer.uncertain"));
            // The state is unknown, so the queue ends here and nothing moves the character.
            phase = Phase.Idle;
            Report(L.F("run.uncertain", entry.Alt), false);
            return;
        }
        Skip(entry, buyer.Status);
        NextAlt(DateTime.UtcNow);
    }

    private void TickReturning(DateTime now)
    {
        if (currentCharacter() == main)
        {
            Finish();
            return;
        }
        if (now - phaseStarted > HardCap)
        {
            Finish();
            return;
        }
        if (InProgress(now)) return;
        if (!actionSent && !LoginStable(now, HomeQuiet, TimeSpan.Zero)) return;

        if (!actionSent)
        {
            if (now < nextAction) return;
            if (TryChange(main, now, out var retry, out _))
            {
                actionSent = true;
                lastProgress = now;
                Report(L.T("run.returning"), true);
            }
            else if (retry) nextAction = now + TimeSpan.FromSeconds(2);
            else Finish();
            return;
        }
        if (now - lastProgress > SwitchWait) Finish();
    }

    private void Finish()
    {
        phase = Phase.Idle;
        var ok = entries.Count(e => e.Ok);
        Report(L.F("run.finished", ok, entries.Count), ok == entries.Count);
    }

    private static void Log(string message) => Plugin.Log.Information("[Consolidation] " + message);
    private static void Debug(string message) => Plugin.Log.Debug("[Consolidation] " + message);

    private string lastReport = "";

    private void Report(string message, bool ok)
    {
        Status = message;
        StatusOk = ok;
        if (message != lastReport) Log($"{(ok ? "status" : "problem")}: {message}");
        lastReport = message;
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        clientState.TerritoryChanged -= OnTerritoryChanged;
    }

    // ---------- Login stability ----------

    // After a login the game finishes loading in two steps: the character appears, then a second zone change follows
    // about 8-10 seconds later. Moving earlier interrupts that load, so wait until things are quiet.
    private static readonly TimeSpan TerritoryQuiet = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan MinAfterLogin = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan HomeQuiet = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan StableBeat = TimeSpan.FromSeconds(15);

    private DateTime lastTerritoryChange = DateTime.MinValue;
    private DateTime loggedInAt = DateTime.MinValue;
    private bool wasLoggedIn;
    private DateTime lastStableBeat;
    private string lastStableState = "";

    private void OnTerritoryChanged(uint territory)
    {
        var now = DateTime.UtcNow;
        lastTerritoryChange = now;
        Debug($"territory changed to {territory} ({(now - loggedInAt).TotalSeconds:F1}s after login, phase {phase})");
    }

    private void TrackLogin(DateTime now)
    {
        var loggedIn = currentCharacter() != null;
        if (loggedIn && !wasLoggedIn)
        {
            loggedInAt = now;
            Debug($"login detected: {currentCharacter()}");
        }
        wasLoggedIn = loggedIn;
    }

    /// <summary>True when the character is fully loaded in: nothing loading, no recent zone change, player free.</summary>
    private bool LoginStable(DateTime now, TimeSpan quiet, TimeSpan afterLogin)
    {
        var waiting = new List<string>();
        if (currentCharacter() == null) waiting.Add("logged out");
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) waiting.Add("between areas");
        if (Open("NowLoading") != null || Open("FadeMiddle") != null) waiting.Add("loading screen");
        if (Occupied()) waiting.Add("occupied");
        if (LifestreamBusy()) waiting.Add("Lifestream busy");
        var sinceTerritory = now - lastTerritoryChange;
        if (sinceTerritory < quiet) waiting.Add($"zone changed {sinceTerritory.TotalSeconds:F0}s ago");
        var sinceLogin = now - loggedInAt;
        if (sinceLogin < afterLogin) waiting.Add($"logged in {sinceLogin.TotalSeconds:F0}s ago");

        var state = string.Join(", ", waiting);
        if (state != lastStableState || now - lastStableBeat > StableBeat)
        {
            lastStableState = state;
            lastStableBeat = now;
            Debug(waiting.Count == 0 ? "login stable" : $"waiting for a stable login: {state}");
        }
        return waiting.Count == 0;
    }
}
