using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-383: text shortened to a fixed length was cut by UTF-16 code units, so a character outside the Basic Multilingual Plane (an emoji) at the cut was
/// split in half. Each test puts an emoji exactly across the cut and asserts that no lone surrogate is left.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TextClippingAtTheCutTests
{
    private const string Emoji = "\U0001F600";

    [TestMethod]
    public void TheCommentsOnlyWarningNeverHoldsHalfACharacter()
    {
        // The warning quotes the statement up to its IS, cut at 200 characters. Names are limited to 63 bytes, so three long ones make the head:
        // `COMMENT ON COLUMN ` (18), the quoted schema and table (62 each) with their dots, the opening quote, 54 letters: the emoji is the 200th and 201st.
        var schema = new string('s', 60);
        var table = new string('t', 60);
        var column = new string('c', 54) + Emoji;
        var oldSql = $"CREATE SCHEMA {schema}; CREATE TABLE {schema}.{table} (id int PRIMARY KEY, \"{column}\" text);";

        var sql = CommentStatementOperation.CommentsOnly(Generate(oldSql, oldSql + $" COMMENT ON COLUMN {schema}.{table}.\"{column}\" IS 'x';"))
            .Operations.Single().GenerateSql();

        Assert.IsTrue(sql.Contains("RAISE WARNING", StringComparison.Ordinal), sql);
        AssertNoLoneSurrogate(sql);
    }

    [TestMethod]
    public void TheDescriptionOfAStepAfterTheCommitNeverHoldsHalfACharacter()
    {
        const string Table = "CREATE TABLE public.t (id integer NOT NULL, email text);\n";
        const string Prefix = "COMMENT ON CONSTRAINT \"t_email_key\" ON \"public\".\"t\" IS '";
        var comment = new string('a', 79 - Prefix.Length) + Emoji;
        var live = Build(Table);
        var project = Build(Table + $"ALTER TABLE public.t ADD CONSTRAINT t_email_key UNIQUE (email) DEFERRABLE INITIALLY DEFERRED;\nCOMMENT ON CONSTRAINT t_email_key ON public.t IS '{comment}';");

        var plan = ConcurrentPublishPlan.Create(Generate(live, project), live, 18, new HashSet<(string, string)>());

        var step = plan.AfterCommit.Single(static step => step.Sql.StartsWith("COMMENT ON CONSTRAINT", StringComparison.Ordinal));
        StringAssert.StartsWith(step.Description, "run COMMENT ON CONSTRAINT");
        AssertNoLoneSurrogate(step.Description);
    }

    [TestMethod]
    public void TheTemporaryNameOfAnIndexNeverHoldsHalfACharacter()
    {
        // 49 letters and an emoji are 53 bytes: dropping the emoji's second half leaves a lone surrogate, which counts as 3 bytes, and fits 52.
        var name = ConcurrentPublishPlan.TemporaryName(new string('a', 49) + Emoji);

        AssertNoLoneSurrogate(name);
        Assert.IsLessThanOrEqualTo(63, System.Text.Encoding.UTF8.GetByteCount(name));
        Assert.AreEqual(new string('a', 49) + "_pgproj_new", name);
    }

    [TestMethod]
    public void TheOldNameOfAnEnumTypeNeverHoldsHalfACharacter()
    {
        var name = EnumSwapRenameOperation.OldName(new string('a', 49) + Emoji);

        AssertNoLoneSurrogate(name);
        Assert.AreEqual(new string('a', 49) + "_pgproj_old", name);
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

    private static OperationBatch Generate(string oldSql, string newSql) => Generate(Build(oldSql), Build(newSql));

    private static OperationBatch Generate(DatabaseModel live, DatabaseModel project)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
