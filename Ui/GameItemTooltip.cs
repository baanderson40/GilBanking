using System;
using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Memory;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace GilBanking.Windows;

/// <summary>Owns only GilBanking's extra text node and its reversible layout changes.</summary>
internal sealed unsafe class GameItemTooltip : IDisposable
{
    internal const string AddonName = "ItemDetail";
    private const uint TextNodeId = 0x47425450;
    private const int FooterId = 2;
    private const int FontSampleId = 44;
    private const int Inset = 16;
    private const int Gap = 4;
    private const int PriceTopPadding = 16;

    private readonly IAddonLifecycle lifecycle;
    private AtkUnitBase* owner;
    private AtkTextNode* textNode;
    private Layout? applied;
    private string? displayed;
    private byte[]? textBuffer;
    private (string Key, ushort AvailableWidth, ushort Height)? measurement;
    private bool warned;

    internal string? LastFailure { get; private set; }

    private readonly record struct Layout(ushort Window, ushort Root, ushort Frame, ushort FrameEdge,
        float FooterY, int Extra, short? OriginalY = null, short? ShiftedY = null, short? X = null);

    internal GameItemTooltip(IAddonLifecycle lifecycle)
    {
        this.lifecycle = lifecycle;
        lifecycle.RegisterListener(AddonEvent.PreRequestedUpdate, AddonName, BeforeLayout);
        lifecycle.RegisterListener(AddonEvent.PreRefresh, AddonName, BeforeLayout);
        lifecycle.RegisterListener(AddonEvent.PreHide, AddonName, BeforeLayout);
        lifecycle.RegisterListener(AddonEvent.PreFinalize, AddonName, BeforeFinalize);
    }

    internal bool TryShow(AtkUnitBase* addon, string text, byte[] encoded, float displayHeight)
    {
        if (addon == null) return Reject("ItemDetail was not found");
        if (!addon->IsVisible) return Reject("ItemDetail is hidden");
        if (owner != null && owner != addon) return Reject("Another ItemDetail window owns the price block");
        if (!GetLayout(addon, out var footer, out var frame, out var frameEdge))
            return Unsupported("ItemDetail layout did not match the expected structure");

        var window = addon->WindowNode;
        var width = window->Width;
        if (displayHeight <= Gap) return Reject("Game viewport height is unavailable");
        if (width <= Inset * 2 || window->Height < Gap * 2)
            return Reject($"ItemDetail is too small ({width} × {window->Height})");

        if (applied is { } previous && displayed == text && measurement?.AvailableWidth == width &&
            window->Height == previous.Window + previous.Extra && footer->Y == previous.FooterY + previous.Extra &&
            window->Height * addon->Scale <= displayHeight - Gap)
        {
            FitOnScreen(addon, displayHeight);
            LastFailure = null;
            return true;
        }
        Hide();

        var textWidth = (ushort)(width - Inset * 2);
        if (textNode == null && !Attach(addon, footer, textWidth)) return false;

        if (measurement is not { } measured || measured.Key != text || measured.AvailableWidth != width)
        {
            measurement = null;
            if (textNode->Width != textWidth) textNode->SetWidth(textWidth);
            // The game retains this pointer for wrapping. Keep it alive until the node gets new text or is destroyed.
            var buffer = GC.AllocateUninitializedArray<byte>(encoded.Length + 1, pinned: true);
            encoded.CopyTo(buffer, 0);
            buffer[^1] = 0;
            fixed (byte* bytes = buffer) textNode->SetText(bytes);
            textBuffer = buffer;
            textNode->ApplyTextFlow();
            ushort renderedWidth, renderedHeight;
            textNode->GetTextDrawSize(&renderedWidth, &renderedHeight);
            if (renderedHeight == 0) return Reject("ItemDetail measured zero text height");
            // Word wrapping uses the node's fixed width. The text metric can report a wider extent.
            measurement = measured = (text, width, renderedHeight);
        }

        var extra = PriceTopPadding + measured.Height + Gap;
        var totalHeight = (window->Height + extra) * addon->Scale;
        if (totalHeight > displayHeight - Gap)
            return Reject($"ItemDetail is too tall for the viewport ({totalHeight:0} px; {displayHeight - Gap:0} px available)");
        if (Math.Max(Math.Max(window->Height, addon->RootNode->Height), Math.Max(frame->Height, frameEdge->Height)) + extra > ushort.MaxValue)
            return Reject("ItemDetail would exceed the native node height limit");

        var layout = new Layout(window->Height, addon->RootNode->Height, frame->Height, frameEdge->Height, footer->Y, extra);
        applied = layout;
        textNode->SetHeight(measured.Height);
        textNode->SetPositionFloat(Inset, layout.Window - Gap * 2 + PriceTopPadding);
        window->SetHeight((ushort)(layout.Window + extra));
        addon->RootNode->SetHeight((ushort)(layout.Root + extra));
        frame->SetHeight((ushort)(layout.Frame + extra));
        frameEdge->SetHeight((ushort)(layout.FrameEdge + extra));
        footer->SetYFloat(layout.FooterY + extra);
        textNode->ToggleVisibility(true);
        displayed = text;
        FitOnScreen(addon, displayHeight);
        LastFailure = null;
        return true;
    }

