namespace PgProj.Deploy.Tests;

/// <summary>
/// G-370: a routine parameter's <c>DEFAULT</c> is resolved when the routine is created, so what it names (a function, a type in a cast, a sequence, a
/// collation, an operator, a text search configuration) is created first and dropped after the routine.
/// </summary>
[TestClass]
public sealed class RoutineParameterDefaultOrderTests
{
    private const string Base = "CREATE SCHEMA app; ";

    private const string F1 = "CREATE FUNCTION app.f1(x int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x';";
    private const string Mood = "CREATE TYPE app.mood AS ENUM ('a');";
    private const string Seq = "CREATE SEQUENCE app.s;";
    private const string Ci = "CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);";
    private const string Op = "CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b'; CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same);";
    private const string Cfg = "CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple);";

    public static IEnumerable<object[]> Cases()
    {
        foreach (var (header, user, userDrop) in new[]
        {
            ("CREATE FUNCTION app.f(x {0}) RETURNS int LANGUAGE sql AS 'SELECT 1';", "CREATE OR REPLACE FUNCTION \"app\".\"f\"(", "DROP FUNCTION \"app\".\"f\"("),
            ("CREATE FUNCTION app.f(x {0}) RETURNS int LANGUAGE plpgsql AS $$BEGIN RETURN 1; END$$;", "CREATE OR REPLACE FUNCTION \"app\".\"f\"(", "DROP FUNCTION \"app\".\"f\"("),
            ("CREATE PROCEDURE app.p(x {0}) LANGUAGE sql AS 'SELECT 1';", "CREATE OR REPLACE PROCEDURE \"app\".\"p\"", "DROP PROCEDURE \"app\".\"p\""),
        })
        {
            yield return [string.Format(header, "int DEFAULT app.f1(1)") + F1, "CREATE OR REPLACE FUNCTION \"app\".\"f1\"(", "DROP FUNCTION \"app\".\"f1\"(", user, userDrop];
            yield return [string.Format(header, "text DEFAULT ('a'::app.mood)::text") + Mood, "CREATE TYPE \"app\".\"mood\"", "DROP TYPE \"app\".\"mood\"", user, userDrop];
            yield return [string.Format(header, "bigint DEFAULT nextval('app.s')") + Seq, "CREATE SEQUENCE \"app\".\"s\"", "DROP SEQUENCE \"app\".\"s\"", user, userDrop];
            yield return [string.Format(header, "text DEFAULT ('a' COLLATE app.ci)") + Ci, "CREATE COLLATION", "DROP COLLATION", user, userDrop];
            yield return [string.Format(header, "boolean DEFAULT (1 OPERATOR(app.===) 1)") + Op, "CREATE OPERATOR", "DROP OPERATOR", user, userDrop];
            yield return [string.Format(header, "tsvector DEFAULT to_tsvector('app.cfg', 'a')") + Cfg, "CREATE TEXT SEARCH CONFIGURATION", "DROP TEXT SEARCH CONFIGURATION", user, userDrop];
        }
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatADefaultNamesIsCreatedBeforeTheRoutine(string extra, string usedCreate, string usedDrop, string userCreate, string userDrop)
        => DependencyOrderAssert.CreatedBefore(Base, extra, usedCreate, userCreate);

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void TheRoutineIsDroppedBeforeWhatItsDefaultNames(string extra, string usedCreate, string usedDrop, string userCreate, string userDrop)
        => DependencyOrderAssert.DroppedBefore(Base, extra, userDrop, usedDrop);
}
