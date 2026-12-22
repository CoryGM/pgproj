// G-459 (package P2)
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-281's rule for a change that keeps every value, at its edges: each built-in type's other names, a time type's default precision, an unbounded type made
/// bounded, and a type it cannot read, which is never known to keep every value.
/// </summary>
[TestClass]
public sealed class ColumnTypeWideningRuleTests
{
    [TestMethod]
    [DataRow("smallint", "integer")]
    [DataRow("int", "bigint")]
    [DataRow("real", "double precision")]
    [DataRow("character varying(5)", "character varying(10)")]
    [DataRow("character(5)", "char(10)")]
    [DataRow("bit varying(4)", "bit varying(8)")]
    [DataRow("decimal(10,2)", "decimal(12,2)")]
    [DataRow("timestamp without time zone(3)", "timestamp without time zone(6)")]
    [DataRow("timestamp with time zone(3)", "timestamp with time zone(6)")]
    [DataRow("time without time zone(3)", "time without time zone(6)")]
    [DataRow("time with time zone(3)", "time with time zone(6)")]
    [DataRow("pg_catalog.timetz(2)", "timetz(4)")]
    [DataRow("time(6)", "time")]
    [DataRow("timetz(6)", "timetz")]
    public void ATypesOtherNamesFollowTheRule(string oldType, string newType)
        => Assert.IsTrue(ColumnTypeWidening.KeepsEveryValue(oldType, newType), $"{oldType} -> {newType}");

    [TestMethod]
    [DataRow("varchar", "varchar(5)")]
    [DataRow("bit varying", "bit varying(4)")]
    [DataRow("timetz(4)", "timetz(2)")]
    [DataRow("int4(5)", "int8")]
    [DataRow("int4", "int8(5)")]
    [DataRow("varchar(x)", "varchar(5)")]
    [DataRow("varchar(5)", "varchar(x)")]
    [DataRow(null, "text")]
    [DataRow("varchar(5)", "")]
    [DataRow("varchar(10", "varchar(20)")]
    public void AnUnboundedTypeMadeBoundedOrATypeThatCannotBeReadIsNotKnownToKeepEveryValue(string? oldType, string? newType)
        => Assert.IsFalse(ColumnTypeWidening.KeepsEveryValue(oldType, newType), $"{oldType} -> {newType}");

    [TestMethod]
    public void AColumnsTimeWithTimeZoneFollowsTheRuleToo()
    {
        Assert.IsTrue(ColumnTypeWidening.KeepsEveryValue(Column("timetz(2)"), Column("timetz(4)")));
        Assert.IsFalse(ColumnTypeWidening.KeepsEveryValue(Column("timetz(4)"), Column("timetz(2)")));
    }

    [TestMethod]
    public void NoColumnIsRefusedWithArgumentNullException()
    {
        var column = Column("int");

        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnTypeWidening.KeepsEveryValue(null!, column));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnTypeWidening.KeepsEveryValue(column, null!));
    }

    private static ColumnDefinition Column(string type)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE TABLE public.t (c {type});")]).Tables["public.t"].Columns.Single();
}
