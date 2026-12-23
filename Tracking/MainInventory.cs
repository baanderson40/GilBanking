using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace GilBanking.Tracking;

/// <summary>One stack in the main character's bags.</summary>
public sealed record BagStack(uint ItemId, int Quantity);

/// <summary>
/// Remembers what the main character holds in its bags. The game only exposes the logged-in character's bags, so the
/// stacks are read while the main is logged in and saved, which lets the plan screen use them while on an alt.
/// </summary>
internal sealed unsafe class MainInventory : IDisposable
{
    private static readonly InventoryType[] Bags =
        [InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4];

    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private sealed class Saved
    {
        public string Character { get; set; } = "";
        public DateTime TimeUtc { get; set; }
        public List<BagStack> Stacks { get; set; } = [];
    }

    private readonly IFramework framework;
    private readonly Configuration config;
    private readonly Func<string?> currentCharacter;
    private readonly string path;
    private DateTime next;
    private Saved data = new();

    public string Character => data.Character;
    public DateTime? TimeUtc => data.Stacks.Count > 0 || data.TimeUtc != default ? data.TimeUtc : null;
    public IReadOnlyList<BagStack> Stacks => data.Stacks;

    public MainInventory(IFramework framework, Configuration config, Func<string?> currentCharacter, string directory)
    {
        this.framework = framework;
        this.config = config;
        this.currentCharacter = currentCharacter;
        path = Path.Combine(directory, "main-inventory.json");
        try
        {
            if (File.Exists(path)) data = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path)) ?? new Saved();
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "GilBanking: main inventory snapshot couldn't be read.");
        }
        framework.Update += OnUpdate;
    }

    // ---------- Pure helpers (tested offline) ----------

    /// <summary>Stacks that can be listed: tradable, not HQ, no spiritbond. One entry per stack, sorted by name.</summary>
    internal static List<BagStack> Listable(IEnumerable<(uint ItemId, int Quantity, bool Hq, bool Bonded)> raw,
        Func<uint, bool> tradable) =>
        raw.Where(r => r.ItemId != 0 && r.Quantity > 0 && !r.Hq && !r.Bonded && tradable(r.ItemId))
            .Select(r => new BagStack(r.ItemId, r.Quantity)).ToList();

    /// <summary>Total of one item across all stacks.</summary>
    internal static int Total(IEnumerable<BagStack> stacks, uint itemId) =>
        stacks.Where(s => s.ItemId == itemId).Sum(s => s.Quantity);

    /// <summary>One entry per item with its total, sorted by name.</summary>
    internal static List<BagStack> Totals(IEnumerable<BagStack> stacks) =>
        stacks.GroupBy(s => s.ItemId).Select(g => new BagStack(g.Key, g.Sum(s => s.Quantity))).ToList();

    // ---------- Reading ----------

    private void OnUpdate(IFramework _)
    {
        var now = DateTime.UtcNow;
        if (now < next) return;
        next = now + Interval;
        try
        {
            if (string.IsNullOrEmpty(config.ConsolidationMain) || currentCharacter() != config.ConsolidationMain) return;
            Read(now);
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "GilBanking: reading the main's bags failed.");
        }
    }

    /// <summary>Reads the bags now. Returns false when they aren't loaded.</summary>
    internal bool Read(DateTime now)
    {
        var inventory = InventoryManager.Instance();
        if (inventory == null) return false;
        var raw = new List<(uint, int, bool, bool)>();
        foreach (var type in Bags)
        {
            var bag = inventory->GetInventoryContainer(type);
            if (bag == null || !bag->IsLoaded) return false;
            for (var i = 0; i < bag->Size; i++)
            {
                var item = bag->GetInventorySlot(i);
                if (item == null || item->GetBaseItemId() == 0) continue;
                var bonded = !item->IsCollectable() && item->GetSpiritbondOrCollectability() != 0;
                raw.Add((item->GetBaseItemId(), item->Quantity, item->IsHighQuality(), bonded));
            }
        }

        var stacks = Listable(raw, Items.IsTradable);
        var character = config.ConsolidationMain;
        var changed = data.Character != character || !data.Stacks.SequenceEqual(stacks);
        if (!changed) return true;
        data = new Saved { Character = character, TimeUtc = now, Stacks = stacks };
        Save();
        Plugin.Log.Debug($"[Inventory] saved {stacks.Count} listable stacks for {character}");
        return true;
    }

    private void Save()
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(data));
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "GilBanking: main inventory snapshot couldn't be saved.");
        }
    }

    public void Dispose() => framework.Update -= OnUpdate;
}
