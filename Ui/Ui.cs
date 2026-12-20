using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace GilBanking.Windows;

/// <summary>Gemeinsame Farben, Formatierung und selbstgezeichnete Karten/Diagramme.</summary>
internal static class Ui
{
    internal static WindowTheme? Theme { get; set; }

    public static Vector4 Accent => Theme?.Accent ?? new(0.30f, 0.78f, 0.69f, 1f);
    public static Vector4 Gold => Theme?.Gold ?? new(1.00f, 0.82f, 0.35f, 1f);
    public static Vector4 Good => Theme?.Good ?? new(0.45f, 0.87f, 0.50f, 1f);
    public static Vector4 Bad => Theme?.Bad ?? new(0.96f, 0.42f, 0.42f, 1f);
    public static Vector4 Dim => Theme?.Dim ?? new(0.62f, 0.65f, 0.70f, 1f);
    public static Vector4 Text => Theme?.Text ?? new(0.92f, 0.93f, 0.95f, 1f);
    private static Vector4 CardBg => Theme?.Card ?? new(0.12f, 0.13f, 0.16f, 1f);
    private static Vector4 Grid => Theme?.Grid ?? new(1f, 1f, 1f, 0.07f);

    private static uint U(Vector4 c) => ImGui.GetColorU32(c);

    // ---------- Formatierung ----------

    public static string Gil(long v) => v.ToString("N0", CultureInfo.CurrentCulture);

    public static string Signed(long v) => (v > 0 ? "+" : "") + Gil(v);

    public static string DateLabel(DateTime localDay) => localDay.ToString("MM'/'dd'/'yy", CultureInfo.InvariantCulture);

    public static string Timestamp(DateTime utc)
    {
        var local = utc.ToLocalTime();
        return $"{DateLabel(local)} {local.ToString("t", L.Culture)}";
    }

    public static Vector4 SignColor(long v) => v > 0 ? Good : v < 0 ? Bad : Dim;

    public static string CompactWealth(long gil)
    {
        var magnitude = Math.Abs((decimal)gil);
        if (magnitude >= 999_500) return $"{RoundTo(1_000_000):0}M";
        if (magnitude >= 950) return $"{RoundTo(1_000):0}K";
        return magnitude >= 100 ? $"{RoundTo(100) * 100:0}" : $"{gil}";

        decimal RoundTo(long unit) => Math.Round((decimal)gil / unit, MidpointRounding.AwayFromZero);
    }

    public static string Abbrev(double v)
    {
        var a = Math.Abs(v);
        if (a >= 1_000_000_000) return (v / 1_000_000_000d).ToString("0.##", CultureInfo.CurrentCulture) + L.T("abbr.b");
        if (a >= 1_000_000) return (v / 1_000_000d).ToString("0.##", CultureInfo.CurrentCulture) + L.T("abbr.m");
        if (a >= 1_000) return (v / 1_000d).ToString("0.#", CultureInfo.CurrentCulture) + L.T("abbr.k");
        return v.ToString("0", CultureInfo.CurrentCulture);
    }

    // ---------- Karten ----------

    internal static float CardTextWidth(string title, string value) =>
        Math.Max(ImGui.CalcTextSize(title).X, ImGui.CalcTextSize(value).X * 1.45f) + 22 * ImGuiHelpers.GlobalScale;

    public static bool Card(string title, string value, Vector4 valueColor, float width, Vector4? accent = null,
        string? sub = null, string? buttonId = null, bool selected = false, string? hint = null)
    {
        var s = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, 76 * s);
        var clicked = false;
        if (buttonId == null) ImGui.Dummy(size);
        else clicked = ImGui.InvisibleButton(buttonId, size);
        var hovered = ImGui.IsItemHovered();
        var stripe = accent ?? Accent;
        var baseColor = Theme is { } theme
            ? valueColor == theme.Good ? theme.IncomeSurface : valueColor == theme.Bad ? theme.ExpenseSurface : CardBg
            : CardBg;
        var background = selected ? Vector4.Lerp(baseColor, stripe, 0.22f)
            : hovered && buttonId != null ? Vector4.Lerp(baseColor, stripe, 0.09f) : baseColor;

