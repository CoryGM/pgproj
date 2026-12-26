using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-489: a <c>COMMENT ON</c> of any kind whose target the project does not have, or has as another kind, is reported as PostgreSQL refuses it (each case checked on
/// PostgreSQL 18); it was passed over, and <c>publish</c> failed. What PostgreSQL accepts is no error.
/// </summary>
[TestClass]
public sealed class CommentTargetKindTests
{
    private const string Objects = """
        CREATE TABLE public.t (a int NOT NULL, b int CONSTRAINT k CHECK (b > 0), i int GENERATED ALWAYS AS IDENTITY, s serial, CONSTRAINT bn NOT NULL b);
        CREATE TABLE public.p (a int, CONSTRAINT pk CHECK (a > 0)) PARTITION BY LIST (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE VIEW public.v AS SELECT a, b AS bb FROM public.t; CREATE MATERIALIZED VIEW public.m AS SELECT a FROM public.t;
        CREATE SEQUENCE public.sq; CREATE TYPE public.c AS (x int); CREATE TYPE public.e AS ENUM ('a'); CREATE DOMAIN public.d AS int; CREATE INDEX ix ON public.t (a);
        CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS 'begin return new; end';
        CREATE TRIGGER tr BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf(); CREATE TRIGGER ptr BEFORE INSERT ON public.p FOR EACH ROW EXECUTE FUNCTION public.tf();
        CREATE POLICY po ON public.t; CREATE COLLATION public.co (provider = icu, locale = 'und'); CREATE STATISTICS public.st ON a, b FROM public.t;
        CREATE TEXT SEARCH DICTIONARY public.td (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION public.tc (COPY = simple);
        """;

    [TestMethod]
    [DataRow("TYPE public.nope", "the project has no type of that name")]
    [DataRow("DOMAIN public.nope", "the project has no domain of that name")]
    [DataRow("DOMAIN public.e", "public.e is another type, not a domain")]
    [DataRow("VIEW public.nope", "the project has no view of that name")]
    [DataRow("VIEW public.t", "public.t is a table, not a view")]
    [DataRow("VIEW public.m", "public.m is a materialized view, not a view")]
    [DataRow("MATERIALIZED VIEW public.nope", "the project has no materialized view of that name")]
    [DataRow("MATERIALIZED VIEW public.v", "public.v is a view, not a materialized view")]
    [DataRow("SEQUENCE public.nope", "the project has no sequence of that name")]
    [DataRow("SEQUENCE public.t", "public.t is a table, not a sequence")]
    [DataRow("TABLE public.v", "public.v is a view, not a table")]
    [DataRow("TABLE public.sq", "public.sq is a sequence, not a table")]
    [DataRow("TABLE public.c", "public.c is a composite type, not a table")]
    [DataRow("FOREIGN TABLE public.t", "public.t is a table, not a foreign table")]
    [DataRow("INDEX public.t", "public.t is a table, not an index")]
    [DataRow("CONSTRAINT nope ON public.t", "table public.t has no constraint nope")]
    [DataRow("CONSTRAINT nope ON public.v", "public.v has no constraint nope")]
    [DataRow("CONSTRAINT k ON public.nope", "the project has no table public.nope")]
    [DataRow("TRIGGER nope ON public.t", "table public.t has no trigger nope")]
    [DataRow("TRIGGER tr ON public.nope", "the project has no table or view public.nope")]
    [DataRow("POLICY nope ON public.t", "table public.t has no policy nope")]
    [DataRow("COLLATION public.nope", "the project has no collation of that name")]
    [DataRow("STATISTICS public.nope", "the project has no statistics object of that name")]
    [DataRow("TEXT SEARCH DICTIONARY public.nope", "the project has no text search dictionary of that name")]
    [DataRow("TEXT SEARCH CONFIGURATION public.nope", "the project has no text search configuration of that name")]
    [DataRow("COLUMN public.v.zz", "view public.v has no column zz")]
    [DataRow("COLUMN public.v.b", "view public.v has no column b")]
    [DataRow("COLUMN public.m.zz", "materialized view public.m has no column zz")]
    [DataRow("COLUMN public.c.zz", "composite type public.c has no column zz")]
    [DataRow("COLUMN public.d.a", "public.d is a type without columns")]
    public void ATargetTheProjectDoesNotHaveIsAnError(string target, string reason)
    {
        var diagnostic = Build(Objects + $"\nCOMMENT ON {target} IS 'x';").Diagnostics.Single();

        Assert.AreEqual($"COMMENT ON {target}: {reason}.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.AreEqual(9, diagnostic.Location?.Line);
    }

    [TestMethod]
    [DataRow("nope", SemanticDiagnosticSeverity.Warning, DisplayName = "outside the project's schemas")]
    [DataRow("app", SemanticDiagnosticSeverity.Error, DisplayName = "in them, with nothing in it")]
    public void ASchemaTheProjectDoesNotMakeIsReported(string schema, SemanticDiagnosticSeverity severity)
    {
        var diagnostic = Build($"COMMENT ON SCHEMA {schema} IS 'x';", "public", "app").Diagnostics.Single();

        Assert.AreEqual($"COMMENT ON SCHEMA {schema}: the project has no schema of that name.", diagnostic.Message);
        Assert.AreEqual(severity, diagnostic.Severity);
    }

    [TestMethod]
    [DataRow("TABLE public.t")]
    [DataRow("VIEW public.v")]
    [DataRow("MATERIALIZED VIEW public.m")]
    [DataRow("SEQUENCE public.sq")]
    [DataRow("SEQUENCE public.t_i_seq", DisplayName = "an identity's sequence")]
    [DataRow("SEQUENCE public.t_s_seq", DisplayName = "a serial's sequence")]
    [DataRow("TYPE public.c")]
    [DataRow("TYPE public.d", DisplayName = "TYPE of a domain")]
    [DataRow("TYPE public.t", DisplayName = "a table's row type")]
    [DataRow("TYPE public.v", DisplayName = "a view's row type")]
    [DataRow("TYPE int4", DisplayName = "a built-in type")]
    [DataRow("DOMAIN public.d")]
    [DataRow("CONSTRAINT k ON public.t")]
    [DataRow("CONSTRAINT bn ON public.t", DisplayName = "a named NOT NULL")]
    [DataRow("TRIGGER tr ON public.t")]
    [DataRow("POLICY po ON public.t")]
    [DataRow("COLLATION public.co")]
    [DataRow("STATISTICS public.st")]
    [DataRow("TEXT SEARCH DICTIONARY public.td")]
    [DataRow("TEXT SEARCH CONFIGURATION public.tc")]
    [DataRow("COLUMN public.v.bb")]
    [DataRow("COLUMN public.m.a")]
    [DataRow("COLUMN public.c.x")]
    [DataRow("SCHEMA public")]
    [DataRow("SCHEMA pg_catalog")]
    public void ATargetThatIsThereIsNotReported(string target)
        => Assert.IsEmpty(Messages(Build(Objects + $"\nCOMMENT ON {target} IS 'x';")));

    [TestMethod]
    [DataRow("CONSTRAINT pk ON public.p1", "the project declares no constraint pk on table public.p1 itself, so the comment is ignored")]
    [DataRow("TRIGGER ptr ON public.p1", "the project declares no trigger ptr on table public.p1 itself, so the comment is ignored")]
    [DataRow("CONSTRAINT t_a_not_null ON public.t", "the project does not name the NOT NULL constraint of column a, so the comment is ignored; name it (CONSTRAINT t_a_not_null NOT NULL) to give it one")]
    public void ATargetOnlyPostgresHasIsAWarning(string target, string reason)
    {
        var diagnostic = Build(Objects + $"\nCOMMENT ON {target} IS 'x';").Diagnostics.Single();

        Assert.AreEqual($"COMMENT ON {target}: {reason}.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [TestMethod]
    [DataRow("SELECT CASE WHEN true THEN 1 ELSE a END FROM public.b", DisplayName = "a CASE")]
    [DataRow("SELECT current_date", DisplayName = "current_date")]
    [DataRow("SELECT (SELECT max(a) FROM public.b)::int", DisplayName = "a cast subquery")]
    [DataRow("SELECT * FROM (SELECT 1 AS zz) q", DisplayName = "* over a subquery")]
    [DataRow("SELECT * FROM public.b AS q (zz)", DisplayName = "* over renamed columns")]
    [DataRow("WITH b AS (SELECT 1 AS zz) SELECT * FROM b", DisplayName = "* over a WITH query")]
    [DataRow("SELECT * FROM public.l", DisplayName = "* over a table whose columns are not all known")]
    [DataRow("SELECT * FROM public.w", DisplayName = "* over a view that is not certain")]
    public void AViewColumnIsNotReportedWhenItsNamesAreNotCertain(string query)
        => Assert.IsEmpty(Messages(Build("CREATE TABLE public.b (a int); CREATE VIEW public.w AS SELECT current_date; CREATE TABLE public.l (LIKE public.w);"
            + $"CREATE VIEW public.v AS {query}; COMMENT ON COLUMN public.v.zz IS 'x';")).Where(static message => message.StartsWith("COMMENT", StringComparison.Ordinal)));

    [TestMethod]
    [DataRow("SELECT * FROM public.b", DisplayName = "*")]
    [DataRow("SELECT q.* FROM public.w q", DisplayName = "* over a view")]
    [DataRow("SELECT a FROM public.b UNION ALL SELECT 1", DisplayName = "a UNION")]
    [DataRow("VALUES (1)", DisplayName = "VALUES")]
    [DataRow("SELECT count(*), a::text, 1::int, coalesce(a, 1) FROM public.b GROUP BY a", DisplayName = "a function, casts and COALESCE")]
    public void AViewColumnThatCannotBeThereIsReported(string query)
        => CollectionAssert.AreEqual(
            new[] { "COMMENT ON COLUMN public.v.zz: view public.v has no column zz." },
            Messages(Build($"CREATE TABLE public.b (a int); CREATE VIEW public.w AS SELECT a FROM public.b; CREATE VIEW public.v AS {query}; COMMENT ON COLUMN public.v.zz IS 'x';")));

    [TestMethod]
    public void WhatAnExtensionMayHaveMadeIsAWarning()
    {
        var diagnostic = Build("CREATE EXTENSION postgis; COMMENT ON TYPE public.geometry IS 'x';").Diagnostics.Single();

        Assert.AreEqual("COMMENT ON TYPE public.geometry: the project has no type of that name; an extension may have made it.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [TestMethod]
    public void AnUnqualifiedTargetIsFoundAlongTheSearchPath()
    {
        var model = new SemanticPipeline().Execute(
            [new PgQueryParser().Parse("CREATE TABLE app.t (a int CONSTRAINT k CHECK (a > 0)); CREATE POLICY po ON app.t; CREATE TYPE app.e AS ENUM ('a'); CREATE STATISTICS app.st ON a, (a + 1) FROM app.t;"
                + "COMMENT ON CONSTRAINT k ON t IS 'x'; COMMENT ON POLICY po ON t IS 'x'; COMMENT ON TYPE e IS 'x'; COMMENT ON STATISTICS st IS 'x';")],
            ["public", "app"],
            searchPath: ["app", "public"]);

        Assert.IsEmpty(Messages(model));
    }

    private static DatabaseModel Build(string sql, params string[] schemas)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = "/a.sql" }], schemas.Length == 0 ? ["public"] : schemas);

    private static string[] Messages(DatabaseModel model) => [.. model.Diagnostics.Select(static diagnostic => diagnostic.Message)];
}
