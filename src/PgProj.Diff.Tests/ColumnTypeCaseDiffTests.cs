using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-362: a column's type was compared with letter case ignored, so a change between two types that only case or quoting sets apart (<c>"Mood"</c> and
/// <c>mood</c>, <c>"S".m</c> and <c>s.m</c>, a user <c>"Text"</c> and the built-in <c>text</c>) was never reported. A type's name is compared as PostgreSQL
/// compares it now: exactly, the built-in spellings (<c>integer</c>, <c>int4</c>, <c>character varying</c>) being one only when they are written unquoted.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ColumnTypeCaseDiffTests
{
    private const string Types =
        "CREATE SCHEMA s; CREATE SCHEMA \"S\"; CREATE SCHEMA \"Public\"; "
        + "CREATE TYPE public.\"Mood\" AS ENUM ('a'); CREATE TYPE public.mood AS ENUM ('a'); "
        + "CREATE TYPE s.\"Mood\" AS ENUM ('a'); CREATE TYPE s.mood AS ENUM ('a'); CREATE TYPE s.m AS ENUM ('a'); CREATE TYPE \"S\".m AS ENUM ('a'); "
        + "CREATE TYPE \"Public\".mood AS ENUM ('a'); CREATE TYPE public.\"Text\" AS ENUM ('a'); CREATE TYPE public.\"Integer\" AS ENUM ('a'); "
        + "CREATE DOMAIN public.\"D\" AS text; CREATE DOMAIN public.d AS text; ";

    [TestMethod]
    [DataRow("\"Mood\"", "mood")]
    [DataRow("public.\"Mood\"", "public.mood")]
    [DataRow("s.\"Mood\"", "s.mood")]
    [DataRow("\"S\".m", "s.m")]
    [DataRow("\"Mood\"[]", "mood[]")]
    [DataRow("\"Public\".mood", "public.mood")]
    [DataRow("\"Text\"", "text")]
    [DataRow("\"Integer\"", "integer")]
    [DataRow("\"D\"", "d")]
    public void ATypeThatOnlyCaseOrQuotingSetsApartIsAChange(string oldType, string newType)
    {
        var forward = new DiffEngine().Execute(BuildModel(oldType), BuildModel(newType));
        var backward = new DiffEngine().Execute(BuildModel(newType), BuildModel(oldType));

        Assert.HasCount(1, forward.ModifiedColumns, $"{oldType} -> {newType}");
        Assert.HasCount(1, backward.ModifiedColumns, $"{newType} -> {oldType}");
    }

    [TestMethod]
    [DataRow("mood", "MOOD")]
    [DataRow("\"mood\"", "mood")]
    [DataRow("public.mood", "PUBLIC.Mood")]
    [DataRow("\"public\".\"mood\"", "mood")]
    [DataRow("\"Mood\"", "public.\"Mood\"")]
    [DataRow("s.\"Mood\"", "S.\"Mood\"")]
    [DataRow("\"Mood\"[]", "public.\"Mood\"[]")]
    [DataRow("text", "TEXT")]
    [DataRow("text", "\"text\"")]
    [DataRow("integer", "INT4")]
    [DataRow("integer", "\"int4\"")]
    [DataRow("varchar(10)", "CHARACTER VARYING(10)")]
    [DataRow("timestamptz", "TIMESTAMP WITH TIME ZONE")]
    [DataRow("d", "D")]
    public void TheSameTypeWrittenAnotherWayIsNoChange(string oldType, string newType)
    {
        Assert.IsEmpty(new DiffEngine().Execute(BuildModel(oldType), BuildModel(newType)).ModifiedColumns, $"{oldType} -> {newType}");
        Assert.IsEmpty(new DiffEngine().Execute(BuildModel(newType), BuildModel(oldType)).ModifiedColumns, $"{newType} -> {oldType}");
    }

    private static DatabaseModel BuildModel(string type)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Types + $"CREATE TABLE public.t (c {type});")]);
}