        dl.AddRectFilled(p, p + size, U(background), 8 * s);
        dl.AddRectFilled(p, new Vector2(p.X + 4 * s, p.Y + size.Y), U(stripe), 8 * s, ImDrawFlags.RoundCornersLeft);
        dl.PushClipRect(p, p + size - new Vector2(8 * s, 0), true);
        dl.AddText(p + new Vector2(14 * s, 8 * s), U(Dim), title);
        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 1.45f, p + new Vector2(14 * s, 26 * s), U(valueColor), value);
        if (sub != null)
            dl.AddText(p + new Vector2(14 * s, 54 * s), U(Dim), sub);
        dl.PopClipRect();

        if (hovered)
        {
            if (buttonId != null) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            var clipped = CardTextWidth(title, value) > width ||
                (sub != null && ImGui.CalcTextSize(sub).X > width - 22 * s);
            if (clipped)
            {
                var fullText = sub == null ? $"{title}\n{value}" : $"{title}\n{value}\n{sub}";
                ImGui.SetTooltip(hint == null ? fullText : $"{fullText}\n{hint}");
            }
            else if (hint != null) ImGui.SetTooltip(hint);
        }
        return clicked;
    }

    // ---------- Retainer-Karte ----------

    /// <summary>Kleines Kästchen pro Retainer: Name, Gil-Stand, Einnahmen im Zeitraum und letzte Einnahme.</summary>
    public static void RetainerCard(string name, string sub, string gil, string line1, Vector4 line1Color, string line2, float width)
    {
        var s = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var p = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, 108 * s);

        dl.AddRectFilled(p, p + size, U(CardBg), 8 * s);
        dl.AddRectFilled(p, new Vector2(p.X + 4 * s, p.Y + size.Y), U(Accent), 8 * s, ImDrawFlags.RoundCornersLeft);

        dl.AddText(p + new Vector2(14 * s, 8 * s), U(Text), name);
        if (sub.Length > 0)
        {
            var subPos = new Vector2(p.X + size.X - 10 * s - ImGui.CalcTextSize(sub).X, p.Y + 8 * s);
            dl.AddText(subPos, U(Dim), sub);
        }

        dl.AddText(ImGui.GetFont(), ImGui.GetFontSize() * 1.4f, p + new Vector2(14 * s, 30 * s), U(Gold), gil + " Gil");
        dl.AddText(p + new Vector2(14 * s, 66 * s), U(line1Color), line1);
        if (line2.Length > 0)
            dl.AddText(p + new Vector2(14 * s, 84 * s), U(Dim), line2);

        ImGui.Dummy(size);
    }

    // ---------- Liniendiagramm ----------

    public static void LineChart(string id, IReadOnlyList<(DateTime T, double V)> pts, float height, Vector4 color)
    {
        var s = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var p0 = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(100, ImGui.GetContentRegionAvail().X), height * s);

        dl.AddRectFilled(p0, p0 + size, U(CardBg), 8 * s);
        ImGui.InvisibleButton(id, size);

        if (pts.Count < 2)
        {
            dl.AddText(p0 + new Vector2(14 * s, size.Y / 2 - 8 * s), U(Dim), L.T("chart.notEnough"));
            return;
        }

        var plot0 = p0 + new Vector2(66 * s, 14 * s);
        var plot1 = p0 + size - new Vector2(16 * s, 26 * s);

        var min = pts.Min(x => x.V);
        var max = pts.Max(x => x.V);
        if (max - min < 1) max = min + 1;
        var pad = (max - min) * 0.08;
        min -= pad;
        max += pad;

        var t0 = pts[0].T;
        var t1 = pts[pts.Count - 1].T;
        var span = Math.Max(1, (t1 - t0).TotalSeconds);

        Vector2 Map(DateTime t, double v) => new(
            (float)(plot0.X + (t - t0).TotalSeconds / span * (plot1.X - plot0.X)),
            (float)(plot1.Y - (v - min) / (max - min) * (plot1.Y - plot0.Y)));

        for (var i = 0; i <= 4; i++)
        {
            var y = plot0.Y + (plot1.Y - plot0.Y) * i / 4f;
            var v = max - (max - min) * i / 4d;
            dl.AddLine(new Vector2(plot0.X, y), new Vector2(plot1.X, y), U(Grid), 1f);
            dl.AddText(new Vector2(p0.X + 8 * s, y - 7 * s), U(Dim), Abbrev(v));
        }

        var leftLabel = Timestamp(t0);
        var rightLabel = Timestamp(t1);
        dl.AddText(new Vector2(plot0.X, plot1.Y + 6 * s), U(Dim), leftLabel);
        dl.AddText(new Vector2(plot1.X - ImGui.CalcTextSize(rightLabel).X, plot1.Y + 6 * s), U(Dim), rightLabel);

        var step = Math.Max(1, pts.Count / 500);
        var mapped = new List<(Vector2 P, DateTime T, double V)>();
        for (var i = 0; i < pts.Count; i += step) mapped.Add((Map(pts[i].T, pts[i].V), pts[i].T, pts[i].V));
        if ((pts.Count - 1) % step != 0)
            mapped.Add((Map(pts[pts.Count - 1].T, pts[pts.Count - 1].V), pts[pts.Count - 1].T, pts[pts.Count - 1].V));

        var fill = new Vector4(color.X, color.Y, color.Z, 0.14f);
        for (var i = 1; i < mapped.Count; i++)
        {
            var a = mapped[i - 1].P;
            var b = mapped[i].P;
            dl.AddQuadFilled(a, b, new Vector2(b.X, plot1.Y), new Vector2(a.X, plot1.Y), U(fill));
        }
        for (var i = 1; i < mapped.Count; i++)
            dl.AddLine(mapped[i - 1].P, mapped[i].P, U(color), 2f * s);

        if (ImGui.IsItemHovered())
        {
            var mx = ImGui.GetMousePos().X;
            var best = mapped[0];
            foreach (var m in mapped)
                if (Math.Abs(m.P.X - mx) < Math.Abs(best.P.X - mx)) best = m;

            dl.AddLine(new Vector2(best.P.X, plot0.Y), new Vector2(best.P.X, plot1.Y), U(Text with { W = 0.25f }), 1f);
            dl.AddCircleFilled(best.P, 4 * s, U(color));
            ImGui.SetTooltip($"{Timestamp(best.T)}\n{Gil((long)best.V)} Gil");
        }
    }

    public static void DailyActivityChart(string id,
        IReadOnlyList<(DateTime Day, long Income, long Expenses, long? WalletChange)> days, float height)
    {
        var s = ImGuiHelpers.GlobalScale;
        var dl = ImGui.GetWindowDrawList();
        var p0 = ImGui.GetCursorScreenPos();
        var size = new Vector2(Math.Max(100, ImGui.GetContentRegionAvail().X), height * s);

        dl.AddRectFilled(p0, p0 + size, U(CardBg), 8 * s);
        ImGui.InvisibleButton(id, size);

        if (days.Count == 0 || days.All(d => d.Income == 0 && d.Expenses == 0 && !d.WalletChange.HasValue))
        {
            dl.AddText(p0 + new Vector2(14 * s, size.Y / 2 - 8 * s), U(Dim), L.T("chart.noActivity"));
            return;
        }

        var plot0 = p0 + new Vector2(66 * s, 14 * s);
        var plot1 = p0 + size - new Vector2(16 * s, 26 * s);

        var max = Math.Max(0, days.Max(d => Math.Max(d.Income - d.Expenses, d.WalletChange ?? 0)));
        var min = Math.Min(0, days.Min(d => Math.Min(d.Income - d.Expenses, d.WalletChange ?? 0)));
        if (min == max) max = 1;
        var range = max - min;
        float Y(long value) => (float)(plot1.Y - (double)(value - min) / range * (plot1.Y - plot0.Y));
        var zeroY = Y(0);

        dl.AddLine(new Vector2(plot0.X, zeroY), new Vector2(plot1.X, zeroY), U(Grid), 1f);
        if (max > 0) dl.AddText(new Vector2(p0.X + 8 * s, plot0.Y - 7 * s), U(Dim), Abbrev(max));
        dl.AddText(new Vector2(p0.X + 8 * s, zeroY - 7 * s), U(Dim), "0");
        if (min < 0) dl.AddText(new Vector2(p0.X + 8 * s, plot1.Y - 7 * s), U(Dim), Abbrev(min));

        var slot = (plot1.X - plot0.X) / days.Count;
        var barW = slot * 0.64f;
        var mouse = ImGui.GetMousePos();
        var hovered = ImGui.IsItemHovered() && mouse.X >= plot0.X && mouse.X < plot1.X
            ? Math.Min(days.Count - 1, (int)((mouse.X - plot0.X) / slot)) : -1;
        var labelInterval = Math.Max(1, (int)Math.Ceiling((ImGui.CalcTextSize("00/00/00").X + 8 * s) / slot));

        void DrawBar(float x, long value, Vector4 color, bool highlighted)
        {
            if (value == 0) return;
            var y = Y(value);
            var top = Math.Min(y, zeroY);
            var bottom = Math.Max(y, zeroY);
            color.W = highlighted ? 1f : 0.78f;
            dl.AddRectFilled(new Vector2(x, top), new Vector2(x + barW, bottom), U(color), 2 * s);
        }

        for (var i = 0; i < days.Count; i++)
        {
            var day = days[i];
            var x = plot0.X + slot * (i + 0.5f);
            var net = day.Income - day.Expenses;
            DrawBar(x - barW / 2, net, net < 0 ? Bad : Good, hovered == i);
            if (i % labelInterval == 0)
            {
                var label = DateLabel(day.Day);
                dl.AddText(new Vector2(x - ImGui.CalcTextSize(label).X / 2, plot1.Y + 6 * s), U(Dim), label);
            }
        }

        Vector2? previous = null;
        for (var i = 0; i < days.Count; i++)
        {
            if (days[i].WalletChange is not long change)
            {
                previous = null;
                continue;
            }

            var point = new Vector2(plot0.X + slot * (i + 0.5f), Y(change));
            if (previous is { } last) dl.AddLine(last, point, U(Gold), 2 * s);
            dl.AddCircleFilled(point, (hovered == i ? 4 : 2.5f) * s, U(Gold));
            previous = point;
        }

        if (hovered >= 0)
        {
            var d = days[hovered];
            ImGui.SetTooltip(L.F("bar.tip",
                $"{d.Day.ToString("dddd", L.Culture)}, {DateLabel(d.Day)}",
                Gil(d.Income), Gil(d.Expenses), Signed(d.Income - d.Expenses),
                d.WalletChange is long change ? Signed(change) : L.T("chart.noWallet")));
        }
    }
}
