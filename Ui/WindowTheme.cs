using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace GilBanking.Windows;

internal sealed class WindowTheme
{
    internal static readonly WindowTheme EorzeaDark = new("eorzea-dark", "theme.eorzeaDark",
        background: 0x1E1E1E, surface: 0x2D2B28, hover: 0x3A3733, active: 0x45413B,
        header: 0x2A2723, border: 0x8C7A52, line: 0x5A544A,
        text: 0xEEE6D2, dim: 0xB5AB97, accent: 0xE8CC8A, gold: 0xE8CC8A,
        good: 0x8FD3BF, bad: 0xEE8A6A, incomeSurface: 0x26302E, expenseSurface: 0x332622);

    internal static readonly WindowTheme IshgardFrost = new("ishgard-frost", "theme.ishgardFrost",
        background: 0xEEF4F8, surface: 0xDCE7EF, hover: 0xCFDDE8, active: 0xC1D2E0,
        header: 0xC9D9E6, border: 0x8AA6BC, line: 0xA9BFD0,
        text: 0x1F3344, dim: 0x475D6F, accent: 0x245B84, gold: 0x7A5A12,
        good: 0x246454, bad: 0x983C25, incomeSurface: 0xE3F1EC, expenseSurface: 0xF6E7E1);

    internal static WindowTheme Get(string? id) => id == IshgardFrost.Id ? IshgardFrost : EorzeaDark;

    internal string Id { get; }
    internal string Label { get; }
    internal Vector4 Text { get; }
    internal Vector4 Dim { get; }
    internal Vector4 Accent { get; }
    internal Vector4 Gold { get; }
    internal Vector4 Good { get; }
    internal Vector4 Bad { get; }
    internal Vector4 Card { get; }
    internal Vector4 Grid { get; }
    internal Vector4 IncomeSurface { get; }
    internal Vector4 ExpenseSurface { get; }
    private readonly (ImGuiCol Slot, Vector4 Color)[] colors;
    private const int StyleVarCount = 4;

    private WindowTheme(string id, string label, uint background, uint surface, uint hover, uint active,
        uint header, uint border, uint line, uint text, uint dim, uint accent, uint gold, uint good, uint bad,
        uint incomeSurface, uint expenseSurface)
    {
        Id = id;
        Label = label;
        Text = Rgb(text);
        Dim = Rgb(dim);
        Accent = Rgb(accent);
        Gold = Rgb(gold);
        Good = Rgb(good);
        Bad = Rgb(bad);
        Card = Rgb(surface);
        Grid = Rgb(line);
        IncomeSurface = Rgb(incomeSurface);
        ExpenseSurface = Rgb(expenseSurface);

        var bg = Rgb(background);
        var raised = Rgb(header);
        var edge = Rgb(border);
        var over = Rgb(hover);
        var pressed = Rgb(active);
        colors =
        [
            (ImGuiCol.Text, Text), (ImGuiCol.TextDisabled, Dim),
            (ImGuiCol.WindowBg, bg), (ImGuiCol.ChildBg, bg), (ImGuiCol.PopupBg, bg),
            (ImGuiCol.TitleBg, raised), (ImGuiCol.TitleBgActive, pressed), (ImGuiCol.TitleBgCollapsed, raised),
            (ImGuiCol.Border, edge), (ImGuiCol.BorderShadow, Vector4.Zero),
            (ImGuiCol.FrameBg, Card), (ImGuiCol.FrameBgHovered, over), (ImGuiCol.FrameBgActive, pressed),
            (ImGuiCol.Button, Card), (ImGuiCol.ButtonHovered, over), (ImGuiCol.ButtonActive, pressed),
            (ImGuiCol.Header, Card), (ImGuiCol.HeaderHovered, over), (ImGuiCol.HeaderActive, pressed),
            (ImGuiCol.Tab, Card), (ImGuiCol.TabHovered, over), (ImGuiCol.TabActive, pressed),
            (ImGuiCol.TabUnfocused, Card), (ImGuiCol.TabUnfocusedActive, raised),
            (ImGuiCol.Separator, Grid), (ImGuiCol.SeparatorHovered, edge), (ImGuiCol.SeparatorActive, Accent),
            (ImGuiCol.TableHeaderBg, raised), (ImGuiCol.TableBorderStrong, edge), (ImGuiCol.TableBorderLight, Grid),
            (ImGuiCol.TableRowBg, bg), (ImGuiCol.TableRowBgAlt, Card),
            (ImGuiCol.CheckMark, Accent), (ImGuiCol.SliderGrab, edge), (ImGuiCol.SliderGrabActive, Accent),
            (ImGuiCol.ResizeGrip, Grid), (ImGuiCol.ResizeGripHovered, edge), (ImGuiCol.ResizeGripActive, Accent),
            (ImGuiCol.ScrollbarBg, bg), (ImGuiCol.ScrollbarGrab, Grid),
            (ImGuiCol.ScrollbarGrabHovered, edge), (ImGuiCol.ScrollbarGrabActive, Accent),
            (ImGuiCol.TextSelectedBg, Accent with { W = 0.25f }),
            (ImGuiCol.NavHighlight, Accent),
        ];
    }

    internal void PushStyle()
    {
        var scale = ImGuiHelpers.GlobalScale;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, 6 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 5 * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.TabRounding, 5 * scale);
        foreach (var (slot, color) in colors) ImGui.PushStyleColor(slot, color);
    }

    internal void PopStyle()
    {
        ImGui.PopStyleColor(colors.Length);
        ImGui.PopStyleVar(StyleVarCount);
    }

    private static Vector4 Rgb(uint rgb) => new(
        ((rgb >> 16) & 0xff) / 255f, ((rgb >> 8) & 0xff) / 255f, (rgb & 0xff) / 255f, 1f);
}
