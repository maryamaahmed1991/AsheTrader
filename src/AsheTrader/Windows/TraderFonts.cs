using Dalamud.Interface.ManagedFontAtlas;

namespace AsheTrader.Windows;

/// <summary>Plugin-scoped rasterized fonts. Dalamud handles UI/DPI scale and language glyphs.</summary>
internal sealed class TraderFonts : IDisposable
{
    private readonly IFontHandle[] body = new IFontHandle[3];
    private readonly IFontHandle[] heading = new IFontHandle[3];
    private readonly IFontHandle[] title = new IFontHandle[3];
    private readonly IFontHandle[] display = new IFontHandle[3];
    private int selected = 1;

    internal TraderFonts(IFontAtlas atlas)
    {
        for (var i = 0; i < body.Length; i++)
        {
            var pixels = TraderStyle.FontPixels(i);
            body[i] = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(pixels)));
            heading[i] = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(pixels * 1.2f)));
            title[i] = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(pixels * 1.5f)));
            display[i] = atlas.NewDelegateFontHandle(e => e.OnPreBuild(tk => tk.AddDalamudDefaultFont(pixels * 1.75f)));
        }
    }

    internal void Select(int size) => selected = Math.Clamp(size, 0, body.Length - 1);
    internal IDisposable PushBody() => body[selected].Push();
    internal IDisposable PushHeading() => heading[selected].Push();
    internal IDisposable PushTitle() => title[selected].Push();
    internal IDisposable PushDisplay() => display[selected].Push();

    public void Dispose()
    {
        foreach (var font in display) font.Dispose();
        foreach (var font in title) font.Dispose();
        foreach (var font in heading) font.Dispose();
        foreach (var font in body) font.Dispose();
    }
}
