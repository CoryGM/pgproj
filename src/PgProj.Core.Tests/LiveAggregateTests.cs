using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core.Tests;

/// <summary>
/// G-130: a live database's user-defined aggregates are written to the snapshot and to <c>init</c>'s scaffold as <c>CREATE AGGREGATE</c>, in a file of their own under the
/// schema's <c>AGGREGATE</c> folder, and read back as aggregates that compare with a project's.
/// </summary>
[TestClass]
public sealed class LiveAggregateTests
{
    private static readonly LiveFunctionSnapshot Step = new(
        "public",
        "step",
        "CREATE OR REPLACE FUNCTION public.step(s integer, x integer) RETURNS integer LANGUAGE sql AS $$ SELECT s $$",
        IdentityArguments: "s integer, x integer");

    private static LiveAggregateSnapshot Sum() => new(
        "public", "mysum", "integer", "n", -1, "public.step", "integer", 0, null, false, "r", null, null, null, "0", null, null, null, 0, null, false, "r", null, null, "u");

    [TestMethod]
    public void AnOrdinaryAggregateIsWrittenWithOnlyWhatIsNotADefault()
    {
        Assert.AreEqual(
            "CREATE AGGREGATE public.mysum (integer) (SFUNC = public.step, STYPE = integer, INITCOND = '0');",
            LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum()));
    }

    [TestMethod]
    public void EveryOptionIsWritten()
    {
        var sql = LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with
        {
            StateSpace = 64,
            FinalFunction = "public.fin",
            FinalExtra = true,
            FinalModify = "w",
            CombineFunction = "public.cf",
            SerialFunction = "public.sr",
            DeserialFunction = "public.ds",
            MovingStateFunction = "public.msf",
            MovingInverseFunction = "public.mif",
            MovingStateType = "integer",
            MovingStateSpace = 10,
            MovingFinalFunction = "public.mff",
            MovingFinalExtra = true,
            MovingFinalModify = "s",
            MovingInitialValue = "0",
            SortOperator = "pg_catalog.>",
            Parallel = "s",
        });

        foreach (var expected in new[]
        {
            "SSPACE = 64", "FINALFUNC = public.fin", "FINALFUNC_EXTRA", "FINALFUNC_MODIFY = READ_WRITE", "COMBINEFUNC = public.cf", "SERIALFUNC = public.sr", "DESERIALFUNC = public.ds",
            "MSFUNC = public.msf", "MINVFUNC = public.mif", "MSTYPE = integer", "MSSPACE = 10", "MFINALFUNC = public.mff", "MFINALFUNC_EXTRA", "MFINALFUNC_MODIFY = SHAREABLE",
            "MINITCOND = '0'", "SORTOP = OPERATOR(pg_catalog.>)", "PARALLEL = SAFE",
        })
        {
            StringAssert.Contains(sql, expected);
        }
    }

    [TestMethod]
    public void AStarAnOrderedSetAndAHypotheticalAggregateAreWritten()
    {
        var star = LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with { Name = "c", Arguments = string.Empty, InitialValue = null });
        var ordered = LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with { Name = "o", Arguments = "double precision ORDER BY double precision", Kind = "o", DirectArguments = 1, FinalModify = "w", InitialValue = null });
        var hypothetical = LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with { Name = "h", Arguments = "VARIADIC \"any\" ORDER BY VARIADIC \"any\"", Kind = "h", DirectArguments = 1, FinalModify = "w", InitialValue = null });

        StringAssert.Contains(star, "CREATE AGGREGATE public.c (*)");
        StringAssert.Contains(ordered, "(double precision ORDER BY double precision)");
        Assert.IsFalse(ordered.Contains("FINALFUNC_MODIFY", StringComparison.Ordinal), "READ_WRITE is what an ordered-set aggregate gets.");
        StringAssert.Contains(hypothetical, "HYPOTHETICAL");
    }

    [TestMethod]
    public void AnAggregateIsReadBackAndComparesWithTheProjectsOwn()
    {
        var live = Load(Sum());
        var project = new SemanticPipeline().Execute([new PgQueryParser().Parse(
            "CREATE FUNCTION public.step(s integer, x integer) RETURNS integer LANGUAGE sql AS $$ SELECT s $$; CREATE AGGREGATE mysum (int4) (STYPE = integer, SFUNC = step, INITCOND = '0', PARALLEL = UNSAFE);")]);

        var aggregate = live.Aggregates.Values.Single();
        Assert.AreEqual("mysum", aggregate.Name);
        Assert.AreEqual(project.Aggregates.Keys.Single(), aggregate.Key);
        var expected = project.Aggregates.Values.Single().NormalizedOptions;
        Assert.AreEqual(expected["stype"], aggregate.NormalizedOptions["stype"]);
        Assert.AreEqual(expected["initcond"], aggregate.NormalizedOptions["initcond"]);
        Assert.AreEqual(expected.Count, aggregate.NormalizedOptions.Count, "PostgreSQL's defaults are left out of both.");
        Assert.AreEqual(0, live.Diagnostics.Count, string.Join("; ", live.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void TheScaffoldPutsEachAggregateInAFileOfItsOwnUnderItsSchemaAndOverloadsGetANumber()
    {
        var files = LiveDatabaseModelLoader.BuildScaffoldFiles(
            [new LiveSchemaSnapshot("public")], [], [], [], [], [Step], [], [], [], [], [],
            aggregates: [Sum(), Sum() with { Arguments = "text" }]);

        var paths = files.Select(static f => f.RelativePath).Where(static path => path.Contains("Aggregate", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        Assert.AreEqual(2, paths.Length, string.Join(", ", paths));
        StringAssert.StartsWith(paths[0], "Schema/public/Aggregate/mysum");
        var file = files.First(static f => f.RelativePath == "Schema/public/Aggregate/mysum.sql");
        Assert.IsEmpty(new LiveDatabaseModelLoader(new PgQueryParser(), new SemanticBuilder()).FindUnparseableFiles([file]));
    }

    [TestMethod]
    public void AnAggregatesGrantsAndRevokeAreWrittenBesideIt()
    {
        // G-400: a grant or revoke on an aggregate is keyed as a function by its identity arguments, which is how the aggregate's own file is found.
        var grants = new[]
        {
            new LiveGrantSnapshot("public", "function:public.mysum(integer)", "PUBLIC", "REVOKE ALL ON FUNCTION \"public\".\"mysum\"(integer) FROM PUBLIC"),
            new LiveGrantSnapshot("public", "function:public.mysum(integer)", "reader", "GRANT EXECUTE ON FUNCTION \"public\".\"mysum\"(integer) TO \"reader\""),
        };

        var files = LiveDatabaseModelLoader.BuildScaffoldFiles([new LiveSchemaSnapshot("public")], [], [], [], [], [Step], [], grants, [], [], [], aggregates: [Sum()]);

        var aggregateFile = files.Single(static f => f.RelativePath == "Schema/public/Aggregate/mysum.sql").Content;
        StringAssert.Contains(aggregateFile, "CREATE AGGREGATE public.mysum");
        StringAssert.Contains(aggregateFile, "REVOKE ALL ON FUNCTION \"public\".\"mysum\"(integer) FROM PUBLIC;");
        StringAssert.Contains(aggregateFile, "TO \"reader\";");
        Assert.IsFalse(files.Single(static f => f.RelativePath == "Schema/public/public.sql").Content.Contains("REVOKE", StringComparison.Ordinal), "Nothing is left in the schema's file.");
        Assert.IsEmpty(new LiveDatabaseModelLoader(new PgQueryParser(), new SemanticBuilder()).FindUnparseableFiles(files));
    }

    [TestMethod]
    public void AnAggregatesRevokeReadFromTheDatabaseIsTheRevokedDefaultAProjectStatesIt()
    {
        var sql = LiveDatabaseModelLoader.GenerateSnapshotSql(
            [new LiveSchemaSnapshot("public")], [], [], [], functions: [Step], aggregates: [Sum()],
            grants: [new LiveGrantSnapshot("public", "function:public.mysum(integer)", "PUBLIC", "REVOKE ALL ON FUNCTION \"public\".\"mysum\"(integer) FROM PUBLIC")]);
        var live = new LiveDatabaseModelLoader(new PgQueryParser(), new SemanticBuilder()).BuildModelFromSnapshotSql(sql);
        var project = new SemanticPipeline().Execute([new PgQueryParser().Parse(
            "CREATE FUNCTION public.step(s integer, x integer) RETURNS integer LANGUAGE sql AS $$ SELECT s $$; "
            + "CREATE AGGREGATE public.mysum (integer) (SFUNC = public.step, STYPE = integer, INITCOND = '0'); REVOKE EXECUTE ON FUNCTION public.mysum(int) FROM PUBLIC;")]);

        var revoke = live.Grants.Values.Single();
        Assert.IsTrue(revoke.RevokesDefault);
        Assert.AreEqual(project.Grants.Values.Single().Key, revoke.Key, "The same grant a project states, so the diff pairs them.");
        Assert.AreEqual(project.Grants.Values.Single().ObjectKey, revoke.ObjectKey);
    }

    [TestMethod]
    public void ADatabaseWithoutAggregatesScaffoldsNoAggregateFile()
    {
        var files = LiveDatabaseModelLoader.BuildScaffoldFiles([new LiveSchemaSnapshot("public")], [], [], [], [], [Step], [], [], [], [], []);

        Assert.IsFalse(files.Any(static f => f.RelativePath.Contains("Aggregate", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void AnAggregatesCommentIsWrittenAfterItAndReadBack()
    {
        // G-428: named by pg_get_function_identity_arguments' list, as CREATE AGGREGATE is; (*) for none, ORDER BY kept.
        Assert.AreEqual(
            "CREATE AGGREGATE public.mysum (integer) (SFUNC = public.step, STYPE = integer, INITCOND = '0');\nCOMMENT ON AGGREGATE public.mysum (integer) IS 'it''s a sum';",
            LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with { Comment = "it's a sum" }));
        StringAssert.EndsWith(
            LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with { Name = "c", Arguments = string.Empty, InitialValue = null, Comment = "a count" }),
            "\nCOMMENT ON AGGREGATE public.c (*) IS 'a count';");
        StringAssert.EndsWith(
            LiveDatabaseModelLoader.BuildCreateAggregateStatement(Sum() with { Name = "o", Arguments = "double precision ORDER BY double precision", Kind = "o", DirectArguments = 1, FinalModify = "w", InitialValue = null, Comment = "ordered" }),
            "\nCOMMENT ON AGGREGATE public.o (double precision ORDER BY double precision) IS 'ordered';");

        var live = Load(Sum() with { Comment = "it's a sum" });
        Assert.AreEqual("it's a sum", live.Aggregates.Values.Single().Comment);
        Assert.AreEqual(0, live.Diagnostics.Count, string.Join("; ", live.Diagnostics.Select(static d => d.Message)));
        Assert.IsNull(Load(Sum()).Aggregates.Values.Single().Comment);
    }

    [TestMethod]
    public void TheScaffoldWritesAnAggregatesCommentInItsFile()
    {
        var files = LiveDatabaseModelLoader.BuildScaffoldFiles(
            [new LiveSchemaSnapshot("public")], [], [], [], [], [Step], [], [], [], [], [],
            aggregates: [Sum() with { Comment = "the sum" }]);

        var file = files.Single(static f => f.RelativePath == "Schema/public/Aggregate/mysum.sql");
        StringAssert.Contains(file.Content, "COMMENT ON AGGREGATE public.mysum (integer) IS 'the sum';");
    }

    private static DatabaseModel Load(LiveAggregateSnapshot aggregate)
    {
        var sql = LiveDatabaseModelLoader.GenerateSnapshotSql([new LiveSchemaSnapshot("public")], [], [], [], functions: [Step], aggregates: [aggregate]);
        return new LiveDatabaseModelLoader(new PgQueryParser(), new SemanticBuilder()).BuildModelFromSnapshotSql(sql);
    }
}
