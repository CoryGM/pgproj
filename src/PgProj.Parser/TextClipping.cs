using System.Globalization;

namespace PgProj.Parser;

/// <summary>
/// Shortens text to a length without cutting through a character (G-383). A string counts UTF-16 code units, so a character outside the Basic
/// Multilingual Plane (an emoji, for example) is two of them, a surrogate pair; a cut between the two leaves half a character, which is not valid text
/// and, in SQL pgproj runs, can make the statement fail. The cut here falls between text elements (what a reader sees as one character: a pair, an
/// emoji with its modifier or joiner sequence, a letter with its combining marks).
/// </summary>
internal static class TextClipping
{
    /// <summary>
    /// <paramref name="text"/> cut to at most <paramref name="maxLength"/> UTF-16 code units, at the end of a text element; the whole text when it fits.
    /// A first element longer than the limit is cut at the last whole surrogate pair that fits.
    /// </summary>
    public static string Truncate(string text, int maxLength)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentOutOfRangeException.ThrowIfNegative(maxLength);

        if (text.Length <= maxLength)
        {
            return text;
        }

        var position = 0;
        while (position < text.Length)
        {
            var length = StringInfo.GetNextTextElementLength(text.AsSpan(position));
            if (position + length > maxLength)
            {
                break;
            }

            position += length;
        }

        if (position == 0)
        {
            position = maxLength;
            if (position > 0 && char.IsHighSurrogate(text[position - 1]) && char.IsLowSurrogate(text[position]))
            {
                position--;
            }
        }

        return text[..position];
    }

    /// <summary><paramref name="text"/> shortened to at most <paramref name="maxLength"/> code units before <paramref name="ellipsis"/>, which is added only when something was cut.</summary>
    public static string Shorten(string text, int maxLength, string ellipsis = "...", bool trimEnd = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length <= maxLength)
        {
            return text;
        }

        var cut = Truncate(text, maxLength);
        return (trimEnd ? cut.TrimEnd() : cut) + ellipsis;
    }

    /// <summary><paramref name="text"/> shortened, a text element at a time, until its UTF-8 encoding is at most <paramref name="maxBytes"/> bytes (an identifier's limit).</summary>
    public static string TruncateToUtf8Bytes(string text, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(text);

        var clipped = text;
        while (clipped.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(clipped) > maxBytes)
        {
            clipped = Truncate(clipped, clipped.Length - 1);
        }

        return clipped;
    }
}
