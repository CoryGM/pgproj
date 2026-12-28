using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-480: a domain's CHECK compares with the form PostgreSQL stores (each stored text below is <c>pg_get_constraintdef</c> on PostgreSQL 18). A cast of
/// <c>VALUE</c> to its own type was dropped only for a domain over a domain, so <c>CHECK (VALUE::integer &gt; 0)</c> over <c>int4</c> differed from what the
/// server keeps; and <c>VALUE</c> over a <c>varchar</c> was not typed as a <c>varchar</c> column is, so the <c>::text</c> PostgreSQL adds was a change.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DomainCheckStoredFormDiffTests
{
    [TestMethod]
    [DataRow("int4", "CHECK (VALUE::integer > 0)", "CHECK ((VALUE > 0))", DisplayName = "a cast to the type VALUE has")]
    [DataRow("int4", "CHECK (VALUE > 0)", "CHECK ((VALUE > 0))", DisplayName = "no cast")]
    [DataRow("varchar", "CHECK (VALUE <> '')", "CHECK (((VALUE)::text <> ''::text))", DisplayName = "varchar")]
    [DataRow("varchar(5)", "CHECK (VALUE <> '')", "CHECK (((VALUE)::text <> ''::text))", DisplayName = "varchar with a length")]
    [DataRow("varchar(5)", "CHECK (VALUE::varchar <> '')", "CHECK ((((VALUE)::character varying)::text <> ''::text))", DisplayName = "a cast that drops the length is kept")]
    [DataRow("int4", "CHECK (VALUE::bigint > 0)", "CHECK (((VALUE)::bigint > 0))", DisplayName = "a cast to another type is kept")]
    [DataRow("numeric(5,2)", "CHECK (VALUE::numeric > 0)", "CHECK (((VALUE)::numeric > (0)::numeric))", DisplayName = "a cast that drops the precision is kept")]
    [DataRow("varchar(50)", "CHECK (length(VALUE) < 10)", "CHECK ((length((VALUE)::text) < 10))", DisplayName = "G-288's example, without a server rendering")]
    public void AWrittenCheckAgainstItsStoredFormIsNoChange(string baseType, string written, string stored)
    {
        var result = new DiffEngine().Execute(Build($"CREATE DOMAIN public.d AS {baseType} {stored};"), Build($"CREATE DOMAIN public.d AS {baseType} {written};"));

        Assert.IsEmpty(result.ModifiedTypes, Describe(result));
    }

    [TestMethod]
    public void ADomainOverAVarcharDomainAgainstItsStoredFormIsNoChange()
    {
        const string Parent = "CREATE DOMAIN public.d2 AS varchar CHECK (VALUE <> ''); ";
        var result = new DiffEngine().Execute(
            Build(Parent + "CREATE DOMAIN public.d5 AS public.d2 CHECK (((VALUE)::text <> 'x'::text));"),
            Build(Parent + "CREATE DOMAIN public.d5 AS public.d2 CHECK (VALUE <> 'x');"));

        Assert.IsEmpty(result.ModifiedTypes, Describe(result));
    }

    /// <summary>A table's CHECK on a value cast to varchar, which PostgreSQL stores with a <c>::text</c> of its own, as for a domain's.</summary>
    [TestMethod]
    [DataRow("c varchar(5) CONSTRAINT ck_c CHECK (c::varchar <> '')", "c varchar(5) CONSTRAINT ck_c CHECK ((((c)::character varying)::text <> ''::text))")]
    [DataRow("n text CONSTRAINT ck_n CHECK (n::varchar(3) <> 'x')", "n text CONSTRAINT ck_n CHECK ((((n)::character varying(3))::text <> 'x'::text))")]
    public void ATableCheckOnAValueCastToVarcharAgainstItsStoredFormIsNoChange(string written, string stored)
    {
        var result = new DiffEngine().Execute(Build($"CREATE TABLE public.ck ({stored});"), Build($"CREATE TABLE public.ck ({written});"));

        Assert.AreEqual(0, result.ModifiedConstraints.Count + result.ModifiedTables.Count, string.Join("; ", result.ModifiedConstraints.Select(static change => change.NodeId)));
    }

    [TestMethod]
    [DataRow("int4", "CHECK (VALUE::integer > 0)", "CHECK ((VALUE > 1))", DisplayName = "another bound")]
    [DataRow("int4", "CHECK (VALUE::integer > 0)", "CHECK (((VALUE)::bigint > 0))", DisplayName = "a cast to another type")]
    [DataRow("varchar(5)", "CHECK (VALUE::varchar <> '')", "CHECK (((VALUE)::text <> ''::text))", DisplayName = "a cast that drops the length, against none")]
    [DataRow("varchar", "CHECK (VALUE <> '')", "CHECK (((VALUE)::text <> 'a'::text))", DisplayName = "another literal")]
    public void ARealDifferenceIsStillAChange(string baseType, string written, string stored)
    {
        var result = new DiffEngine().Execute(Build($"CREATE DOMAIN public.d AS {baseType} {stored};"), Build($"CREATE DOMAIN public.d AS {baseType} {written};"));

        Assert.HasCount(1, result.ModifiedTypes, Describe(result));
    }

    private static string Describe(DiffResult result)
        => string.Join(Environment.NewLine, result.ModifiedTypes.Select(static change => change.NodeId + ": " + string.Join("; ", change.Details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}"))));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
