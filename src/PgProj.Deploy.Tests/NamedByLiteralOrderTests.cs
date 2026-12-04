namespace PgProj.Deploy.Tests;

/// <summary>
/// G-373: an object that names another in a string literal PostgreSQL resolves when the object is created, <c>nextval('s')</c> with the sequence found along
/// the search path, or a <c>::regclass</c>, <c>::regtype</c>, <c>::regproc</c> or <c>::regprocedure</c> literal, is created after the object it names and
/// dropped before it. A column's generation expression is read as its default is.
/// </summary>
[TestClass]
public sealed class NamedByLiteralOrderTests
{
    private const string Base = "CREATE SCHEMA app; ";

    private const string F1 = "CREATE FUNCTION app.f1(x int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x';";
    private const string T = "CREATE TABLE app.t (";
    private const string TCreate = "CREATE TABLE \"app\".\"t\" (";
    private const string TDrop = "DROP TABLE \"app\".\"t\";";
    private const string VCreate = "CREATE OR REPLACE VIEW \"app\".\"v\"";
    private const string VDrop = "DROP VIEW \"app\".\"v\"";

    public static IEnumerable<object[]> Cases()
    {
        // nextval('s') of a sequence in public, the default search path, from an object in app.
        yield return ["CREATE VIEW app.v AS SELECT nextval('s') AS n; CREATE SEQUENCE public.s;", "CREATE SEQUENCE \"public\".\"s\"", "DROP SEQUENCE \"public\".\"s\"", VCreate, VDrop];
        yield return ["CREATE VIEW app.v AS SELECT nextval('s') AS n; CREATE SEQUENCE s;", "CREATE SEQUENCE \"public\".\"s\"", "DROP SEQUENCE \"public\".\"s\"", VCreate, VDrop];
        yield return [T + "n bigint DEFAULT nextval('s')); CREATE SEQUENCE s;", "CREATE SEQUENCE \"public\".\"s\"", "DROP SEQUENCE \"public\".\"s\"", TCreate, TDrop];

        // reg* literals.
        yield return [T + "r regclass DEFAULT 'app.t2'::regclass); CREATE TABLE app.t2 (id int);", "CREATE TABLE \"app\".\"t2\"", "DROP TABLE \"app\".\"t2\"", TCreate, TDrop];
        yield return ["CREATE VIEW app.v AS SELECT 'app.t2'::regclass AS r; CREATE TABLE app.t2 (id int);", "CREATE TABLE \"app\".\"t2\"", "DROP TABLE \"app\".\"t2\"", VCreate, VDrop];
        yield return ["CREATE VIEW app.v AS SELECT 'app.mood'::regtype AS t; CREATE TYPE app.mood AS ENUM ('a');", "CREATE TYPE \"app\".\"mood\"", "DROP TYPE \"app\".\"mood\"", VCreate, VDrop];
        yield return ["CREATE VIEW app.v AS SELECT 'app.f1'::regproc AS p; " + F1, "CREATE OR REPLACE FUNCTION \"app\".\"f1\"", "DROP FUNCTION \"app\".\"f1\"", VCreate, VDrop];
        yield return [T + "p regprocedure DEFAULT 'app.f1(int)'::regprocedure); " + F1, "CREATE OR REPLACE FUNCTION \"app\".\"f1\"", "DROP FUNCTION \"app\".\"f1\"", TCreate, TDrop];

        // A generation expression, as a default is read.
        yield return [T + "id int, o oid GENERATED ALWAYS AS (('app.s'::regclass)::oid) STORED); CREATE SEQUENCE app.s;", "CREATE SEQUENCE \"app\".\"s\"", "DROP SEQUENCE \"app\".\"s\"", TCreate, TDrop];
        yield return [T + "id int, o oid GENERATED ALWAYS AS (('app.t2'::regclass)::oid) STORED); CREATE TABLE app.t2 (id int);", "CREATE TABLE \"app\".\"t2\"", "DROP TABLE \"app\".\"t2\"", TCreate, TDrop];
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatALiteralNamesIsCreatedFirst(string extra, string usedCreate, string usedDrop, string userCreate, string userDrop)
        => DependencyOrderAssert.CreatedBefore(Base, extra, usedCreate, userCreate);

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatALiteralNamesIsDroppedLast(string extra, string usedCreate, string usedDrop, string userCreate, string userDrop)
        => DependencyOrderAssert.DroppedBefore(Base, extra, userDrop, usedDrop);

    [TestMethod]
    public void TheSequenceTheSearchPathFindsFirstIsTheOneUsed()
    {
        // With the default path (public), nextval('s') from app names public.s even when app has an s too; the view's own schema's is ordered as well, which
        // only fixes an order (and was the one ordered before G-373).
        var model = DependencyOrderAssert.Build(Base + "CREATE VIEW app.v AS SELECT nextval('s') AS n; CREATE SEQUENCE public.s; CREATE SEQUENCE app.s;");
        var dependencies = new PgProj.Dependencies.DependencyAnalyzer().Analyze(model).GetDependencies("app.v").Select(static node => node.NodeId).ToList();

        CollectionAssert.Contains(dependencies, "public.s", string.Join(", ", dependencies));
        CollectionAssert.Contains(dependencies, "app.s", string.Join(", ", dependencies));
    }

    [TestMethod]
    [DataRow("CAST('app.t2' AS regclass)")]
    [DataRow("regclass 'app.t2'")]
    [DataRow("'\"app\".\"t2\"'::pg_catalog.regclass")]
    public void TheOtherWaysOfWritingTheLiteralAreRead(string literal)
        => DependencyOrderAssert.CreatedBefore(Base, $"CREATE TABLE app.t (r regclass DEFAULT {literal}); CREATE TABLE app.t2 (id int);", "CREATE TABLE \"app\".\"t2\"", TCreate);

    [TestMethod]
    public void ARegOperatorRegCollationAndRegDictionaryLiteralAreRead()
    {
        var model = DependencyOrderAssert.Build(Base
            + "CREATE VIEW app.v AS SELECT 'app.===(integer,integer)'::regoperator AS o, 'ci'::regcollation AS c, 'app.d'::regdictionary AS d; "
            + "CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b'; CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same); "
            + "CREATE COLLATION public.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); "
            + "CREATE TEXT SEARCH DICTIONARY app.d (TEMPLATE = pg_catalog.simple);");
        var dependencies = new PgProj.Dependencies.DependencyAnalyzer().Analyze(model).GetDependencies("app.v").Select(static node => node.NodeId).ToList();

        Assert.IsTrue(dependencies.Any(static id => id.StartsWith("operator:", StringComparison.Ordinal) || id.Contains("===", StringComparison.Ordinal)), string.Join(", ", dependencies));
        CollectionAssert.Contains(dependencies, "collation:public.ci", string.Join(", ", dependencies));
        CollectionAssert.Contains(dependencies, "tsdictionary:app.d", string.Join(", ", dependencies));
    }
}
