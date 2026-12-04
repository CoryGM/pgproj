using PgProj.Parser;

namespace PgProj.Parser.Tests;

/// <summary>
/// G-383: text shortened to a fixed length was cut by UTF-16 code units, so a character outside the Basic Multilingual Plane (an emoji) at the cut was
/// split in half. <see cref="TextClipping"/> cuts between text elements, and the snippet of an unmodeled statement's warning uses it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TextClippingTests
{
    private const string Emoji = "\U0001F600";

    [TestMethod]
    public void TheSnippetOfAnUnmodeledStatementNeverHoldsHalfACharacter()
    {
        // The snippet is 80 characters; `CREATE ROLE "` is 13, the name's letters fill up to 79, and the emoji is the 80th and 81st.
        var sql = "CREATE ROLE \"" + new string('r', 66) + Emoji + "\";";

        var message = new PgQueryParser().Parse(sql).Diagnostics.Single().Message;

        StringAssert.EndsWith(message, "...");
        AssertNoLoneSurrogate(message);
    }

    [TestMethod]
    public void TextThatFitsIsReturnedAsItIs()
    {
        Assert.AreEqual("abc" + Emoji, TextClipping.Truncate("abc" + Emoji, 5));
        Assert.AreEqual("abc" + Emoji, TextClipping.Shorten("abc" + Emoji, 5));
    }

    [TestMethod]
    public void AnEmojiAtTheCutIsDroppedWhole()
    {
        Assert.AreEqual("abc", TextClipping.Truncate("abc" + Emoji + "d", 4));
        Assert.AreEqual("abc...", TextClipping.Shorten("abc" + Emoji + "d", 4));
        Assert.AreEqual("abc" + Emoji, TextClipping.Truncate("abc" + Emoji + "d", 5));
    }

    [TestMethod]
    public void AnEmojiSequenceIsNotSplitEither()
    {
        var family = "\U0001F468‍\U0001F469‍\U0001F467"; // man, woman, girl joined: 8 code units, one character
        Assert.AreEqual("ab", TextClipping.Truncate("ab" + family, 7));
        Assert.AreEqual("é", TextClipping.Truncate("éx", 2));
    }

    [TestMethod]
    public void ASingleElementLongerThanTheLimitIsCutAtAWholePair()
    {
        var family = "\U0001F468‍\U0001F469‍\U0001F467";
        Assert.AreEqual("\U0001F468", TextClipping.Truncate(family, 2));
        Assert.AreEqual(string.Empty, TextClipping.Truncate(family, 1));
    }

    [TestMethod]
    public void TheEllipsisIsAddedAfterTrimmingWhenAsked()
    {
        Assert.AreEqual("ab...", TextClipping.Shorten("ab   cd", 4, trimEnd: true));
    }

    [TestMethod]
    public void AByteLimitDropsWholeCharacters()
    {
        Assert.AreEqual(new string('a', 49), TextClipping.TruncateToUtf8Bytes(new string('a', 49) + Emoji, 52));
        Assert.AreEqual(new string('a', 49) + Emoji, TextClipping.TruncateToUtf8Bytes(new string('a', 49) + Emoji, 53));
    }

    private static void AssertNoLoneSurrogate(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(text[index]))
            {
                Assert.Fail($"A lone surrogate U+{(int)text[index]:X4} at {index} of: {text}");
            }
        }
    }
}