    internal void Hide()
    {
        if (textNode == null || applied is not { } layout) return;
        textNode->ToggleVisibility(false);
        applied = null;
        displayed = null;
        if (!GetLayout(owner, out var footer, out var frame, out var frameEdge)) return;

        RestoreHeight((AtkResNode*)owner->WindowNode, layout.Window, layout.Extra);
        RestoreHeight(owner->RootNode, layout.Root, layout.Extra);
        RestoreHeight(frame, layout.Frame, layout.Extra);
        RestoreHeight(frameEdge, layout.FrameEdge, layout.Extra);
        if (footer->Y == layout.FooterY + layout.Extra) footer->SetYFloat(layout.FooterY);
        if (layout.OriginalY is { } original && owner->Y == layout.ShiftedY && owner->X == layout.X)
            owner->SetPosition(owner->X, original);
    }

    private void FitOnScreen(AtkUnitBase* addon, float displayHeight)
    {
        if (applied is not { } layout || displayHeight <= 0) return;
        var bottom = addon->Y + addon->GetScaledHeight(true);
        var overflow = bottom + Gap - displayHeight;
        if (overflow <= 0) return;
        var y = (short)Math.Max(0, addon->Y - MathF.Ceiling(overflow));
        if (y == addon->Y) return;
        var original = addon->Y == layout.ShiftedY && addon->X == layout.X ? layout.OriginalY : addon->Y;
        applied = layout with { OriginalY = original, ShiftedY = y, X = addon->X };
        addon->SetPosition(addon->X, y);
    }

    private bool Attach(AtkUnitBase* addon, AtkResNode* footer, ushort width)
    {
        var sample = addon->GetTextNodeById(FontSampleId);
        if (sample == null) return Unsupported($"ItemDetail font sample node {FontSampleId} was not found");
        if (addon->GetNodeById(TextNodeId) != null) return Unsupported("The ItemDetail price node ID is already in use");
        var previous = footer->PrevSiblingNode;
        if (previous != null && previous->NextSiblingNode != footer)
            return Unsupported("ItemDetail footer has inconsistent sibling links");

        var space = IMemorySpace.GetUISpace();
        if (space == null) return Unsupported("The game UI memory space is unavailable");
        var node = space->Create<AtkTextNode>();
        if (node == null) return Unsupported("Could not allocate the ItemDetail price text node");

        node->Type = NodeType.Text;
        node->NodeId = TextNodeId;
        node->NodeFlags = NodeFlags.AnchorLeft | NodeFlags.AnchorTop;
        node->SetXFloat(Inset);
        node->SetWidth(width);
        node->TextColor = sample->TextColor;
        node->EdgeColor = sample->EdgeColor;
        node->FontType = sample->FontType;
        node->FontSize = 12;
        node->LineSpacing = 16;
        node->TextFlags = TextFlags.MultiLine | TextFlags.WordWrap | (sample->TextFlags & TextFlags.Edge);
        node->ToggleVisibility(false);

        node->ParentNode = footer->ParentNode;
        node->PrevSiblingNode = previous;
        node->NextSiblingNode = footer;
        if (previous != null) previous->NextSiblingNode = (AtkResNode*)node;
        footer->PrevSiblingNode = (AtkResNode*)node;
        owner = addon;
        textNode = node;
        addon->UldManager.UpdateDrawNodeList();
        return true;
    }

    private static bool GetLayout(AtkUnitBase* addon, out AtkResNode* footer, out AtkResNode* frame, out AtkResNode* frameEdge)
    {
        footer = frame = frameEdge = null;
        if (addon == null || addon->RootNode == null || addon->WindowNode == null || addon->Scale <= 0 ||
            addon->WindowNode->Component == null) return false;
        frame = addon->WindowNode->Component->UldManager.RootNode;
        if (frame == null || frame->PrevSiblingNode == null) return false;
        frameEdge = frame->PrevSiblingNode;
        footer = addon->GetNodeById(FooterId);
        return footer != null;
    }

    private static void RestoreHeight(AtkResNode* node, ushort height, int extra)
    {
        if (node->Height == height + extra) node->SetHeight(height);
    }

    private bool Unsupported(string reason)
    {
        if (!warned) Plugin.Log.Warning($"GilBanking: {reason}. Using the floating tooltip.");
        warned = true;
        return Reject(reason);
    }

    private bool Reject(string reason)
    {
        LastFailure = reason;
        return false;
    }

    private void BeforeLayout(AddonEvent _, AddonArgs args)
    {
        if ((nint)owner == args.Addon.Address) Hide();
    }

    private void BeforeFinalize(AddonEvent _, AddonArgs args)
    {
        if ((nint)owner == args.Addon.Address) Detach();
    }

    private void Detach()
    {
        if (textNode == null) return;
        Hide();
        var node = (AtkResNode*)textNode;
        if (node->ParentNode != null && node->ParentNode->ChildNode == node)
            node->ParentNode->ChildNode = node->PrevSiblingNode;
        if (node->PrevSiblingNode != null) node->PrevSiblingNode->NextSiblingNode = node->NextSiblingNode;
        if (node->NextSiblingNode != null) node->NextSiblingNode->PrevSiblingNode = node->PrevSiblingNode;
        owner->UldManager.UpdateDrawNodeList();
        node->Destroy(true);
        GC.KeepAlive(textBuffer);
        textBuffer = null;
        measurement = null;
        textNode = null;
        owner = null;
    }

    public void Dispose()
    {
        lifecycle.UnregisterListener(BeforeLayout);
        lifecycle.UnregisterListener(BeforeFinalize);
        Detach();
    }
}
