using System;
using Dalamud.Configuration;

namespace GilBanking;

[Serializable]
public sealed class WatchItem
{
    public uint ItemId { get; set; }

    /// <summary>Wunschpreis pro Stück (0 = nur den aktuellen Preis anzeigen).</summary>
    public int MaxPrice { get; set; }

    /// <summary>0 = egal, 1 = nur NQ, 2 = nur HQ.</summary>
    public int Quality { get; set; }
}

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 2;

    public string Theme { get; set; } = "eorzea-dark";
    public bool CompactOverview { get; set; }
    public string[]? CompactOverviewCards { get; set; }
    public float CompactOverviewWidth { get; set; } = 760;
    public float FullWindowWidth { get; set; } = 980;
    public float FullWindowHeight { get; set; } = 640;

    /// <summary>Verkäufe aus Systemnachrichten im Chat erkennen.</summary>
    public bool TrackChatSales { get; set; } = true;

    /// <summary>Schlüsselwörter (mit ; getrennt), die eine Nachricht als Verkauf markieren.</summary>
    public string SaleKeywords { get; set; } = "sold;verkauft;vendu;売却";

    /// <summary>Käufe und Verkäufe beim NPC-Händler (Gil-Änderung bei offenem Händlerfenster) erfassen.</summary>
    public bool TrackNpcShop { get; set; } = true;

    /// <summary>Reparaturkosten (Gil-Änderung bei offenem Reparaturfenster) erfassen.</summary>
    public bool TrackRepairs { get; set; } = true;

    /// <summary>Käufe am Marktbrett (Gil sinkt bei offenem Marktbrett-Fenster) erfassen.</summary>
    public bool TrackMarketBuys { get; set; } = true;

    /// <summary>Alle übrigen Gil-Änderungen (Quests, Post, Handel, Gegenstände …) als "Sonstiges" erfassen.</summary>
    public bool TrackOtherGil { get; set; } = true;

    // ---- Schnäppchen-Suche ----
    public int DealsScope { get; set; } = 0;            // 0 = mein Rechenzentrum, 1 = Europa
    public int DealsMinProfit { get; set; } = 500;      // Gil pro Stück
    public int DealsMinMargin { get; set; } = 25;       // Prozent
    public float DealsMinVelocity { get; set; } = 0.5f; // Verkäufe pro Tag auf der Heimatwelt
    public bool DealsUseOwnItems { get; set; } = true;
    public bool DealsUseRecent { get; set; } = true;
    public int DealsCooldownSeconds { get; set; } = 60;

    /// <summary>Gezielt beobachtete Items (Schnäppchen-Tab).</summary>
    public System.Collections.Generic.List<WatchItem> Watchlist { get; set; } = new();

    // ---- Marktdaten lokal speichern ----
    /// <summary>Universalis-Preise zusätzlich in einer Datei speichern (Offline-Backup, Anzeige als "veraltet").</summary>
    public bool PriceCacheEnabled { get; set; } = true;
    public string PriceCacheDirectory { get; set; } = "";
    public int PriceCacheDays { get; set; } = 14;

    /// <summary>ALPHA: Preise der Marktbrett-Liste selbst mitlesen und lokal speichern.</summary>
    public bool LocalMarketEnabled { get; set; } = false;
    public string LocalMarketDirectory { get; set; } = "";
    public int LocalMarketDays { get; set; } = 7;

    /// <summary>Bei nicht handelbaren Items (nicht auf dem Marktbrett verkäuflich) kein Tooltip zeigen.</summary>
    public bool TooltipHideUntradable { get; set; } = true;

    /// <summary>Tooltip ausblenden, solange diese Tasten gehalten werden (0 aus, 1 Alt, 2 Strg, 3 Umschalt, 4 Strg+Umschalt).</summary>
    public int TooltipHideKey { get; set; } = 0;

    /// <summary>Feste Heimatwelt für den Preisvergleich. Leer = Heimatwelt des eingeloggten Charakters.</summary>
    public string HomeWorld { get; set; } = "";

    /// <summary>Gil-Einnahmen der Retainer (Marktbrett-Verkäufe) erfassen.</summary>
    public bool TrackRetainerSales { get; set; } = true;

    /// <summary>Schutz: Verkaufsdaten können nicht gelöscht werden (weder einzeln noch alle auf einmal).</summary>
    public bool KeepSalesForever { get; set; } = true;

    /// <summary>Alle Systemnachrichten mit "Gil" für die Fehlersuche mitschreiben.</summary>
    public bool DebugChat { get; set; } = false;

    /// <summary>Marktpreis-Tooltip (Universalis) beim Hovern über Items anzeigen.</summary>
    public bool ShowMarketTooltip { get; set; } = true;

    /// <summary>Alte Einstellung (bis 0.2): wird beim Start in TooltipScopeMode übernommen und nicht mehr benutzt.</summary>
    public bool TooltipUseDataCenter { get; set; } = false;

    /// <summary>Preisquelle fürs Tooltip: 0 = eigene Welt, 1 = eigenes Rechenzentrum, 2 = ganz Europa, 3 = eigene Eingabe.</summary>
    public int TooltipScopeMode { get; set; } = 0;

    /// <summary>Bei TooltipScopeMode 3: Welt, Rechenzentrum oder Region (z. B. "Odin", "Light", "Europe").</summary>
    public string TooltipCustomScope { get; set; } = "";

    /// <summary>Bei weiter Preisquelle zusätzlich den Preis der eigenen Welt zeigen und die Ersparnis ausrechnen.</summary>
    public bool TooltipCompareHome { get; set; } = true;

    private bool legacyCheapestNq = true;
    private bool legacyCheapestHq = true;
    private bool? showHoveredQualityPrice;

    // Read old configs without re-enabling the lowest price if both old rows were disabled.
    public bool TooltipShowCheapestNq { set => legacyCheapestNq = value; }
    public bool TooltipShowCheapestHq { set => legacyCheapestHq = value; }
    public bool TooltipShowHoveredQualityPrice
    {
        get => showHoveredQualityPrice ?? (legacyCheapestNq || legacyCheapestHq);
        set => showHoveredQualityPrice = value;
    }
    public bool TooltipShowOtherQualityPrice { get; set; }
    public bool TooltipShowAverageListed { get; set; } = true;
    public bool TooltipShowAverageSold { get; set; } = true;
    public bool TooltipShowVelocity { get; set; } = true;
    public bool TooltipShowAge { get; set; } = true;
    public bool TooltipShowLocal { get; set; } = true;
    public bool TooltipShowOwnAverage { get; set; } = true;
    public bool TooltipOwnAverageCurrentCharacter { get; set; }
    public bool TooltipOwnAverageDisplayedPeriod { get; set; }
    public int TooltipDelayMs { get; set; } = 250;

    // ---- Gil consolidation ----
    /// <summary>Character (Name@World) that receives the gil. Empty = not set up.</summary>
    public string ConsolidationMain { get; set; } = "";
    public long ConsolidationKeepDefault { get; set; } = 1_000_000;

    /// <summary>Per-alt keep overrides. An alt without an entry uses the global keep.</summary>
    public System.Collections.Generic.Dictionary<string, long> ConsolidationKeep { get; set; } = new();

    /// <summary>Alts left out of consolidation planning. New characters are enabled.</summary>
    public System.Collections.Generic.HashSet<string> ConsolidationDisabled { get; set; } = new();

    /// <summary>Saved plan per alt: the item to list. Keep overrides live in <see cref="ConsolidationKeep"/>.</summary>
    public System.Collections.Generic.Dictionary<string, AltPlan> ConsolidationPlans { get; set; } = new();
    public long ConsolidationMinimum { get; set; } = 100_000;
    public int ConsolidationTaxPercent { get; set; } = 5;

    /// <summary>Extra the buyer pays on top of the listed price.</summary>
    public int ConsolidationBuyerTaxPercent { get; set; } = 5;

    /// <summary>Gil an alt keeps on top of its keep amount for the teleports of the trip.</summary>
    public int ConsolidationTravelReserve { get; set; } = 300;

    /// <summary>Show transfer-linked rows in the Sales and Retainer Market lists and in exports. Hidden by default.</summary>
    public bool ShowConsolidationRows { get; set; }

    /// <summary>Sprache: 0 = automatisch (Dalamud-Sprache), 1 = Englisch, 2 = Deutsch, 3 = Französisch.</summary>
    public int Language { get; set; } = 0;

    /// <summary>Ordner für ledger.json. Leer = Standardordner von Dalamud.</summary>
    public string DataDirectory { get; set; } = "";

    /// <summary>Ordner für CSV-Exporte. Leer = Unterordner "exports" im Datenordner.</summary>
    public string ExportDirectory { get; set; } = "";

    /// <summary>Es wird höchstens alle N Minuten auf die Festplatte geschrieben (und nur bei Änderungen).</summary>
    public int SaveIntervalMinutes { get; set; } = 10;

    public int SnapshotIntervalSeconds { get; set; } = 30;

    /// <summary>Alten Gil-Verlauf ausdünnen. Aus = der komplette Verlauf bleibt dauerhaft erhalten.</summary>
    public bool ThinHistory { get; set; } = false;

    /// <summary>Gil-Verlauf wird nach dieser Zeit ausgedünnt (ein Punkt pro Tag).</summary>
    public int ThinAfterDays { get; set; } = 30;

    public void Save() => Plugin.PluginInterface.SavePluginConfig(this);
}


/// <summary>What one alt lists in a batch: one item. The amount is calculated from its gil and keep.</summary>
public sealed class AltPlan
{
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = "";

    /// <summary>Size of the stack to list (all of it goes into one listing).</summary>
    public int Quantity { get; set; } = 1;
}
