using System.Text;

namespace Typedown.Uno.Services;

/// <summary>
/// The text the folder search looks in: a file's bytes read as the editor opens them (<see cref="TextFileFormat"/>:
/// its byte order mark, else the encoding it is found to be in), and, for a file that is not UTF-8 or UTF-16, as each
/// legacy encoding of East Asia that reads it without loss. The contents were read as UTF-8 with no other reading, and a GBK, Big5 or Shift-JIS file's Chinese
/// or Japanese was never found - its ASCII words were; a few characters do not tell those encodings apart, so each
/// reading that works is looked in. Ported from Typedown 925cc2b7 (d895333a; the audit of 2026-11-24, F5).
/// </summary>
public static class FolderSearchText
{
    private static readonly string[] legacyEncodings = { "gb18030", "big5", "shift_jis", "euc-kr" };

    /// <summary>The readings of a file's bytes, the editor's first, each one once.</summary>
    public static IEnumerable<string> Readings(byte[] bytes)
    {
        var (text, format) = TextFileFormat.Read(bytes);
        yield return text;
        // Read without loss as UTF-8 or UTF-16: that is the file's text. A legacy encoding the editor found may be the
        // wrong one of three for a few characters (GBK, Big5, Shift-JIS), so the others are looked in too.
        if (!format.LossyDecode && format.Encoding is UTF8Encoding or UnicodeEncoding or UTF32Encoding) yield break;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var seen = new HashSet<string>(StringComparer.Ordinal) { text };
        foreach (var name in legacyEncodings)
        {
            string other;
            try { other = TextFileFormat.Normalize(Encoding.GetEncoding(name, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes)); }
            catch (Exception) { continue; }
            if (seen.Add(other)) yield return other;
        }
    }

    /// <summary>
    /// The first line holding <paramref name="query"/> (case ignored) in any reading of the bytes, cut to about 120
    /// characters around the match; null when none holds it.
    /// </summary>
    public static string? FindLine(byte[] bytes, string query, CancellationToken token = default)
    {
        foreach (var text in Readings(bytes))
            foreach (var line in text.Split('\n'))
            {
                token.ThrowIfCancellationRequested();
                var index = line.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                if (index < 0) continue;
                var start = Math.Max(0, index - 40);
                return (start > 0 ? "…" : "") + line.Substring(start, Math.Min(line.Length - start, 120)).Trim();
            }
        return null;
    }
}
