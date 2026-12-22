using System;
using System.Collections.Generic;
using System.Globalization;

namespace GilBanking.Windows;

/// <summary>
/// Übersetzungen (Englisch, Deutsch, Französisch). Reihenfolge je Eintrag: en, de, fr.
/// Fehlt ein Schlüssel, wird der Schlüssel selbst angezeigt.
/// </summary>
internal static class L
{
    public const int English = 0, German = 1, French = 2;

    private static string[] A(string en, string de, string fr) => new[] { en, de, fr };

    private static readonly Dictionary<string, string[]> Table = new()
    {
        // ---- Allgemein ----
        ["all"] = A("All", "Alle", "Tous"),
        ["unknown.item"] = A("(unknown item)", "(unbekanntes Item)", "(objet inconnu)"),
        ["unknown.char"] = A("unknown", "unbekannt", "inconnu"),
        ["yes"] = A("yes", "ja", "oui"),
        ["no"] = A("no", "nein", "non"),
        ["cmd.help"] = A(
            "Open/close Gil-Banking. Use \"settings\" to jump straight to the settings.",
            "Gil-Banking öffnen/schließen. Mit \"settings\" direkt zu den Einstellungen.",
            "Ouvrir/fermer Gil-Banking. Avec « settings » : directement aux paramètres."),

        // ---- Kopfzeile / Filter ----
        ["header.character"] = A("Character", "Charakter", "Personnage"),
        ["header.filters"] = A("Filters", "Filter", "Filtres"),
        ["header.period"] = A("Period", "Zeitraum", "Période"),
        ["range.today"] = A("Today", "Heute", "Aujourd'hui"),
        ["range.7"] = A("7 days", "7 Tage", "7 jours"),
        ["range.30"] = A("30 days", "30 Tage", "30 jours"),
        ["range.all"] = A("All time", "Alles", "Tout"),
        ["range.custom"] = A("Custom dates…", "Eigener Zeitraum …", "Dates personnalisées…"),
        ["calendar.single"] = A("Single day", "Einzelner Tag", "Un seul jour"),
        ["calendar.range"] = A("Date range", "Datumsbereich", "Plage de dates"),
        ["calendar.pickDay"] = A("Select a day.", "Wähle einen Tag.", "Sélectionnez un jour."),
        ["calendar.pickRange"] = A("Select the first and last day.", "Wähle den ersten und letzten Tag.", "Sélectionnez le premier et le dernier jour."),
        ["filter.sales"] = A("Sales", "Verkäufe", "Ventes"),
        ["filter.purchases"] = A("Purchases", "Einkäufe", "Achats"),
        ["filter.showSales"] = A("Show sales", "Verkäufe anzeigen", "Afficher les ventes"),
        ["filter.showPurchases"] = A("Show purchases", "Einkäufe anzeigen", "Afficher les achats"),
        ["filter.clearType"] = A("Clear type filter", "Typfilter zurücksetzen", "Effacer le filtre de type"),
        ["filter.showType"] = A("Filter by this type", "Nach diesem Typ filtern", "Filtrer par ce type"),
        ["filter.itemsSold"] = A("Show items with sales", "Verkaufte Artikel anzeigen", "Afficher les articles vendus"),
        ["filter.itemsBought"] = A("Show items with purchases", "Gekaufte Artikel anzeigen", "Afficher les articles achetés"),
        ["kind.sale"] = A("Sale", "Verkauf", "Vente"),
        ["kind.purchase"] = A("Purchase", "Einkauf", "Achat"),

        // ---- Tabs ----
        ["tab.overview"] = A("Overview", "Übersicht", "Aperçu"),
        ["tab.sales"] = A("Sales & purchases", "Verkäufe & Einkäufe", "Ventes & achats"),
        ["tab.items"] = A("Items", "Items", "Objets"),
        ["tab.settings"] = A("Settings", "Einstellungen", "Paramètres"),
        ["section.appearance"] = A("Appearance", "Darstellung", "Apparence"),
        ["appearance.theme"] = A("Theme", "Design", "Thème"),
        ["theme.eorzeaDark"] = A("Eorzea Dark", "Eorzea-Dunkel", "Éorzéa sombre"),
        ["theme.ishgardFrost"] = A("Ishgard Frost", "Ishgarder Frost", "Givre d’Ishgard"),
        ["settings.nav.market"] = A("Market Data", "Marktdaten", "Données de marché"),
        ["settings.nav.tooltip"] = A("Price Tooltip", "Preis-Tooltip", "Infobulle de prix"),
        ["settings.nav.storage"] = A("Storage", "Speicherorte", "Stockage"),

        // ---- Übersicht ----
        ["overview.compact"] = A("Compact overview", "Kompakte Übersicht", "Aperçu compact"),
        ["overview.expand"] = A("Expand to full window", "Vollständiges Fenster anzeigen", "Agrandir la fenêtre"),
        ["overview.replace"] = A("Replace with…", "Ersetzen durch …", "Remplacer par…"),
        ["overview.replaceHint"] = A("Right-click to replace this card.", "Rechtsklick, um diese Karte zu ersetzen.", "Clic droit pour remplacer cette carte."),
        ["card.gil"] = A("Gil (character)", "Gil (Charakter)", "Gils (personnage)"),
        ["card.retainer"] = A("Retainer gil", "Retainer-Gil", "Gils des servants"),
        ["card.retainerSub"] = A("last known value", "zuletzt bekannter Stand", "dernière valeur connue"),
        ["card.wealth"] = A("Total wealth", "Gesamtvermögen", "Fortune totale"),
        ["card.walletChange"] = A("Wallet change", "Änderung des Gil-Stands", "Variation du solde"),
        ["card.revenue"] = A("Revenue (sales)", "Umsatz (Verkäufe)", "Revenus (ventes)"),
        ["card.income"] = A("Income", "Einnahmen", "Revenus"),
        ["card.expenses"] = A("Expenses", "Ausgaben", "Dépenses"),
        ["card.transactionCount"] = A("{0} transactions", "{0} Buchungen", "{0} transactions"),
        ["card.profit"] = A("Profit", "Gewinn", "Bénéfice"),
        ["card.avg"] = A("Avg. per sale", "Ø pro Verkauf", "Moy. par vente"),
        ["card.recordedNet"] = A("Recorded net", "Erfasster Saldo", "Solde net enregistré"),
        ["chart.daily"] = A("Daily gil activity — {0}", "Tägliche Gil-Änderungen — {0}", "Activité quotidienne des gils — {0}"),
        ["filter.currentBalance"] = A("Last known balance", "Letzter bekannter Stand", "Dernier solde connu"),
        ["filter.empty"] = A("No results match these filters.", "Keine Ergebnisse für diese Filter.", "Aucun résultat pour ces filtres."),
        ["table.fitAll"] = A("Size all columns to fit", "Alle Spalten an Inhalt anpassen", "Ajuster toutes les colonnes au contenu"),
        ["table.columns"] = A("Show columns", "Spalten anzeigen", "Afficher les colonnes"),
        ["table.actions"] = A("Actions", "Aktionen", "Actions"),
        ["filter.transactions"] = A("Transactions", "Buchungen", "Transactions"),
        ["filter.distinctItems"] = A("Distinct items", "Verschiedene Items", "Objets distincts"),
        ["filter.quality"] = A("Quality", "Qualität", "Qualité"),
        ["filter.details"] = A("Search details", "Details suchen", "Rechercher dans les détails"),
        ["entry.edit"] = A("Edit entry", "Eintrag bearbeiten", "Modifier l’entrée"),
        ["entry.delete"] = A("Delete entry", "Eintrag löschen", "Supprimer l’entrée"),
        ["entry.localTime"] = A("Local time (YYYY-MM-DD HH:MM:SS)", "Ortszeit (JJJJ-MM-TT HH:MM:SS)", "Heure locale (AAAA-MM-JJ HH:MM:SS)"),
        ["entry.netChange"] = A("Change to recorded net: {0} gil", "Änderung des erfassten Saldos: {0} Gil", "Variation du solde net enregistré : {0} gils"),
        ["entry.invalid"] = A("Check the date, item, quantity, amount, and transaction type.",
            "Prüfe Datum, Gegenstand, Menge, Betrag und Buchungsart.", "Vérifiez la date, l’objet, la quantité, le montant et le type de transaction."),
        ["entry.stale"] = A("This entry changed or was removed. Close the editor and reopen it from the ledger.",
            "Der Eintrag wurde geändert oder entfernt. Schließe den Editor und öffne ihn erneut über das Journal.",
            "Cette entrée a été modifiée ou supprimée. Fermez puis rouvrez l’éditeur depuis le journal."),
        ["entry.undo"] = A("Undo corrections", "Korrekturen rückgängig machen", "Annuler les corrections"),
        ["chart.wealth"] = A("Wealth over time (gil + retainers)", "Vermögensverlauf (Gil + Retainer)", "Évolution de la fortune (gils + servants)"),
        ["chart.notEnough"] = A(
            "Not enough data yet – the curve fills in as you play.",
            "Noch zu wenig Daten – die Kurve füllt sich beim Spielen automatisch.",
            "Pas encore assez de données – la courbe se remplit au fil du jeu."),
        ["chart.noActivity"] = A("No gil activity recorded in this period.", "Keine Gil-Aktivität im Zeitraum erfasst.", "Aucune activité de gils enregistrée sur cette période."),
        ["bar.tip"] = A(
            "{0}\nIncome: {1} gil\nExpenses: {2} gil\nRecorded net: {3} gil",
            "{0}\nEinnahmen: {1} Gil\nAusgaben: {2} Gil\nErfasster Saldo: {3} Gil",
            "{0}\nRevenus : {1} gils\nDépenses : {2} gils\nSolde net enregistré : {3} gils"),
        ["bar.tipWallet"] = A("Wallet change: {0} gil", "Änderung des Gil-Stands: {0} Gil", "Variation du solde : {0} gils"),
        ["abbr.b"] = A(" B", " Mrd", " Md"),
        ["abbr.m"] = A(" M", " Mio", " M"),
        ["abbr.k"] = A(" k", " k", " k"),
        ["retainers.title"] = A("Retainers", "Retainer", "Servants"),

        // ---- Verkäufe ----
        ["sales.search"] = A("Search item", "Item suchen", "Rechercher un objet"),
        ["sales.add"] = A("+ Add entry manually", "+ Eintrag manuell hinzufügen", "+ Ajouter une entrée manuellement"),
        ["man.item"] = A("Item", "Item", "Objet"),
        ["man.qty"] = A("Quantity", "Menge", "Quantité"),
        ["man.total"] = A("Total (gil)", "Gesamt (Gil)", "Total (gils)"),
        ["man.note"] = A("Note", "Notiz", "Note"),
        ["man.addBtn"] = A("Add", "Hinzufügen", "Ajouter"),
        ["man.loginOnly"] = A("(only possible while logged in)", "(nur im eingeloggten Zustand möglich)", "(uniquement possible une fois connecté)"),
        ["col.time"] = A("Time", "Zeit", "Heure"),
        ["col.type"] = A("Type", "Typ", "Type"),
        ["col.item"] = A("Item", "Item", "Objet"),
        ["col.qty"] = A("Qty", "Menge", "Qté"),
        ["col.each"] = A("Each", "Stück", "Unité"),
        ["col.total"] = A("Total", "Gesamt", "Total"),
        ["col.char"] = A("Character", "Charakter", "Personnage"),
        ["col.source"] = A("Source", "Quelle", "Source"),

        // ---- Items ----
        ["items.sortBy"] = A("Sort by", "Sortieren nach", "Trier par"),
        ["col.sales"] = A("Sales", "Verkäufe", "Ventes"),
        ["col.revenue"] = A("Revenue", "Umsatz", "CA"),
        ["col.expenses"] = A("Expenses", "Ausgaben", "Dépenses"),
        ["col.avgSale"] = A("Avg. sale", "Ø Verkauf", "Moy. vente"),
        ["col.avgBuy"] = A("Avg. buy", "Ø Einkauf", "Moy. achat"),
        ["col.net"] = A("Net", "Netto", "Net"),

        // ---- Einstellungen ----
        ["section.language"] = A("Language", "Sprache", "Langue"),
        ["lang.label"] = A("Language", "Sprache", "Langue"),
        ["lang.auto"] = A("Automatic (Dalamud/game language)", "Automatisch (Dalamud-/Spielsprache)", "Automatique (langue Dalamud/jeu)"),
        ["section.detection"] = A("Detection", "Erkennung", "Détection"),
        ["chk.chat"] = A("Detect sales from chat", "Verkäufe aus dem Chat erkennen", "Détecter les ventes dans le chat"),
        ["kw.sale"] = A("Words for a sale (separate with ;)", "Wörter für Verkauf (mit ; trennen)", "Mots pour une vente (séparés par ;)"),
        ["name.marketPurchaseBatch"] = A("Combined market purchases", "Zusammengefasste Marktkäufe", "Achats groupés à l'hôtel des ventes"),
        ["section.tracking"] = A("Tracking", "Tracking", "Suivi"),
        ["chk.npc"] = A(
            "Track NPC shop transactions and direct sales to retainers",
            "NPC-Handel und Direktverkäufe an Retainer erfassen",
            "Suivre les transactions chez les PNJ et les ventes directes aux servants"),
        ["chk.repair"] = A("Track repair costs", "Reparaturkosten erfassen", "Suivre les frais de réparation"),
        ["src.Chat"] = A("Chat", "Chat", "Chat"),
        ["src.Manual"] = A("Manual", "Manuell", "Manuel"),
        ["src.NPC"] = A("NPC shop", "NPC-Händler", "Marchand PNJ"),
        ["src.Repair"] = A("Repair", "Reparatur", "Réparation"),
        ["section.chars"] = A("Characters", "Charaktere", "Personnages"),
        ["chars.help"] = A(
            "Remove all stored data of a character (sales, gil history, retainers). The character you are logged in with cannot be removed.",
            "Alle gespeicherten Daten eines Charakters entfernen (Verkäufe, Gil-Verlauf, Retainer). Der Charakter, mit dem du eingeloggt bist, kann nicht entfernt werden.",
            "Supprimer toutes les données enregistrées d'un personnage (ventes, historique des gils, servants). Le personnage connecté ne peut pas être supprimé."),
        ["btn.removeChar"] = A("Remove", "Entfernen", "Supprimer"),
        ["chars.tip"] = A(
            "Ctrl + Shift + click: permanently deletes all data of this character (also with data protection on)",
            "Strg + Umschalt + Klick: löscht alle Daten dieses Charakters endgültig (auch bei aktivem Datenschutz)",
            "Ctrl + Maj + clic : supprime définitivement toutes les données de ce personnage (même avec la protection active)"),
        ["chars.current"] = A("This is the character you are logged in with.", "Das ist der Charakter, mit dem du eingeloggt bist.", "C'est le personnage connecté."),
        ["tip.hideKey"] = A("Hide tooltip while holding", "Tooltip ausblenden, solange gehalten", "Masquer l'info-bulle en maintenant"),
        ["tip.hideKeyHelp"] = A(
            "Hold the chosen key while hovering an item to hide the Gil-Banking tooltip. Command: /gilbanking tooltip switches it on/off.",
            "Beim Überfahren eines Items die gewählte Taste halten, um das Gil-Banking-Tooltip zu verbergen. Befehl: /gilbanking tooltip schaltet es ein/aus.",
            "Maintenez la touche choisie en survolant un objet pour masquer l'info-bulle Gil-Banking. Commande : /gilbanking tooltip l'active/désactive."),
        ["hide.off"] = A("Off", "Aus", "Désactivé"),
        ["hide.ctrl"] = A("Ctrl", "Strg", "Ctrl"),
        ["hide.shift"] = A("Shift", "Umschalt", "Maj"),
        ["hide.ctrlShift"] = A("Ctrl + Shift", "Strg + Umschalt", "Ctrl + Maj"),
        ["debug.gameTip"] = A("Game tooltip:", "Spiel-Tooltip:", "Info-bulle du jeu :"),
        ["chk.hideUntradable"] = A(
            "No tooltip for items that can't be sold on the market board",
            "Kein Tooltip bei Items, die nicht auf dem Marktbrett verkäuflich sind",
            "Pas d'info-bulle pour les objets non vendables à l'hôtel des ventes"),
        ["note.estimated"] = A(
            "Price estimated (split by market price)",
            "Preis geschätzt (Verteilung nach Marktpreis)",
            "Prix estimé (réparti selon le prix du marché)"),
        ["tab.deals"] = A("Deals (Alpha)", "Schnäppchen (Alpha)", "Bonnes affaires (Alpha)"),
        ["deals.alpha"] = A(
            "ALPHA: this feature is still being tested. Results may be incomplete or wrong, and errors can happen. Please don't rely on it yet.",
            "ALPHA: Diese Funktion wird noch getestet. Ergebnisse können unvollständig oder falsch sein, und es kann zu Fehlern kommen. Bitte noch nicht darauf verlassen.",
            "ALPHA : cette fonction est encore en test. Les résultats peuvent être incomplets ou faux, et des erreurs peuvent survenir. Ne vous y fiez pas encore."),
        ["deals.reload"] = A("Reload from Universalis", "Neu von Universalis laden", "Recharger depuis Universalis"),
        ["deals.loading"] = A("Loading …", "Lade …", "Chargement …"),
        ["deals.wait"] = A("Wait {0} s", "Warten {0} s", "Patienter {0} s"),
        ["deals.last"] = A("Last scan: {0}", "Letzter Durchlauf: {0}", "Dernière analyse : {0}"),
        ["deals.noHome"] = A(
            "Home world unknown: log in or set a home world in the settings.",
            "Heimatwelt unbekannt: einloggen oder in den Einstellungen eine Heimatwelt wählen.",
            "Monde d'origine inconnu : connectez-vous ou choisissez-en un dans les paramètres."),
        ["deals.st.collect"] = A("Collecting items …", "Sammle Items …", "Collecte des objets …"),
        ["deals.st.load"] = A("Loading prices for {0} items …", "Lade Preise für {0} Items …", "Chargement des prix de {0} objets …"),
        ["deals.st.none"] = A(
            "No items to check (no sales yet and no recent updates).",
            "Keine Items zu prüfen (noch keine Verkäufe und keine neuen Aktualisierungen).",
            "Aucun objet à vérifier (aucune vente et aucune mise à jour récente)."),
        ["deals.st.done"] = A("{0} deals found.", "{0} Treffer gefunden.", "{0} résultats trouvés."),
        ["deals.st.noDeals"] = A("No deals with the current filters.", "Keine Treffer mit den aktuellen Filtern.", "Aucun résultat avec les filtres actuels."),
        ["deals.st.error"] = A("Error: {0}", "Fehler: {0}", "Erreur : {0}"),
        ["deals.scope"] = A("Search area", "Suchbereich", "Zone de recherche"),
        ["deals.scopeDc"] = A("My data center", "Mein Rechenzentrum", "Mon centre de données"),
        ["deals.scopeEu"] = A("All of Europe", "Ganz Europa", "Toute l'Europe"),
        ["deals.cooldown"] = A("Wait between reloads", "Wartezeit zwischen Abrufen", "Délai entre deux chargements"),
        ["deals.minProfit"] = A("Min. profit per unit", "Min. Gewinn pro Stück", "Bénéfice min. par unité"),
        ["deals.minMargin"] = A("Min. margin (%)", "Min. Marge (%)", "Marge min. (%)"),
        ["deals.minVelocity"] = A("Min. sales per day (home)", "Min. Verkäufe pro Tag (Heimat)", "Ventes min. par jour (origine)"),
        ["deals.useOwn"] = A("Check my own sold items", "Meine verkauften Items prüfen", "Vérifier mes objets vendus"),
        ["deals.useRecent"] = A("Check recently updated items", "Zuletzt aktualisierte Items prüfen", "Vérifier les objets récemment mis à jour"),
        ["deals.hint"] = A(
            "Finds items that are cheaper on another world than on your home world, so you could buy there and resell at home (5 % tax included). Only reads prices from universalis.app, you buy and list by hand. Click an item to copy its name.",
            "Findet Items, die auf einer anderen Welt günstiger sind als auf deiner Heimatwelt, damit du dort kaufen und zuhause weiterverkaufen kannst (inkl. 5 % Steuer). Liest nur Preise von universalis.app, Kaufen und Einstellen machst du selbst. Klick auf ein Item kopiert den Namen.",
            "Trouve les objets moins chers sur un autre monde que sur votre monde d'origine, pour acheter là-bas et revendre chez vous (taxe de 5 % incluse). Lit uniquement les prix de universalis.app, vous achetez et mettez en vente à la main. Cliquer sur un objet copie son nom."),
        ["deals.empty"] = A(
            "No results yet. Click “Reload” to check prices.",
            "Noch keine Ergebnisse. Mit „Neu laden“ die Preise prüfen.",
            "Pas encore de résultats. Cliquez sur « Recharger » pour vérifier les prix."),
        ["deals.copyTip"] = A("Click: copy item name", "Klick: Itemnamen kopieren", "Clic : copier le nom"),
        ["deals.colWorld"] = A("Buy on", "Kaufen auf", "Acheter sur"),
        ["deals.colBuy"] = A("Price × qty", "Preis × Menge", "Prix × qté"),
        ["deals.colHome"] = A("Home price", "Heimatpreis", "Prix d'origine"),
        ["deals.colProfit"] = A("Profit/unit", "Gewinn/Stück", "Bénéfice/unité"),
        ["deals.colMargin"] = A("Margin", "Marge", "Marge"),
        ["deals.colVelocity"] = A("Sales/day", "Verk./Tag", "Ventes/jour"),
        ["deals.colAge"] = A("Updated", "Aktualisiert", "Mis à jour"),
        ["col.details"] = A("Details", "Details", "Détails"),
        ["src.Market"] = A("Market board", "Marktbrett", "Hôtel des ventes"),
        ["src.Other"] = A("Other", "Sonstiges", "Divers"),
        ["src.Teleport"] = A("Teleport", "Teleport", "Téléportation"),
        ["tab.expenses"] = A("Expenses & other", "Ausgaben & Sonstiges", "Dépenses & divers"),
        ["exp.otherIn"] = A("Other income", "Sonstige Einnahme", "Autre revenu"),
        ["exp.otherOut"] = A("Other expense", "Sonstige Ausgabe", "Autre dépense"),
        ["exp.cardRepair"] = A("Repairs", "Reparaturen", "Réparations"),
        ["exp.cardTeleport"] = A("Teleports", "Teleports", "Téléportations"),
        ["exp.cardOut"] = A("Other expenses", "Sonstige Ausgaben", "Autres dépenses"),
        ["exp.cardIn"] = A("Other income", "Sonstige Einnahmen", "Autres revenus"),
        ["exp.count"] = A("{0} entries", "{0} Einträge", "{0} entrées"),
        ["exp.empty"] = A(
            "Nothing recorded in this period yet.",
            "In diesem Zeitraum wurde noch nichts erfasst.",
            "Rien d'enregistré pour cette période."),
        ["exp.hint"] = A(
            "Repairs, teleports, and other gil changes (quests, mail, trades, items …). Moves to and from retainers are excluded. Hover an entry's details for more information. Other gil is excluded from revenue/profit.",
            "Reparaturen, Teleports und sonstige Gil-Änderungen (Quests, Post, Handel, Gegenstände …). Ein- und Auszahlungen bei Retainern zählen nicht. Mehr Infos beim Überfahren der Details. Sonstige Gil zählen nicht zu Umsatz/Gewinn.",
            "Réparations, téléportations et autres variations de gils (quêtes, courrier, échanges, objets …). Les dépôts et retraits chez les servants ne comptent pas. Survolez les détails pour en savoir plus. Les autres gils ne comptent pas dans le chiffre d'affaires/bénéfice."),
        ["chk.market"] = A("Track market board purchases", "Marktbrett-Käufe erfassen", "Suivre les achats à l'hôtel des ventes"),
        ["chk.other"] = A(
            "Track teleports and other gil changes (quests, mail, trades …)",
            "Teleports und sonstige Gil-Änderungen erfassen (Quests, Post, Handel …)",
            "Suivre les téléportations et autres variations de gils (quêtes, courrier, échanges …)"),
        ["home.label"] = A("Home world", "Heimatwelt", "Monde d'origine"),
        ["home.auto"] = A("Automatic (my character's home world)", "Automatisch (Heimatwelt meines Charakters)", "Automatique (monde d'origine de mon personnage)"),
        ["home.help"] = A(
            "Fixed world for the tooltip price comparison. Visiting another world does not change it.",
            "Feste Welt für den Preisvergleich im Tooltip. Ein Besuch auf einer anderen Welt ändert sie nicht.",
            "Monde fixe pour la comparaison des prix. Une visite sur un autre monde ne la modifie pas."),
        ["src.Retainer"] = A("Retainer", "Retainer", "Servant"),
        ["src.SoldToRetainer"] = A("Sold to retainer", "An Retainer verkauft", "Vendu au servant"),
        ["sales.reportedPrice"] = A(
            "Sale notice: {0}. The net payout is split in proportion to the reported prices.",
            "Verkaufsmeldung: {0}. Die Nettoauszahlung wird anteilig nach den gemeldeten Preisen aufgeteilt.",
            "Avis de vente : {0}. Le montant net est réparti au prorata des prix annoncés."),
        ["name.retainer"] = A("Retainer sales", "Retainer-Verkäufe", "Ventes du servant"),
        ["chk.retainer"] = A(
            "Track retainer sales income",
            "Einnahmen der Retainer-Verkäufe erfassen",
            "Suivre les revenus des ventes des servants"),

        // ---- Retainer-Tab ----
        ["tab.retainers"] = A("Retainers", "Retainer", "Servants"),
        ["tab.retainerMarket"] = A("Retainer Market", "Retainer-Markt", "Marché des servants"),
        ["retmarket.active"] = A("Active Listings", "Aktive Angebote", "Offres actives"),
        ["retmarket.history"] = A("Sale History", "Verkaufshistorie", "Historique des ventes"),
        ["retmarket.retainer"] = A("Retainer", "Retainer", "Servant"),
        ["retmarket.world"] = A("World", "Welt", "Monde"),
        ["retmarket.lastScan"] = A("Last scan", "Letzter Scan", "Dernière lecture"),
        ["retmarket.net"] = A("Proceeds", "Erlös", "Recette"),
        ["retmarket.listingCount"] = A("Listings", "Angebote", "Offres"),
        ["retmarket.listedUnits"] = A("Units listed", "Angebotene Stückzahl", "Unités en vente"),
        ["retmarket.askingValue"] = A("Asking value", "Angebotswert", "Valeur affichée"),
        ["retmarket.saleCount"] = A("Itemized sales", "Aufgeschlüsselte Verkäufe", "Ventes détaillées"),
        ["retmarket.soldUnits"] = A("Units sold", "Verkaufte Stückzahl", "Unités vendues"),
        ["retmarket.evidence"] = A("Evidence", "Erkennung", "Source"),
        ["retmarket.notice"] = A("Game notice", "Spielmeldung", "Avis du jeu"),
        ["retmarket.inferred"] = A("Inferred", "Abgeleitet", "Déduite"),
        ["retmarket.unitemized"] = A("Unitemized", "Nicht aufgeschlüsselt", "Non détaillée"),
        ["retmarket.legacy"] = A("Older record", "Älterer Eintrag", "Ancienne entrée"),
        ["retmarket.detected"] = A("Detected {0}", "Erkannt: {0}", "Détectée le {0}"),
        ["retmarket.askingTotal"] = A("Listing total before fees: {0}", "Angebotssumme vor Gebühren: {0}", "Total de l'offre avant frais : {0}"),
        ["retmarket.noScan"] = A("No complete scans yet.", "Noch keine vollständigen Scans.", "Aucune lecture complète."),
        ["retmarket.unscanned"] = A("Not scanned: {0}", "Nicht gescannt: {0}", "Non lus : {0}"),
        ["retmarket.scanHelp"] = A(
            "Select a retainer at the summoning bell to refresh its saved listings. If they don't load, open the sell list.",
            "Wähle einen Retainer an der Rufglocke, um seine gespeicherten Angebote zu aktualisieren. Falls sie nicht laden, öffne die Angebotsliste.",
            "Sélectionnez un servant à la sonnette pour actualiser ses offres. Si elles ne se chargent pas, ouvrez la liste des ventes."),
        ["retmarket.capture"] = A("Capture retainer logs", "Retainer-Protokoll starten", "Capturer les journaux des servants"),
        ["retmarket.captureHelp"] = A(
            "Start retainer capture before opening the summoning bell. Select a retainer, perform the action you want to check, then copy the results.",
            "Starte die Retainer-Aufzeichnung vor dem Öffnen der Rufglocke. Wähle einen Retainer, führe die zu prüfende Aktion aus und kopiere die Ergebnisse.",
            "Démarrez la capture avant d'ouvrir la sonnette. Sélectionnez un servant, effectuez l'action à vérifier, puis copiez les résultats."),
        ["ret.empty"] = A(
            "No retainer data yet – open your summoning bell once so the game loads your retainers.",
            "Noch keine Retainer-Daten – öffne einmal die Rufglocke, damit das Spiel deine Retainer lädt.",
            "Pas encore de données – ouvrez une fois la sonnette pour que le jeu charge vos servants."),
        ["ret.sumIncome"] = A("Income (period)", "Einnahmen (Zeitraum)", "Revenus (période)"),
        ["ret.avg"] = A("Avg. per retainer", "Ø pro Retainer", "Moy. par servant"),
        ["ret.count"] = A("{0} retainers", "{0} Retainer", "{0} servants"),
        ["ret.income"] = A("Income in period: +{0} Gil", "Einnahmen im Zeitraum: +{0} Gil", "Revenus sur la période : +{0} Gil"),
        ["ret.last"] = A("Last income: {0}", "Letzte Einnahme: {0}", "Dernier revenu : {0}"),
        ["ret.none"] = A("No income recorded yet", "Noch keine Einnahmen erfasst", "Aucun revenu enregistré"),

        // ---- Tooltip: Preisquelle ----
        ["scope.label"] = A("Price source", "Preisquelle", "Source des prix"),
        ["scope.world"] = A("My home world", "Meine Heimatwelt", "Mon monde d'origine"),
        ["scope.dc"] = A("My data center", "Mein Rechenzentrum", "Mon centre de données"),
        ["scope.eu"] = A("All of Europe", "Ganz Europa", "Toute l'Europe"),
        ["scope.custom"] = A("Custom …", "Eigene Eingabe …", "Personnalisé …"),
        ["scope.customHelp"] = A(
            "World, data center or region, e.g. Odin, Light or Europe",
            "Welt, Rechenzentrum oder Region, z. B. Odin, Light oder Europe",
            "Monde, centre de données ou région, p. ex. Odin, Light ou Europe"),
        ["chk.compare"] = A(
            "Compare with my home world",
            "Mit meiner Heimatwelt vergleichen",
            "Comparer avec mon monde d'origine"),
        ["tip.home"] = A("Your world ({0})", "Deine Welt ({0})", "Votre monde ({0})"),
        ["tip.homeWorld"] = A("Your home world ({0})", "Deine Heimatwelt ({0})", "Votre monde d'origine ({0})"),
        ["tip.compareFor"] = A("Comparison for {0}", "Vergleich für {0}", "Comparaison pour {0}"),
        ["tip.noneOnHome"] = A(
            "No {0} listings on your home world – you'd be the only seller.",
            "Keine {0}-Angebote auf deiner Heimatwelt – du wärst der Einzige.",
            "Aucune offre {0} sur votre monde d'origine – vous seriez le seul vendeur."),
        ["tip.noneOnHomeAny"] = A(
            "No listings on your home world – you'd be the only seller.",
            "Keine Angebote auf deiner Heimatwelt – du wärst der Einzige.",
            "Aucune offre sur votre monde d'origine – vous seriez le seul vendeur."),
        ["tip.cheaperElsewhere"] = A(
            "Cheaper on {2}: {0} Gil less (-{1}%)",
            "Günstiger auf {2}: {0} Gil weniger (-{1} %)",
            "Moins cher sur {2} : {0} Gil de moins (-{1} %)"),
        ["tip.margin"] = A(
            "Reselling on your home world: about +{0} Gil per unit (before tax)",
            "Weiterverkauf auf deiner Heimatwelt: ca. +{0} Gil pro Stück (vor Steuer)",
            "Revente sur votre monde d'origine : environ +{0} Gil par unité (avant taxe)"),
        ["tip.homeCheapest"] = A(
            "Your home world already has the lowest price.",
            "Deine Heimatwelt hat bereits den niedrigsten Preis.",
            "Votre monde d'origine a déjà le prix le plus bas."),
        ["tip.save"] = A(
            "Save {0} Gil (-{1}%) on {2}",
            "Du sparst {0} Gil (-{1} %) auf {2}",
            "Économisez {0} Gil (-{1} %) sur {2}"),
        ["tip.homeBest"] = A(
            "Your world is already the cheapest.",
            "Deine Welt ist bereits am günstigsten.",
            "Votre monde est déjà le moins cher."),

        // ---- Schutz der Verkaufsdaten ----
        ["chk.protect"] = A(
            "Never delete sales data (protection)",
            "Verkaufsdaten nie löschen (Schutz)",
            "Ne jamais supprimer les données de vente (protection)"),
        ["protect.help"] = A(
            "While on, single entries, removing characters and \"Delete all data\" are disabled, so your sales stay forever. A daily backup (ledger.json.bak) is kept as well.",
            "Solange aktiv, sind Einzellöschen, Charakter entfernen und \"Alle Daten löschen\" gesperrt, deine Verkäufe bleiben dauerhaft erhalten. Zusätzlich gibt es ein tägliches Backup (ledger.json.bak).",
            "Tant que l'option est active, la suppression d'entrées et « Supprimer toutes les données » sont désactivées : vos ventes restent conservées. Une sauvegarde quotidienne (ledger.json.bak) est aussi conservée."),
        ["debug.gil"] = A(
            "Latest gil changes (amount | open windows | hovered item id):",
            "Letzte Gil-Änderungen (Betrag | offene Fenster | Item-ID unter der Maus):",
            "Dernières variations de gils (montant | fenêtres ouvertes | id de l'objet survolé) :"),
        ["slider.gilInterval"] = A("Retainer snapshot check (seconds)", "Retainer-Verlaufsprüfung (Sekunden)", "Vérification du solde des servants (secondes)"),
        ["chk.thin"] = A(
            "Thin out old gil history",
            "Alten Gil-Verlauf ausdünnen",
            "Alléger l'ancien historique des gils"),
        ["thin.help"] = A(
            "Off = the complete gil history is kept forever (the file grows a bit over time). On = after the chosen number of days only one point per day is kept. Sales are never thinned.",
            "Aus = der komplette Gil-Verlauf bleibt für immer erhalten (die Datei wächst dann etwas). An = nach der gewählten Anzahl Tage bleibt nur ein Punkt pro Tag. Verkäufe werden nie ausgedünnt.",
            "Désactivé = tout l'historique des gils est conservé pour toujours (le fichier grossit un peu). Activé = après le nombre de jours choisi, un seul point par jour est conservé. Les ventes ne sont jamais allégées."),
        ["slider.thin"] =A("Thin out history after (days)", "Verlauf ausdünnen nach (Tagen)", "Alléger l'historique après (jours)"),
        ["section.paths"] = A("Storage locations", "Speicherorte", "Emplacements de stockage"),
        ["paths.help"] = A(
            "Leave empty for the default folder. When you pick a new data folder, your current data is copied there; if a ledger.json already exists there, it is loaded instead. Dalamud's small settings file always stays in the Dalamud folder.",
            "Leer lassen = Standardordner. Bei einem neuen Datenordner werden die aktuellen Daten dorthin kopiert; liegt dort schon eine ledger.json, wird diese stattdessen geladen. Die kleine Einstellungsdatei von Dalamud bleibt immer im Dalamud-Ordner.",
            "Laissez vide pour utiliser le dossier par défaut. Avec un nouveau dossier de données, vos données actuelles y sont copiées ; si un ledger.json s'y trouve déjà, il est chargé à la place. Le petit fichier de paramètres de Dalamud reste toujours dans le dossier de Dalamud."),
        ["paths.data"] = A("Data folder (ledger.json)", "Datenordner (ledger.json)", "Dossier de données (ledger.json)"),
        ["paths.export"] = A("Export folder (CSV)", "Exportordner (CSV)", "Dossier d'export (CSV)"),
        ["paths.apply"] = A("Apply", "Übernehmen", "Appliquer"),
        ["paths.reset"] = A("Reset to default", "Auf Standard zurücksetzen", "Rétablir par défaut"),
        ["paths.current"] = A("Current: {0}", "Aktuell: {0}", "Actuel : {0}"),
        ["paths.exports"] = A("Exports: {0}", "Exporte: {0}", "Exports : {0}"),
        ["slider.save"] = A("Save at most every N minutes", "Höchstens alle N Minuten speichern", "Enregistrer au maximum toutes les N minutes"),
        ["save.help"] = A(
            "Data is only written when something changed, in the background, and always on logout/exit. After a game crash at most the last N minutes are lost.",
            "Es wird nur bei Änderungen geschrieben, im Hintergrund und beim Ausloggen/Beenden sowieso. Bei einem Spielabsturz gehen höchstens die Daten der letzten N Minuten verloren.",
            "Les données ne sont écrites qu'en cas de changement, en arrière-plan, et toujours à la déconnexion/fermeture. En cas de plantage du jeu, seules les N dernières minutes sont perdues."),
        ["section.tooltip"] = A("Market price tooltip (Universalis)", "Marktpreis-Tooltip (Universalis)", "Infobulle du prix du marché (Universalis)"),
        ["chk.tooltip"] = A("Show market value when hovering items", "Marktwert beim Hovern über Items anzeigen", "Afficher la valeur marchande au survol des objets"),
        ["chk.dc"] = A("Query the whole data center instead of just your world", "Ganzes Rechenzentrum statt nur eigene Welt abfragen", "Interroger tout le centre de données et pas seulement votre monde"),
        ["slider.delay"] = A("Delay (ms)", "Verzögerung (ms)", "Délai (ms)"),
        ["tip.visibleLines"] = A("Show in item tooltip", "Im Item-Tooltip anzeigen", "Afficher dans l’infobulle de l’objet"),
        ["tip.showAge"] = A("Data age and outdated prices", "Datenalter und veraltete Preise", "Âge des données et prix périmés"),
        ["tip.help"] = A(
            "Prices appear in the game's item tooltip when possible, or in a separate tooltip if they don't fit.",
            "Preise erscheinen nach Möglichkeit im Item-Tooltip des Spiels, sonst in einem separaten Tooltip.",
            "Les prix s’affichent dans l’infobulle du jeu si possible, sinon dans une infobulle séparée."),
        ["section.data"] = A("Data", "Daten", "Données"),
        ["btn.export"] = A("Export as CSV (current character filter)", "Als CSV exportieren (aktueller Charakterfilter)", "Exporter en CSV (filtre de personnage actuel)"),
        ["export.saved"] = A("Saved: {0}", "Gespeichert: {0}", "Enregistré : {0}"),
        ["export.failed"] = A("Export failed: {0}", "Export fehlgeschlagen: {0}", "Échec de l'export : {0}"),
        ["btn.deleteAll"] = A("Delete all data", "Alle Daten löschen", "Supprimer toutes les données"),
        ["deleteAll.tip"] = A(
            "Ctrl + click. Permanently deletes sales, gil history and retainer data.",
            "Strg + Klick. Löscht Verkäufe, Gil-Verlauf und Retainer-Daten unwiderruflich.",
            "Ctrl + clic. Supprime définitivement les ventes, l'historique des gils et les données des servants."),
        ["section.debug"] = A("Troubleshooting", "Fehlersuche", "Dépannage"),
        ["section.reconcile"] = A("Reconcile", "Kontenabgleich", "Rapprochement"),
        ["reconcile.walletAhead"] = A(
            "Wallet ended up {0} gil higher than the ledger accounts for.",
            "Der Gil-Stand liegt {0} Gil über dem Wert, den die Buchungen erklären.",
            "Le solde du personnage dépasse de {0} gils ce que les écritures expliquent."),
        ["reconcile.ledgerAhead"] = A(
            "Wallet ended up {0} gil lower than the ledger accounts for.",
            "Der Gil-Stand liegt {0} Gil unter dem Wert, den die Buchungen erklären.",
            "Le solde du personnage est inférieur de {0} gils à ce que les écritures expliquent."),
        ["reconcile.noDifference"] = A(
            "No difference in the saved data.",
            "Keine Differenz in den gespeicherten Daten.",
            "Aucun écart dans les données enregistrées."),
        ["reconcile.offset"] = A(
            "The character differences cancel out in total.",
            "Die Differenzen der einzelnen Charaktere gleichen sich insgesamt aus.",
            "Les écarts entre les personnages se compensent au total."),
        ["reconcile.measured"] = A(
            "This total covers {0} of {1} characters with enough wallet history to compare.",
            "Die Summe berücksichtigt {0} von {1} Charakteren mit ausreichendem Gil-Verlauf.",
            "Ce total couvre {0} personnages sur {1} dont l’historique permet une comparaison."),
        ["reconcile.empty"] = A("No character data to reconcile.", "Keine Charakterdaten zum Abgleich.", "Aucune donnée de personnage à rapprocher."),
        ["reconcile.difference"] = A("Difference", "Differenz", "Écart"),
        ["reconcile.partial"] = A("Incomplete wallet history", "Unvollständiger Gil-Verlauf", "Historique du solde incomplet"),
        ["reconcile.partialHelp"] = A(
            "Some wallet histories are incomplete. A difference can come from comparing different time spans.",
            "Einige Gil-Verläufe sind unvollständig. Eine Differenz kann entstehen, wenn die verglichenen Zeiträume nicht übereinstimmen.",
            "Certains historiques sont incomplets. Un écart peut venir d’une comparaison entre des périodes différentes."),
        ["reconcile.matchOne"] = A("{0} character shows no difference", "{0} Charakter ohne Differenz", "{0} personnage sans écart"),
        ["reconcile.matchMany"] = A("{0} characters show no difference", "{0} Charaktere ohne Differenz", "{0} personnages sans écart"),
        ["reconcile.viewDetails"] = A("View details", "Details anzeigen", "Voir les détails"),
        ["reconcile.hideDetails"] = A("Hide details", "Details ausblenden", "Masquer les détails"),
        ["reconcile.dailyBaseline"] = A("saved start-of-day balance, {0}", "gespeicherter Tagesanfangswert, {0}", "solde enregistré en début de journée, {0}"),
        ["reconcile.opening"] = A("Opening wallet: {0} gil ({1})", "Anfangsbestand: {0} Gil ({1})", "Solde de départ : {0} gils ({1})"),
        ["reconcile.latest"] = A("Latest wallet: {0} gil ({1})", "Letzter Gil-Stand: {0} Gil ({1})", "Dernier solde : {0} gils ({1})"),
        ["reconcile.walletChange"] = A("Wallet change: {0} gil", "Änderung des Gil-Stands: {0} Gil", "Variation du solde : {0} gils"),
        ["reconcile.recorded"] = A(
            "Recorded income: {0} gil · Expenses: {1} gil · Net: {2} gil",
            "Erfasste Einnahmen: {0} Gil · Ausgaben: {1} Gil · Saldo: {2} Gil",
            "Revenus enregistrés : {0} gils · Dépenses : {1} gils · Solde net : {2} gils"),
        ["reconcile.noWalletHistory"] = A(
            "There aren’t enough wallet observations to measure a change.",
            "Es gibt zu wenige gespeicherte Gil-Stände, um die Änderung zu ermitteln.",
            "Les relevés de solde sont insuffisants pour mesurer une variation."),
        ["reconcile.dailyHelp"] = A(
            "Wallet changes are shown on the day they were observed. A dash means no measurable wallet change for that day.",
            "Änderungen des Gil-Stands erscheinen am Tag ihrer Erfassung. Ein Strich bedeutet, dass an diesem Tag keine Änderung messbar war.",
            "Les variations du solde sont affichées à la date du relevé. Un tiret indique qu’aucune variation n’a pu être mesurée ce jour-là."),
        ["reconcile.day"] = A("Day", "Tag", "Jour"),
        ["src.Adjustment"] = A("Manual adjustment", "Manueller Ausgleich", "Ajustement manuel"),
        ["reconcile.addAdjustment"] = A("Add adjustment", "Ausgleich hinzufügen", "Ajouter un ajustement"),
        ["reconcile.adjustments"] = A("Manual adjustments", "Manuelle Ausgleiche", "Ajustements manuels"),
        ["reconcile.adjustmentAmount"] = A("Amount (gil)", "Betrag (Gil)", "Montant (gils)"),
        ["reconcile.adjustmentPreview"] = A("{0} adjustment · Current difference: {1} gil",
            "Ausgleich ({0}) · Aktuelle Differenz: {1} Gil", "Ajustement ({0}) · Écart actuel : {1} gils"),
        ["reconcile.adjustmentHelp"] = A(
            "This changes the recorded net for that day. It does not change your wallet. Add a note if you know what happened.",
            "Dies ändert den erfassten Saldo für diesen Tag. Dein Gil-Stand bleibt unverändert. Du kannst den Grund als Notiz eintragen.",
            "Le solde net enregistré de ce jour sera ajusté. Votre solde réel ne changera pas. Ajoutez une note si vous connaissez la raison."),
        ["reconcile.adjustmentStale"] = A(
            "The difference changed. Close this dialog and check the updated day before adding an adjustment.",
            "Die Differenz hat sich geändert. Schließe dieses Fenster und prüfe den aktualisierten Tag.",
            "L’écart a changé. Fermez cette fenêtre et vérifiez les valeurs du jour avant d’ajouter un ajustement."),
        ["reconcile.removeAdjustment"] = A("Remove adjustment", "Ausgleich entfernen", "Supprimer l’ajustement"),
        ["reconcile.removeConfirm"] = A("Remove the {0} gil adjustment for {1}?",
            "Den Ausgleich über {0} Gil für {1} entfernen ?", "Supprimer l’ajustement de {0} gils du {1} ?"),
        ["purchaseCapture.start"] = A("Capture purchase logs", "Kaufprotokoll starten", "Capturer les journaux d'achat"),
        ["purchaseCapture.stop"] = A("Stop capture", "Aufzeichnung beenden", "Arrêter la capture"),
        ["purchaseCapture.copy"] = A("Copy capture", "Aufzeichnung kopieren", "Copier la capture"),
        ["purchaseCapture.unmatched"] = A("Copy unmatched purchase details", "Nicht zugeordnete Kaufdetails kopieren", "Copier les détails des achats non rapprochés"),
        ["marketRepair.preview"] = A("Preview unknown purchase repair", "Vorschau: Unbekannte Käufe ergänzen", "Aperçu de la réparation des achats inconnus"),
        ["marketRepair.none"] = A("No unknown Market Board purchases can be matched to saved item logs.",
            "Keine unbekannten Marktbrettkäufe lassen sich gespeicherten Gegenstandsprotokollen zuordnen.",
            "Aucun achat inconnu à l’hôtel des ventes ne correspond aux journaux d’objets enregistrés."),
        ["marketRepair.summary"] = A("Fill in items and quantities for {0} purchases. The recorded cost stays {1} gil.",
            "Gegenstände und Mengen für {0} Käufe ergänzen. Die erfassten Kosten bleiben bei {1} Gil.",
            "Compléter les objets et les quantités de {0} achats. Le coût enregistré reste de {1} gils."),
        ["marketRepair.stale"] = A("Matches changed. Close and reopen the preview before applying.",
            "Die Zuordnungen haben sich geändert. Schließe und öffne die Vorschau erneut.",
            "Les correspondances ont changé. Fermez puis rouvrez l’aperçu avant de l’appliquer."),
        ["marketRepair.apply"] = A("Apply repair", "Reparatur anwenden", "Appliquer la réparation"),
        ["purchaseCapture.active"] = A("Recording: {0} events", "Aufzeichnung läuft: {0} Ereignisse", "Capture en cours : {0} événements"),
        ["purchaseCapture.count"] = A("Captured: {0} events", "Aufgezeichnet: {0} Ereignisse", "Événements capturés : {0}"),
        ["purchaseCapture.help"] = A(
            "Capture lasts up to 90 seconds or 160 events. Attempt an NPC or market board purchase, then copy the game log IDs, parameters, gil changes, and any market transaction error captured.",
            "Die Aufzeichnung endet nach 90 Sekunden oder 160 Ereignissen. Versuche einen Kauf beim NPC oder am Marktbrett und kopiere dann Protokoll-IDs, Parameter, Gil-Änderungen und erfasste Marktfehler.",
            "La capture dure jusqu'à 90 secondes ou 160 événements. Tentez un achat chez un PNJ ou à l'hôtel des ventes, puis copiez les identifiants de journal, les paramètres, les variations de gils et les éventuelles erreurs de transaction."),
        ["tradeCapture.start"] = A("Start trade capture", "Handelsaufzeichnung starten", "Démarrer la capture d’échange"),
        ["payout.directPending"] = A("Waiting briefly for direct-sale and wallet evidence.", "Direktverkauf und Gil-Stand werden abgeglichen.", "Vérification en cours de la vente directe et du solde."),
        ["payout.directOverlap"] = A("This balance increase may overlap a direct sale.", "Dieser Gil-Zuwachs kann einen Direktverkauf enthalten.", "Cette hausse du solde peut inclure une vente directe."),
        ["payout.balanceEvidence"] = A(
            "{0}: {1} gil ({2}) → {3} gil ({4})\nPossible direct sales: {5} gil · Matched: {6} gil",
            "{0}: {1} Gil ({2}) → {3} Gil ({4})\nMögliche Direktverkäufe: {5} Gil · Zugeordnet: {6} Gil",
            "{0} : {1} gils ({2}) → {3} gils ({4})\nVentes directes possibles : {5} gils · Rapprochées : {6} gils"),
        ["payout.copyDirectEvidence"] = A("Copy direct retainer sale evidence", "Direktverkaufsdetails kopieren", "Copier les preuves des ventes directes"),
        ["payout.recentDirectMatches"] = A("Recent direct sales matched to retainer balances", "Letzte mit Gil-Ständen abgeglichene Direktverkäufe", "Ventes directes récentes rapprochées des soldes"),
        ["directRepair.preview"] = A("Preview duplicate retainer payouts", "Vorschau: doppelte Retainer-Auszahlungen", "Aperçu des paiements de servants en double"),
        ["directRepair.none"] = A("No exact matches between manual unknown payouts and recorded direct sales.",
            "Keine eindeutige Übereinstimmung zwischen manuellen unbekannten Auszahlungen und Direktverkäufen.",
            "Aucune correspondance exacte entre les paiements inconnus saisis à la main et les ventes directes."),
        ["directRepair.summary"] = A("Exclude {0} duplicate payouts totaling {1} gil. The original direct sales stay counted.",
            "{0} doppelte Auszahlungen über {1} Gil aus der Summe ausschließen. Die ursprünglichen Direktverkäufe bleiben enthalten.",
            "Exclure {0} paiements en double totalisant {1} gils. Les ventes directes d’origine restent comptabilisées."),
        ["trade.received"] = A("Received {0} gil from {1}", "{0} Gil von {1} erhalten", "{0} gils reçus de {1}"),
        ["trade.sent"] = A("Traded {0} gil to {1}", "{0} Gil an {1} übergeben", "{0} gils remis à {1}"),
        ["tradeCapture.copy"] = A("Copy trade capture", "Handelsaufzeichnung kopieren", "Copier la capture d’échange"),
        ["tradeCapture.help"] = A(
            "Start trade capture, complete one gil trade, then copy the capture. It includes game log IDs and parameters, any players named by the log, the trade partner when available, and signed wallet changes.",
            "Starte die Handelsaufzeichnung, schließe einen Handel mit Gil ab und kopiere die Aufzeichnung. Sie enthält Protokoll-IDs und Parameter, im Protokoll genannte Spieler, den Handelspartner (falls verfügbar) und Gil-Änderungen mit Vorzeichen.",
            "Démarrez la capture, effectuez un échange de gils, puis copiez la capture. Elle contient les identifiants et paramètres du journal, les joueurs cités, le partenaire si disponible et les variations signées du solde."),
        ["chk.debug"] = A("Log system messages containing \"gil\"", "Systemnachrichten mit \"Gil\" mitschreiben", "Enregistrer les messages système contenant « gil »"),
        ["debug.help"] = A(
            "If sales aren't detected: enable this, wait for a sale and check the exact message text. Then enter the matching words above.",
            "Wenn Verkäufe nicht erkannt werden: Option einschalten, einen Verkauf abwarten und prüfen, wie die Meldung genau lautet. Dann die passenden Wörter oben eintragen.",
            "Si les ventes ne sont pas détectées : activez cette option, attendez une vente et vérifiez le texte exact du message. Saisissez ensuite les mots correspondants ci-dessus."),
        ["chat.status"] = A("Chat connection: {0}", "Chat-Anbindung: {0}", "Connexion au chat : {0}"),
        ["chat.notConnected"] = A("not connected", "nicht verbunden", "non connecté"),
        ["chat.connected"] = A("connected ({0})", "verbunden ({0})", "connecté ({0})"),
        ["chat.noEvent"] = A("no matching chat event found", "kein passendes Chat-Event gefunden", "aucun événement de chat compatible trouvé"),
        ["chat.error"] = A("error while connecting: {0}", "Fehler beim Verbinden: {0}", "erreur de connexion : {0}"),

        // ---- Meldungen ----
        ["err.pathRooted"] = A(
            "Please enter a full path (e.g. D:\\Data\\GilBanking).",
            "Bitte einen vollständigen Pfad angeben (z. B. D:\\Daten\\GilBanking).",
            "Veuillez saisir un chemin complet (p. ex. D:\\Donnees\\GilBanking)."),
        ["err.dataFolder"] = A("Data folder not usable: {0}", "Datenordner nicht nutzbar: {0}", "Dossier de données inutilisable : {0}"),
        ["err.exportRooted"] = A(
            "Export folder: please enter a full path.",
            "Exportordner: Bitte einen vollständigen Pfad angeben.",
            "Dossier d'export : veuillez saisir un chemin complet."),
        ["msg.loaded"] = A("Existing data in the new folder was loaded.", "Bestehende Daten im neuen Ordner wurden geladen.", "Les données existantes du nouveau dossier ont été chargées."),
        ["msg.written"] = A("Data was written to the new folder.", "Daten wurden in den neuen Ordner geschrieben.", "Les données ont été écrites dans le nouveau dossier."),
        ["msg.applied"] = A("Applied.", "Übernommen.", "Appliqué."),
        ["csv.header"] = A(
            "Time;Type;Item;HQ;Qty;UnitPrice;Total;Character;Source;Note",
            "Zeit;Typ;Item;HQ;Menge;Stueckpreis;Gesamt;Charakter;Quelle;Notiz",
            "Heure;Type;Objet;HQ;Qte;PrixUnitaire;Total;Personnage;Source;Note"),

        // ---- Item-Tooltip ----
        ["tip.notTradable"] = A("Not tradable", "Nicht handelbar", "Non échangeable"),
        ["tip.notTradableSub"] = A(
            "Cannot be sold on the market board.",
            "Kann nicht auf dem Marktbrett verkauft werden.",
            "Ne peut pas être vendu sur le tableau du marché."),
        ["tip.npc"] = A("NPC sell price: {0} Gil", "NPC-Verkaufspreis: {0} Gil", "Prix de vente PNJ : {0} Gil"),
        ["tip.notLoggedIn"] = A("Not logged in – no price available.", "Nicht eingeloggt – kein Preis abrufbar.", "Non connecté – prix indisponible."),
        ["tip.loading"] = A("Loading market prices ({0}) …", "Lade Marktpreise ({0}) …", "Chargement des prix ({0}) …"),
        ["tip.unreachable"] = A("Universalis unreachable", "Universalis nicht erreichbar", "Universalis injoignable"),
        ["tip.noData"] = A("No market data for {0}.", "Keine Marktdaten für {0}.", "Aucune donnée de marché pour {0}."),
        ["tip.noData2"] = A(
            "Nobody has listed or uploaded this item recently.",
            "Niemand hat dieses Item aktuell gelistet oder hochgeladen.",
            "Personne n'a listé cet objet ni envoyé de données récemment."),
        ["tip.board"] = A("Market board · {0}", "Marktbrett · {0}", "Tableau du marché · {0}"),
        ["tip.minNq"] = A("Lowest price (NQ)", "Niedrigster Preis (NQ)", "Prix le plus bas (NQ)"),
        ["tip.minHq"] = A("Lowest price (HQ)", "Niedrigster Preis (HQ)", "Prix le plus bas (HQ)"),
        ["tip.minHoveredQuality"] = A("Lowest price for hovered quality", "Niedrigster Preis für die Qualität beim Überfahren", "Prix le plus bas pour la qualité survolée"),
        ["tip.minOtherQuality"] = A("Lowest price for other quality", "Niedrigster Preis für die andere Qualität", "Prix le plus bas pour l’autre qualité"),
        ["tip.cheapest"] = A("Cheapest listing", "Günstigstes Angebot", "Offre la moins chère"),
        ["tip.avgCur"] = A("Avg. currently listed", "Ø aktuell gelistet", "Moy. actuellement en vente"),
        ["tip.avgSold"] = A("Avg. sale price", "Ø Verkaufspreis", "Prix moyen de vente"),
        ["tip.velocity"] = A("Sales per day", "Verkäufe pro Tag", "Ventes par jour"),
        ["tip.updated"] = A("Last updated: {0}", "Zuletzt aktualisiert: {0}", "Dernière mise à jour : {0}"),
        ["tip.ownAvg"] = A("Your avg. sale", "Dein Ø Verkauf", "Votre moy. de vente"),
        ["tip.ownAvgCharacter"] = A("Characters", "Charaktere", "Personnages"),
        ["tip.ownAvgAllCharacters"] = A("All characters", "Alle Charaktere", "Tous les personnages"),
        ["tip.ownAvgCurrentCharacter"] = A("Current character", "Aktueller Charakter", "Personnage actuel"),
        ["tip.ownAvgPeriod"] = A("Period", "Zeitraum", "Période"),
        ["tip.ownAvgDisplayedPeriod"] = A("Displayed period", "Angezeigter Zeitraum", "Période affichée"),
        ["tip.source"] = A("Data: universalis.app", "Daten: universalis.app", "Données : universalis.app"),
        // ---- 0.0.0.9: Watchlist, Offline-Cache, selbst gelesene Marktdaten ----
        ["tip.stale"] = A(
            "Offline data from {0} (Universalis unreachable)",
            "Offline-Daten von {0} (Universalis nicht erreichbar)",
            "Données hors ligne de {0} (Universalis injoignable)"),
        ["tip.own"] = A("Market board (your last view)", "Marktbrett (zuletzt gesehen)", "Tableau des ventes (dernière consultation)"),
        ["tip.ownNewer"] = A("{0} – newer than Universalis (Alpha)", "{0} – neuer als Universalis (Alpha)", "{0} – plus récent qu'Universalis (Alpha)"),
        ["tip.ownOlder"] = A("{0} – older than Universalis (Alpha)", "{0} – älter als Universalis (Alpha)", "{0} – plus ancien qu'Universalis (Alpha)"),

        ["watch.title"] = A("Watchlist", "Watchlist", "Liste de suivi"),
        ["watch.help"] = A(
            "Items you hope to find cheaply. They are checked on every reload (same cooldown). Green = at or below your wish price.",
            "Items, die du günstig bekommen willst. Sie werden bei jedem Neuladen mitgeprüft (gleiche Wartezeit). Grün = auf oder unter deinem Wunschpreis.",
            "Objets que vous espérez trouver à bas prix. Vérifiés à chaque rechargement (même délai). Vert = au prix souhaité ou moins."),
        ["watch.search"] = A("Item name", "Item-Name", "Nom de l'objet"),
        ["watch.noResults"] = A("No tradable item found.", "Kein handelbares Item gefunden.", "Aucun objet échangeable trouvé."),
        ["watch.wish"] = A("Wish price (Gil, per piece)", "Wunschpreis (Gil, pro Stück)", "Prix souhaité (Gil, par pièce)"),
        ["watch.add"] = A("Add", "Hinzufügen", "Ajouter"),
        ["watch.pick"] = A("Selected: {0}", "Ausgewählt: {0}", "Sélectionné : {0}"),
        ["watch.empty"] = A("The watchlist is empty.", "Die Watchlist ist leer.", "La liste de suivi est vide."),
        ["watch.notScanned"] = A("not scanned yet", "noch nicht geprüft", "pas encore vérifié"),
        ["watch.noListing"] = A("no listing", "kein Angebot", "aucune offre"),
        ["watch.colWish"] = A("Wish", "Wunsch", "Souhait"),
        ["watch.remove"] = A("Remove", "Entfernen", "Retirer"),
        ["q.any"] = A("any quality", "egal", "peu importe"),
        ["q.nq"] = A("NQ only", "nur NQ", "NQ seulement"),
        ["q.hq"] = A("HQ only", "nur HQ", "HQ seulement"),

        ["section.market"] = A("Market data & storage", "Marktdaten & Speicherorte", "Données de marché & stockage"),
        ["market.help"] = A(
            "Everything below is stored in folders you choose (empty = plugin config folder). Data can get large, so a data drive is fine.",
            "Alles hier wird in Ordnern gespeichert, die du wählst (leer = Konfigurationsordner des Plugins). Die Daten können groß werden, ein Datenlaufwerk ist völlig okay.",
            "Tout ce qui suit est stocké dans les dossiers de votre choix (vide = dossier de configuration du plugin). Les données peuvent devenir volumineuses."),
        ["cache.enable"] = A("Keep an offline copy of Universalis prices", "Offline-Kopie der Universalis-Preise behalten", "Garder une copie hors ligne des prix Universalis"),
        ["cache.help"] = A(
            "If Universalis is down, the last saved prices are shown and marked as outdated.",
            "Ist Universalis nicht erreichbar, werden die zuletzt gespeicherten Preise gezeigt und als veraltet markiert.",
            "Si Universalis est injoignable, les derniers prix enregistrés sont affichés et marqués comme périmés."),
        ["cache.days"] = A("Keep prices for (days)", "Preise behalten (Tage)", "Conserver les prix (jours)"),
        ["cache.path"] = A("Folder for the price cache", "Ordner für den Preis-Cache", "Dossier du cache des prix"),
        ["cache.info"] = A("{0} prices saved · file: {1}", "{0} Preise gespeichert · Datei: {1}", "{0} prix enregistrés · fichier : {1}"),
        ["cache.clear"] = A("Clear price cache", "Preis-Cache leeren", "Vider le cache des prix"),

        ["local.enable"] = A("Read market board prices myself (Alpha)", "Marktbrett-Preise selbst mitlesen (Alpha)", "Lire moi-même les prix du tableau (Alpha)"),
        ["local.help"] = A(
            "While you browse a market board search, the plugin reads the visible price list and stores the lowest price with a time stamp. Nothing is clicked or uploaded. The tooltip then shows whether your own observation is newer than Universalis. Works best when results are sorted by price (ascending).",
            "Während du am Marktbrett eine Suche ansiehst, liest das Plugin die sichtbare Preisliste und speichert den niedrigsten Preis mit Zeitstempel. Es wird nichts angeklickt und nichts hochgeladen. Das Tooltip zeigt dann, ob deine eigene Beobachtung neuer ist als Universalis. Funktioniert am besten, wenn die Ergebnisse nach Preis (aufsteigend) sortiert sind.",
            "Pendant que vous consultez une recherche du tableau, le plugin lit la liste des prix visible et enregistre le prix le plus bas avec l'heure. Rien n'est cliqué ni envoyé. L'infobulle indique si votre observation est plus récente qu'Universalis. Fonctionne mieux avec un tri par prix croissant."),
        ["local.tip"] = A(
            "Tip: also run the official Universalis plugin. It uploads what you see, so Universalis gets fresher data for everyone (including this plugin's price tooltip). Gil-Banking itself never uploads anything.",
            "Tipp: lass zusätzlich das offizielle Universalis-Plugin laufen. Es lädt auf, was du siehst, dadurch hat Universalis frischere Daten für alle (auch für das Preis-Tooltip dieses Plugins). Gil-Banking selbst lädt nichts hoch.",
            "Astuce : utilisez aussi le plugin officiel Universalis. Il envoie ce que vous voyez, ce qui donne des données plus fraîches à tous (y compris l'infobulle de ce plugin). Gil-Banking n'envoie rien lui-même."),
        ["local.days"] = A("Keep own observations for (days)", "Eigene Beobachtungen behalten (Tage)", "Conserver mes observations (jours)"),
        ["local.path"] = A("Folder for own market data", "Ordner für eigene Marktdaten", "Dossier des données de marché perso"),
        ["local.info"] = A("{0} observations saved · file: {1}", "{0} Beobachtungen gespeichert · Datei: {1}", "{0} observations enregistrées · fichier : {1}"),
        ["local.clear"] = A("Clear own market data", "Eigene Marktdaten leeren", "Vider mes données de marché"),
        ["local.status"] = A("Status: {0}", "Status: {0}", "État : {0}"),
        ["local.st.closed"] = A("market board list not open", "Marktbrett-Liste nicht geöffnet", "liste du tableau non ouverte"),
        ["local.st.noItem"] = A("item not recognised in the window", "Item im Fenster nicht erkannt", "objet non reconnu dans la fenêtre"),
        ["local.st.noRows"] = A("no usable rows ({0} candidates)", "keine brauchbaren Zeilen ({0} Kandidaten)", "aucune ligne exploitable ({0} candidats)"),
        ["local.st.notSorted"] = A("not sorted by price – ignored", "nicht nach Preis sortiert – ignoriert", "pas trié par prix – ignoré"),
        ["local.st.ok"] = A("reading {0} ({1} listings)", "lese {0} ({1} Angebote)", "lecture de {0} ({1} offres)"),
        ["local.debug"] = A("Show what was read from the window", "Zeigen, was aus dem Fenster gelesen wurde", "Afficher ce qui est lu dans la fenêtre"),
        ["store.applied"] = A("Folder applied.", "Ordner übernommen.", "Dossier appliqué."),
        ["store.current"] = A("Current folder: {0}", "Aktueller Ordner: {0}", "Dossier actuel : {0}"),

        ["chars.protected"] = A(
            "Protected: turn off \"Never delete sales data (protection)\" below to remove a character.",
            "Geschützt: Schalte unten \"Verkaufsdaten nie löschen (Schutz)\" aus, um einen Charakter zu entfernen.",
            "Protégé : désactivez plus bas « Ne jamais supprimer les données de vente (protection) » pour retirer un personnage."),
        ["name.unresolved"] = A("not itemised yet", "noch nicht aufgeschlüsselt", "pas encore détaillé"),
        ["payout.edit"] = A("Itemize payout…", "Auszahlung aufschlüsseln…", "Détailler le versement…"),
        ["payout.copyDetails"] = A("Copy matching details", "Zuordnungsdetails kopieren", "Copier les détails de correspondance"),
        ["payout.manual"] = A("Manually itemized", "Manuell aufgeschlüsselt", "Détaillé manuellement"),
        ["payout.noBaseline"] = A("No listing was saved before this payout.", "Vor dieser Auszahlung wurde kein Angebot gespeichert.", "Aucune offre n’a été enregistrée avant ce versement."),
        ["payout.waiting"] = A("No complete listing update was available to match this payout.", "Keine vollständige Angebotsaktualisierung zur Zuordnung verfügbar.", "Aucune mise à jour complète des offres ne permet d’associer ce versement."),
        ["payout.noMatch"] = A("No saved listing change matched this amount.", "Keine gespeicherte Angebotsänderung passt zu diesem Betrag.", "Aucun changement d’offre enregistré ne correspond à ce montant."),
        ["payout.ambiguous"] = A("More than one sale match was possible.", "Mehr als eine Verkaufszuordnung war möglich.", "Plusieurs correspondances de vente étaient possibles."),
        ["payout.unknown"] = A("No matching reason was recorded for this older payout.", "Für diese ältere Auszahlung wurde kein Grund gespeichert.", "Aucun motif n’a été enregistré pour cet ancien versement."),
        ["payout.rightClick"] = A("Right-click the item to itemize this payout.", "Rechtsklick auf das Item, um die Auszahlung aufzuschlüsseln.", "Faites un clic droit sur l’objet pour détailler ce versement."),
        ["payout.excluded"] = A("This {0}-gil entry may overlap a recorded sale and is excluded from totals.",
            "Dieser Eintrag über {0} Gil könnte einem erfassten Verkauf entsprechen und wird nicht summiert.",
            "Cette entrée de {0} gils pourrait correspondre à une vente enregistrée et est exclue des totaux."),
        ["payout.total"] = A("{0} · Net payout: {1} gil", "{0} · Nettoauszahlung: {1} Gil", "{0} · Versement net : {1} gils"),
        ["payout.instructions"] = A("Enter the sold items and their net amounts. The total must match the payout.", "Gib die verkauften Items und ihre Nettobeträge ein. Die Summe muss der Auszahlung entsprechen.", "Saisissez les objets vendus et leurs montants nets. Le total doit correspondre au versement."),
        ["payout.add"] = A("Add item", "Item hinzufügen", "Ajouter un objet"),
        ["payout.remaining"] = A("Remaining: {0} gil", "Verbleibend: {0} Gil", "Restant : {0} gils"),
        ["payout.changed"] = A("This payout changed while you were editing it.", "Diese Auszahlung wurde während der Bearbeitung geändert.", "Ce versement a changé pendant la modification."),
        ["payout.save"] = A("Save itemization", "Aufschlüsselung speichern", "Enregistrer le détail"),
        ["payout.cancel"] = A("Cancel", "Abbrechen", "Annuler"),
        ["sales.unresolved"] = A(
            "{0} retainer payouts are unitemized. Right-click an unitemized item to resolve it.",
            "{0} Retainer-Auszahlungen sind nicht aufgeschlüsselt. Rechtsklick auf ein nicht aufgeschlüsseltes Item, um es zu bearbeiten.",
            "{0} versements de servants ne sont pas détaillés. Faites un clic droit sur un objet non détaillé pour le modifier."),
        ["tip.httpError"] = A("Universalis error ({0})", "Universalis-Fehler ({0})", "Erreur Universalis ({0})"),
        ["tip.updatedOld"] = A("Outdated: last upload {0}", "Veraltet: letzter Upload {0}", "Périmé : dernier envoi {0}"),
        ["deals.colNote"] = A("Note", "Hinweis", "Remarque"),
        ["deals.check"] = A("check", "prüfen", "vérifier"),
        ["deals.homeMin"] = A("Home price = lowest listing on your home world", "Heimatpreis = günstigstes Angebot auf deiner Heimatwelt", "Prix = offre la moins chère sur votre monde"),
        ["deals.homeAvg"] = A("Home price = average sale price (\u00d8), no listing on your home world", "Heimatpreis = Durchschnitt der Verkäufe (\u00d8), kein Angebot auf deiner Heimatwelt", "Prix = moyenne des ventes (\u00d8), aucune offre sur votre monde"),
        ["deals.homeCapped"] = A("Home price (~) limited to 125 % of the average sale price, the lowest listing was much higher", "Heimatpreis (~) auf 125 % des Verkaufs-Durchschnitts begrenzt, das günstigste Angebot lag deutlich darüber", "Prix (~) limité à 125 % de la moyenne des ventes, l'offre la moins chère était bien plus haute"),
        ["deals.flag.unusual"] = A("Unusually high margin or very cheap compared to the home average: check before buying", "Ungewöhnlich hohe Marge oder sehr billig gegenüber dem Heimat-Durchschnitt: vor dem Kauf prüfen", "Marge très élevée ou très bon marché par rapport à la moyenne : à vérifier avant d'acheter"),
        ["deals.flag.capped"] = A("Home price was capped (lowest home listing far above average)", "Heimatpreis wurde begrenzt (günstigstes Heimat-Angebot weit über dem Durchschnitt)", "Prix limité (offre la moins chère bien au-dessus de la moyenne)"),
        ["deals.flag.noAvg"] = A("No average sale price on your home world: hardly any sales", "Kein Verkaufs-Durchschnitt auf deiner Heimatwelt: kaum Verkäufe", "Pas de prix moyen sur votre monde : presque aucune vente"),
        ["age.now"] = A("just now", "gerade eben", "à l'instant"),
        ["age.min"] = A("{0} min ago", "vor {0} Min.", "il y a {0} min"),
        ["age.hour"] = A("{0} h ago", "vor {0} Std.", "il y a {0} h"),
        ["age.day"] = A("{0} days ago", "vor {0} Tagen", "il y a {0} j"),
    };

