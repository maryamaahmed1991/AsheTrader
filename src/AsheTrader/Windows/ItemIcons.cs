using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Lumina.Excel.Sheets;

namespace AsheTrader.Windows;

/// <summary>Bounded, lazy game-icon lookup. The texture provider owns the shared wrappers.</summary>
internal static class ItemIcons
{
    private static readonly Dictionary<(uint, bool), ISharedImmediateTexture?> Cache = [];
    internal static void Draw(uint itemId, bool highQuality = false)
    {
        var size = new Vector2(Math.Max(TraderStyle.Px(20), ImGui.GetTextLineHeight()));
        if (!ImGui.IsRectVisible(size)) { ImGui.Dummy(size); ImGui.SameLine(); return; }
        var key = (itemId, highQuality);
        if (!Cache.TryGetValue(key, out var texture))
        {
            if (Cache.Count >= 1024) Cache.Clear();
            var item = Plugin.DataManager.GetExcelSheet<Item>().GetRowOrDefault(itemId);
            texture = null;
            if (item is { Icon: > 0 } row)
                Plugin.TextureProvider.TryGetFromGameIcon(new GameIconLookup(row.Icon, highQuality), out texture);
            Cache[key] = texture;
        }
        if (texture != null && texture.TryGetWrap(out var wrap, out _)) ImGui.Image(wrap.Handle, size);
        else ImGui.Dummy(size);
        ImGui.SameLine();
    }
}
