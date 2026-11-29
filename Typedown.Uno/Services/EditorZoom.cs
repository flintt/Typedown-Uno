using System.Globalization;

namespace Typedown.Uno.Services;

/// <summary>
/// The editor's zoom - its font size (Settings > Editor > Font size) - as Typedown's SettingsViewModel.ZoomBy and
/// ZoomPercent: one rule for View > Zoom in and out, their keys and the status bar's buttons. Uno's font size is a whole
/// number, so a step is a tenth of it rounded, at least one, within 8 to 48. UI-free: Tests/Typedown.Uno.ReliabilityTests.
/// </summary>
public static class EditorZoom
{
    /// <summary>The font size the zoom is 100% at (Uno's default, as Typedown's).</summary>
    public const int DefaultFontSize = 16;
    public const int Min = 8;
    public const int Max = 48;

    public static int In(int fontSize) => By(fontSize, 1.1);

    public static int Out(int fontSize) => By(fontSize, 1 / 1.1);

    public static int By(int fontSize, double factor)
    {
        var next = (int)Math.Round(fontSize * factor, MidpointRounding.AwayFromZero);
        if (factor > 1 && next <= fontSize) next = fontSize + 1;
        if (factor < 1 && next >= fontSize) next = fontSize - 1;
        return Math.Clamp(next, Min, Max);
    }

    /// <summary>The zoom as a percent of the default font size ("100%").</summary>
    public static int Percent(int fontSize) => (int)Math.Round(fontSize * 100.0 / DefaultFontSize, MidpointRounding.AwayFromZero);
}

/// <summary>
/// When a file was last saved, as Typedown's home page and status bar write it (Typedown.Core/Utilities/RecentTime.cs):
/// the time today, the weekday and time within the week, the date before that.
/// </summary>
public static class RecentTime
{
    public static string Format(DateTime time, DateTime now, CultureInfo culture)
    {
        if (time.Date == now.Date) return time.ToString("t", culture);
        // The weekday, then the short time: "t" inside a custom format is the first letter of AM/PM, not the time.
        if ((now.Date - time.Date).TotalDays < 7) return time.ToString("ddd", culture) + " " + time.ToString("t", culture);
        return time.ToString("d", culture);
    }
}