    /// <summary>0 = en, 1 = de, 2 = fr.</summary>
    public static int Index { get; private set; }

    public static CultureInfo Culture { get; private set; } = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>
    /// setting: 0 = automatisch (Dalamud-Sprache), 1 = Englisch, 2 = Deutsch, 3 = Französisch.
    /// uiLanguage: Sprachcode von Dalamud (z. B. "de", "fr", "en").
    /// </summary>
    public static void Update(int setting, string? uiLanguage)
    {
        int idx;
        if (setting >= 1 && setting <= 3)
        {
            idx = setting - 1;
        }
        else
        {
            var code = (uiLanguage ?? "en").Trim().ToLowerInvariant();
            idx = code.StartsWith("de") ? German : code.StartsWith("fr") ? French : English;
        }

        if (idx == Index && Culture.Name != "") return;
        Index = idx;
        try
        {
            Culture = CultureInfo.GetCultureInfo(idx switch { German => "de-DE", French => "fr-FR", _ => "en-GB" });
        }
        catch
        {
            Culture = CultureInfo.InvariantCulture;
        }
    }

    public static string T(string key) =>
        Table.TryGetValue(key, out var a) ? a[Index] : key;

    public static string F(string key, params object[] args) =>
        string.Format(Culture, T(key), args);

