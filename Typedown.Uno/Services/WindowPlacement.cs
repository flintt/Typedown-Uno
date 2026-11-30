namespace Typedown.Uno.Services;

/// <summary>A rectangle in screen pixels: a screen's area, or a window's.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public ScreenRect Intersect(ScreenRect other)
    {
        int left = Math.Max(X, other.X), top = Math.Max(Y, other.Y);
        int right = Math.Min(Right, other.Right), bottom = Math.Min(Bottom, other.Bottom);
        return right > left && bottom > top ? new ScreenRect(left, top, right - left, bottom - top) : default;
    }

    public long Area => (long)Width * Height;
}

/// <summary>
/// Where a main window was and how (Typedown's StartupPlacement, a WINDOWPLACEMENT there): its frame's top left and the
/// size of the window itself when not maximized - its normal bounds, kept while it is maximized so that un-maximizing
/// puts it back there - and whether it was maximized. One for the app, in the settings (WindowBounds, WindowMaximized):
/// whichever window was moved or sized last, or closed last, decides it; a window opened while another is open comes
/// <see cref="NewWindowStep"/> pixels lower right of it, not on top of it. No UI in here, so the reliability tests take it.
/// </summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool Maximized)
{
    /// <summary>The smallest size given back, whatever was saved (a hand-edited or damaged settings file).</summary>
    public const int MinWidth = 400, MinHeight = 300;

    /// <summary>How far lower right of the saved place a window opened beside another comes (Typedown's 8 px, scaled).</summary>
    public const int NewWindowStep = 8;

    /// <summary>
    /// How much of the window's top edge must be on a screen for it to be left where it is: its title bar, which drags it -
    /// the height of a strip at its top and the width of it on one screen.
    /// </summary>
    private const int TitleStrip = 30, TitleVisible = 120, TitleVisibleHeight = 20;

    public ScreenRect Bounds => new(X, Y, Width, Height);

    public override string ToString() => $"{Width}x{Height} at {X},{Y}{(Maximized ? ", maximized" : "")}";

    /// <summary>The placement in the settings, or null when none was saved or what is there is not one.</summary>
    public static WindowPlacement? FromSettings(int[]? bounds, bool maximized)
    {
        if (bounds is not { Length: 4 }) return null;
        if (bounds[2] <= 0 || bounds[3] <= 0) return null;
        // Far past any screen (a damaged file): not a place.
        const int far = 1 << 20;
        if (bounds.Any(v => v < -far || v > far)) return null;
        return new WindowPlacement(bounds[0], bounds[1], bounds[2], bounds[3], maximized);
    }

    /// <summary>The normal bounds as the settings keep them: x, y, width, height.</summary>
    public int[] ToSettings() => new[] { X, Y, Width, Height };

    /// <summary>Set off lower right by <paramref name="step"/> pixels, for a window opened while another is open.</summary>
    public WindowPlacement Offset(int step) => this with { X = X + step, Y = Y + step };

    /// <summary>
    /// The placement made to fit the screens there are now: the size no smaller than <see cref="MinWidth"/> x
    /// <see cref="MinHeight"/> and no larger than the screen it is on; left where it is while its title bar is on a screen,
    /// otherwise (a screen unplugged, a smaller resolution) moved onto the screen most of it is on - the first one, the
    /// primary, when it is on none - as near as it fits to where it was. With no screens known, only the size is made sane.
    /// <paramref name="frameWidth"/> and <paramref name="frameHeight"/>: what the window manager's frame adds to the window's
    /// size (its borders, its title bar), so that the frame, not only the window in it, is what fits.
    /// </summary>
    public WindowPlacement FitTo(IReadOnlyList<ScreenRect> screens, int frameWidth = 0, int frameHeight = 0)
    {
        frameWidth = Math.Max(0, frameWidth);
        frameHeight = Math.Max(0, frameHeight);
        int width = Math.Max(MinWidth, Width), height = Math.Max(MinHeight, Height);
        var usable = screens.Where(s => s.Width > 0 && s.Height > 0).ToList();
        if (usable.Count == 0) return this with { Width = width, Height = height };

        var rect = new ScreenRect(X, Y, width, height);
        var title = new ScreenRect(X, Y, width, TitleStrip);
        var reachable = usable.FirstOrDefault(s => title.Intersect(s) is { Width: >= TitleVisible, Height: >= TitleVisibleHeight });
        var screen = reachable.Width > 0 ? reachable
            : usable.OrderByDescending(s => rect.Intersect(s).Area).ThenBy(s => usable.IndexOf(s)).First();
        width = Math.Min(width, Math.Max(MinWidth, screen.Width - frameWidth));
        height = Math.Min(height, Math.Max(MinHeight, screen.Height - frameHeight));
        if (reachable.Width > 0) return this with { Width = width, Height = height };
        var x = Math.Clamp(X, screen.X, Math.Max(screen.X, screen.Right - width - frameWidth));
        var y = Math.Clamp(Y, screen.Y, Math.Max(screen.Y, screen.Bottom - height - frameHeight));
        return new WindowPlacement(x, y, width, height, Maximized);
    }
}
