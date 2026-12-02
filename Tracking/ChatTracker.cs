using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.RegularExpressions;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Lumina.Excel.Sheets;

namespace GilBanking.Tracking;

/// <summary>
/// Liest Systemnachrichten mit und erkennt Verkäufe/Einkäufe. Rein passiv:
/// es wird nur mitgelesen, nichts gesendet oder ausgelöst.
///
/// Die IChatGui-Events haben sich zwischen Dalamud-Versionen in der Signatur geändert
/// (mal type/timestamp/sender/message, mal ein einzelnes Nachrichten-Objekt). Damit der Code
/// mit beiden kompiliert und läuft, wird der Handler zur Laufzeit passend zum Event gebaut.
/// </summary>
public sealed class ChatTracker : IDisposable
{
    private static readonly Regex GilRegex = new(
        @"(\d[\d.,   ]*)\s*(?:gil|ギル)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private const string SaleNumber = @"[0-9]+(?:[.,   ][0-9]{3})*";
    private static readonly Regex BuybackNotice = new(
        $@"^\s*You buy back (?:(?<qty>{SaleNumber})\s+|an?\s+)(?<item>.+?)\s+for\s+(?<gil>{SaleNumber})\s+gil\.\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex PlainRetainerSale = new(
        $@"^\s*You sold (?<qty>{SaleNumber}) (?<item>.+?) for\s*(?:{(char)SeIconChar.Gil}\s*)?(?<gil>{SaleNumber})(?:\s+gil)?[.!]?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EnglishMarketSale = new(
        $@"^\s*(?:the\s+)?(?:(?<qty>{SaleNumber})\s+|an?\s+)?(?<item>.+?)\s+you put up for sale in .+? markets? (?:has|have) sold for",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex RetainerSaleAmount = new(
        $@"(?:{(char)SeIconChar.Gil}\s*(?<gil>{SaleNumber})|(?<gil>{SaleNumber})\s*(?:gil\b|ギル))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex QuantityBeforeItem = new($@"(?<qty>{SaleNumber})\s+[\p{{Co}}\s]*$");
    private static readonly Regex QuantityAfterItem = new($@"^\s*[\p{{Co}}\s]*[x×]\s*(?<qty>{SaleNumber})");

    private readonly IChatGui chat;
    private readonly IDataManager data;
    private readonly Ledger ledger;
    private readonly Configuration config;
    private readonly Func<string?> characterKey;

    private readonly object recentLock = new();
    private readonly List<string> recent = new();

    private EventInfo? evt;
    private Delegate? handler;

    private string lastKey = "";
    private DateTime lastTime = DateTime.MinValue;

    private string statusKey = "chat.notConnected";
    private string statusArg = "";

    public string Status => L.F(statusKey, statusArg);

    public ChatTracker(IChatGui chat, IDataManager data, Ledger ledger, Configuration config, Func<string?> characterKey)
    {
        this.chat = chat;
        this.data = data;
        this.ledger = ledger;
        this.config = config;
        this.characterKey = characterKey;
        Subscribe();
    }

    public List<string> Recent()
    {
        lock (recentLock) return recent.ToList();
    }

    // ---------- Event-Anbindung ----------

    private void Subscribe()
    {
        try
        {
            foreach (var name in new[] { "ChatMessageUnhandled", "ChatMessage" })
            {
                var e = typeof(IChatGui).GetEvent(name);
                if (e?.EventHandlerType == null) continue;

                var invoke = e.EventHandlerType.GetMethod("Invoke")!;
                var ps = invoke.GetParameters()
                    .Select(p => Expression.Parameter(p.ParameterType, p.Name))
                    .ToArray();

                var dispatch = typeof(ChatTracker).GetMethod(nameof(Dispatch), BindingFlags.Instance | BindingFlags.NonPublic)!;
                var boxed = Expression.NewArrayInit(
                    typeof(object),
                    ps.Select(p => (Expression)Expression.Convert(p, typeof(object))));
                var body = Expression.Call(Expression.Constant(this), dispatch, boxed);
                handler = Expression.Lambda(e.EventHandlerType, body, ps).Compile();

                e.AddEventHandler(chat, handler);
                evt = e;
                statusKey = "chat.connected";
                statusArg = name;
                return;
            }
            statusKey = "chat.noEvent";
            Plugin.Log.Warning("GilBanking: kein passendes IChatGui-Event gefunden.");
        }
        catch (Exception ex)
        {
            statusKey = "chat.error";
            statusArg = ex.Message;
            Plugin.Log.Error(ex, "GilBanking: Chat-Event konnte nicht abonniert werden.");
        }
    }

    /// <summary>Wird von jedem Chat-Event aufgerufen, egal welche Signatur es hat.</summary>
    private void Dispatch(object?[] args)
    {
        if (!config.TrackNpcShop && !config.TrackChatSales && !config.TrackRetainerSales && !config.DebugChat) return;

        try
        {
            XivChatType? type = null;
            var strings = new List<SeString>();

            foreach (var a in args)
            {
                switch (a)
                {
                    case XivChatType t:
                        type ??= t;
                        break;
                    case SeString s:
                        strings.Add(s);
                        break;
                    case null:
                    case bool:
                    case int:
                        break;
                    default:
                        // Neues API: ein einzelnes Nachrichten-Objekt mit Eigenschaften.
                        ReadMessageObject(a, ref type, strings);
                        break;
                }
            }

            if (type == null || strings.Count == 0) return;

            // Bei (type, ts, sender, message) ist die Nachricht der letzte String.
            var message = strings[^1];
            Handle(type.Value, message);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Fehler beim Auswerten einer Chatnachricht.");
        }
    }

    private static void ReadMessageObject(object obj, ref XivChatType? type, List<SeString> strings)
    {
        if (obj is IChatMessage chatMessage)
        {
            type ??= chatMessage.LogKind;
            strings.Add(chatMessage.OriginalMessage.ToDalamudString());
            return;
        }

        var t = obj.GetType();
        foreach (var propName in new[] { "LogKind", "Type" })
        {
            if (t.GetProperty(propName)?.GetValue(obj) is XivChatType ct)
            {
                type ??= ct;
                break;
            }
        }
        if (t.GetProperty("Message")?.GetValue(obj) is SeString msg)
            strings.Add(msg);
    }

    // ---------- Auswertung ----------

    private void Handle(XivChatType type, SeString message)
    {
        var text = message.TextValue;
        if (config.TrackNpcShop && (type is XivChatType.SystemMessage or XivChatType.Notice) &&
            BuybackNotice.Match(text) is { Success: true } buyback)
        {
            ObserveBuyback(message, buyback);
            return;
        }

        var saleText = PlainRetainerSale.IsMatch(text) || EnglishMarketSale.IsMatch(text);
        var chatType = (int)type;
        var playerChat = chatType is >= 10 and <= 37 or >= 101 and <= 107;
        var marketNotice = type == XivChatType.RetainerSale || (!playerChat &&
            (saleText || text.TrimStart().StartsWith("You sold ", StringComparison.OrdinalIgnoreCase)));
        if (marketNotice)
            SaleNoticeObserved?.Invoke($"CHAT type={type} ({(int)type}) text={text}");

        if (type == XivChatType.RetainerSale ||
            ((type == XivChatType.SystemMessage || type == XivChatType.Notice) && saleText))
        {
            if (config.TrackRetainerSales) HandleRetainerSale(message, text);
            return;
        }

        if (!config.TrackChatSales && !config.DebugChat) return;

        var m = GilRegex.Match(text);
        if (!m.Success) return;

        // Meldungen mit Gil (außer Spieler-Chat) merken, um sonstige Gil-Einnahmen damit zu beschriften.
        if (!playerChat)
            GilMessages.Add(text);

        // Marktbrett-Meldungen kommen als Systemnachrichten; Echo erlaubt Tests mit /echo.
        if (type != XivChatType.SystemMessage && type != XivChatType.Notice && type != XivChatType.Echo)
            return;

        if (config.DebugChat)
        {
            lock (recentLock)
            {
                recent.Insert(0, $"[{type}] {text}");
                if (recent.Count > 30) recent.RemoveAt(recent.Count - 1);
            }
        }

        if (!config.TrackChatSales) return;

        if (!ContainsAny(text.ToLowerInvariant(), config.SaleKeywords)) return;

        var digits = new string(m.Groups[1].Value.Where(char.IsDigit).ToArray());
        if (!long.TryParse(digits, out var gil) || gil <= 0) return;

        uint itemId = 0;
        var hq = false;
        var name = "";
        var payload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
        if (payload != null)
        {
            var id = payload.ItemId;
            if (id > 1_000_000) { id -= 1_000_000; hq = true; }
            else if (id > 500_000) id -= 500_000;
            itemId = id;
            hq |= payload.IsHQ;

            var sheet = data.GetExcelSheet<Item>();
            if (sheet != null && sheet.TryGetRow(itemId, out var row))
                name = row.Name.ToString();
        }

        // Menge: die Zahl direkt vor dem Item-Namen ("Du hast 2 ▷ Item für 434 Gil verkauft").
        var quantity = 1;
        if (name.Length > 0)
        {
            var qm = Regex.Match(text, @"(\d[\d.,]*)[^\w\d]{0,4}" + Regex.Escape(name));
            if (qm.Success)
            {
                var qd = new string(qm.Groups[1].Value.Where(char.IsDigit).ToArray());
                if (int.TryParse(qd, out var q) && q > 0) quantity = q;
            }
        }

        // Doppelte Meldungen innerhalb kurzer Zeit ignorieren.
        var dedupe = $"{itemId}|{gil}";
        var now = DateTime.UtcNow;
        if (dedupe == lastKey && (now - lastTime).TotalSeconds < 2) return;
        lastKey = dedupe;
        lastTime = now;

        ledger.AddEntry(new LedgerEntry
        {
            Kind = EntryKind.Sale,
            ItemId = itemId,
            ItemName = name,
            IsHq = hq,
            Quantity = quantity,
            TotalGil = gil,
            Character = characterKey() ?? L.T("unknown.char"),
            Source = EntrySources.Chat,
        });
    }

    internal event Action<string>? SaleNoticeObserved;
    internal event Action<LedgerEntry>? BuybackObserved;

    private void ObserveBuyback(SeString message, Match match)
    {
        var character = characterKey();
        if (character == null || !TryReadSaleNumber(match.Groups["gil"].Value, out var gil) || gil <= 0) return;
        var quantity = 1;
        if (match.Groups["qty"].Success)
        {
            if (!TryReadSaleNumber(match.Groups["qty"].Value, out var count) || count is <= 0 or > int.MaxValue) return;
            quantity = (int)count;
        }

        var payload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
        var itemId = payload?.ItemId ?? 0;
        var hq = payload?.IsHQ == true || itemId >= 1_000_000;
        if (itemId >= 1_000_000) itemId -= 1_000_000;
        var name = itemId != 0 ? Items.NameOf(itemId) : Regex.Replace(match.Groups["item"].Value, @"\p{Co}", "").Trim();
        if (name.Length == 0) return;
        if (itemId == 0)
        {
            itemId = Items.IdByName(name);
            if (itemId != 0) name = Items.NameOf(itemId);
        }
        BuybackObserved?.Invoke(new LedgerEntry
        {
            Kind = EntryKind.Purchase, Character = character, Source = EntrySources.Npc,
            ItemId = itemId, ItemName = name, IsHq = hq, Quantity = quantity, TotalGil = gil,
        });
    }

    private void HandleRetainerSale(SeString message, string text)
    {
        var key = characterKey();
        if (key == null) return;

        var plain = PlainRetainerSale.Match(text);
        var amount = plain.Success
            ? plain.Groups["gil"].Value
            : RetainerSaleAmount.Matches(text).LastOrDefault()?.Groups["gil"].Value;
        if (amount == null || !TryReadSaleNumber(amount, out var gil) || gil <= 0) return;

        var payload = message.Payloads.OfType<ItemPayload>().FirstOrDefault();
        var id = payload?.ItemId ?? 0;
        var hq = payload?.IsHQ ?? false;
        if (id >= 1_000_000) { id -= 1_000_000; hq = true; }
        else if (id >= 500_000) id -= 500_000;

        var itemText = plain.Success ? plain : EnglishMarketSale.Match(text);
        var name = id != 0 ? Items.NameOf(id) : itemText.Groups["item"].Value.Trim();
        if (id == 0)
        {
            hq = name.Contains((char)SeIconChar.HighQuality);
            name = name.Replace(((char)SeIconChar.HighQuality).ToString(), "").Trim();
            if (name.Length == 0) return;
            id = Items.IdByName(name);
        }

        var quantity = itemText.Groups["qty"].Value;
        if (quantity.Length == 0)
        {
            var itemStart = text.IndexOf(name, StringComparison.OrdinalIgnoreCase);
            if (itemStart >= 0)
            {
                var after = QuantityAfterItem.Match(text[(itemStart + name.Length)..]);
                quantity = after.Success ? after.Groups["qty"].Value
                    : QuantityBeforeItem.Match(text[..itemStart]).Groups["qty"].Value;
            }
        }
        var qty = TryReadSaleNumber(quantity, out var count) && count is > 0 and <= int.MaxValue ? (int)count : 1;

        // Identical notices can be separate sales; each event is recorded once.
        ledger.AddEntry(new LedgerEntry
        {
            Kind = EntryKind.Sale,
            ItemId = id,
            ItemName = name,
            IsHq = hq,
            Quantity = qty,
            TotalGil = gil,
            ReportedSaleGil = gil,
            Character = key,
            Source = EntrySources.Retainer,
        });
    }

    private static bool TryReadSaleNumber(string value, out long number)
        => long.TryParse(string.Concat(value.Where(char.IsAsciiDigit)), out number);

    private static bool ContainsAny(string lower, string keywords)
    {
        foreach (var k in keywords.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (lower.Contains(k.ToLowerInvariant())) return true;
        return false;
    }

    public void Dispose()
    {
        try
        {
            if (evt != null && handler != null)
                evt.RemoveEventHandler(chat, handler);
        }
        catch (Exception ex)
        {
            Plugin.Log.Error(ex, "Chat-Event konnte nicht abgemeldet werden.");
        }
    }
}