    /// <summary>Anzeigename eines Eintrags; "@repair" ist die Markierung für Reparaturkosten.</summary>
    public static string ItemName(string? name) =>
        string.IsNullOrEmpty(name) ? T("unknown.item")
        : name == SpecialItems.Repair ? T("src.Repair")
        : name == SpecialItems.Teleport ? T("src.Teleport")
        : name == SpecialItems.Other ? T("src.Other")
        : name == SpecialItems.Adjustment ? T("src.Adjustment")
        : name == SpecialItems.MarketPurchaseBatch ? T("name.marketPurchaseBatch")
        : SpecialItems.IsRetainerLump(name) ? $"{T("name.retainer")}: {SpecialItems.RetainerNameOf(name)} ({T("name.unresolved")})"
        : name;

    /// <summary>Wie lange etwas her ist, z. B. "vor 5 Min.".</summary>
    public static string Age(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalMinutes < 1) return T("age.now");
        if (d.TotalHours < 1) return F("age.min", (int)d.TotalMinutes);
        if (d.TotalDays < 1) return F("age.hour", (int)d.TotalHours);
        return F("age.day", (int)d.TotalDays);
    }

    /// <summary>Anzeigename der Quelle eines Eintrags (Chat, Manual, NPC, Repair); Unbekanntes wird unverändert gezeigt.</summary>
    public static string Source(string? source) =>
        !string.IsNullOrEmpty(source) && Table.ContainsKey("src." + source) ? T("src." + source) : source ?? "";
}
