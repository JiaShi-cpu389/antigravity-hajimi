using Avalonia;

namespace Hajimi;

// Preferences describe the fully expanded frame. Its bottom-left or bottom-right
// corner is also the character's corner, even when the window shrinks.
internal readonly record struct PetFrame(PixelRect Area, double Scale, Size Expanded)
{
    internal static PixelSize Pixels(Size size, double scale) => new(
        (int)Math.Round(size.Width * scale), (int)Math.Round(size.Height * scale));

    private PixelSize Full => Pixels(Expanded, Scale);
    private int RangeX => Math.Max(0, Area.Width - Full.Width);
    private int RangeY => Math.Max(0, Area.Height - Full.Height);

    internal PixelPoint Origin(Preferences p, PixelSize client) => new(
        Area.X + (int)Math.Round(p.X * RangeX) + (p.Mirrored ? 0 : Full.Width - client.Width),
        Area.Y + (int)Math.Round(p.Y * RangeY) + Full.Height - client.Height);

    internal void SaveDrop(Preferences p, PixelPoint pointer, Vector grip, double side)
    {
        // The grip is relative to the character, in DIPs. The old window
        // may still have the size and scale of the monitor we just left.
        int cat = (int)Math.Round(side * Scale);
        int left = pointer.X - Area.X - (int)Math.Round(grip.X * Scale);
        int top = pointer.Y - Area.Y - (int)Math.Round(grip.Y * Scale);
        int right = Area.Width - left - cat;
        int bottom = Area.Height - top - cat;
        const int snap = 16;
        double x;
        if (left < snap) x = 0;
        else if (right < snap) x = 1;
        else
        {
            // Turn the bubble inward if it would go off screen. Snap only
            // the character's edges, never an invisible bubble margin.
            if (left <= Full.Width - cat) p.Mirrored = true;
            else if (right <= Full.Width - cat) p.Mirrored = false;
            x = (p.Mirrored ? left : RangeX - right) / (double)Math.Max(1, RangeX);
        }
        double y = bottom < snap ? 1 : RangeY - bottom < snap ? 0 : 1 - (double)bottom / RangeY;
        p.Place(x, y);
    }
}
