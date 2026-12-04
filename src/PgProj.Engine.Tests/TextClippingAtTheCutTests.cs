using Npgsql;

namespace PgProj.Engine.Tests;

/// <summary>
/// G-383: text shortened to a fixed length was cut by UTF-16 code units, so a character outside the Basic Multilingual Plane (an emoji) at the cut was
/// split in half. Each test puts an emoji exactly across the cut and asserts that no lone surrogate is left.
/// </summary>
[TestClass]
public sealed class TextClippingAtTheCutTests
{
    private const string Emoji = "\U0001F600";

    [TestMethod]
    public void TheFailedStatementOfAnErrorNeverHoldsHalfACharacter()
    {
        // The statement is shortened to 120 characters; the emoji is the 120th and 121st.
        var statement = new string('x', 119) + Emoji + new string('y', 50);

        var message = ScriptExecution.DescribeFailedStatement(new PostgresException("syntax error", "ERROR", "ERROR", "42601"), statement);

        StringAssert.Contains(message, "...");
        AssertNoLoneSurrogate(message);
    }

    [TestMethod]
    public void AValueOfTheChangeListNeverHoldsHalfACharacter()
    {
        var value = new string('v', ChangeListText.MaxValueLength - 1) + Emoji + new string('w', 20);

        var text = ChangeListText.FormatValue(value);

        StringAssert.EndsWith(text, "...'");
        AssertNoLoneSurrogate(text);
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
