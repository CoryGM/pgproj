using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-398: PostgreSQL accepts only simple expressions in a publication's row filter, and answers anything else at <c>publish</c> with
/// <c>0A000 invalid publication WHERE expression</c>. <c>build</c> reports each restriction the server enforces, naming the publication, the table, and the element.
/// </summary>
[TestClass]
public sealed class PublicationRowFilterSemanticsTests
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TYPE app.state AS ENUM ('on', 'off');
        CREATE DOMAIN app.pos AS int CHECK (VALUE > 0);
        CREATE TYPE app.pair AS (a int, b int);
        CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
        CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1';
        CREATE FUNCTION app.eq(int, int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT $1 = $2';
        CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.eq);
        CREATE TABLE app.t (
            id int PRIMARY KEY, n int, txt text, ts timestamptz,
            st app.state, sts app.state[], d app.pos, c app.pair, ci text COLLATE app.ci);
        ALTER TABLE app.t REPLICA IDENTITY FULL;
        """;

    [TestMethod]
    [DataRow("st = 'on'", "the column st, whose type app.state is user-defined")]
    [DataRow("sts IS NOT NULL", "the column sts, whose type app.state is user-defined")]
    [DataRow("d > 0", "the column d, whose type app.pos is user-defined")]
    [DataRow("(c).a > 0", "the column c, whose type app.pair is user-defined")]
    [DataRow("n::app.pos > 0", "casts to the user-defined type app.pos")]
    [DataRow("app.f(n) > 0", "calls the user-defined function app.f")]
    [DataRow("n OPERATOR(app.===) 1", "uses the user-defined operator app.===")]
    [DataRow("txt COLLATE app.ci = 'a'", "uses the user-defined collation app.ci")]
    [DataRow("ci = 'a'", "the column ci, whose collation app.ci is user-defined")]
    [DataRow("ctid IS NOT NULL", "uses the system column ctid")]
    [DataRow("xmin::text = '1'", "uses the system column xmin")]
    [DataRow("ts < now()", "calls now(), which is not immutable")]
    [DataRow("n > random()", "calls random(), which is not immutable")]
    [DataRow("ts::date < current_date", "uses current_date, which is not immutable")]
    [DataRow("n IN (SELECT 1)", "contains a subquery")]
    [DataRow("n > (SELECT count(*) FROM app.t)", "contains a subquery")]
    [DataRow("n > 0 AND count(*) > 1", "calls the aggregate function count")]
    [DataRow("n > sum(n) OVER ()", "calls a window function")]
    public void ARowFilterPostgreSqlRefusesIsABuildErrorThatNamesThePublicationTheTableAndTheElement(string filter, string element)
    {
        var model = Build($"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({filter});");

        var message = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message;
        StringAssert.Contains(message, "The publication pub_t, table app.t:");
        StringAssert.Contains(message, element);
        StringAssert.Contains(message, "invalid publication WHERE expression");
    }

    [TestMethod]
    [DataRow("n > 0")]
    [DataRow("abs(n) > 0")]
    [DataRow("lower(txt) = 'a'")]
    [DataRow("pg_catalog.lower(txt) = 'a'")]
    [DataRow("txt COLLATE \"C\" = 'a'")]
    [DataRow("n::bigint > 0")]
    [DataRow("n = ANY (ARRAY[1, 2]) AND txt IS NOT NULL")]
    [DataRow("ts < '2020-01-01'")]
    [DataRow("ts AT TIME ZONE 'UTC' < '2020-01-01'")]
    [DataRow("CASE WHEN n > 0 THEN true ELSE false END")]
    [DataRow("coalesce(n, 0) > 0")]
    [DataRow("txt ~ 'a'")]
    public void AFilterOfBuiltInTypesImmutableFunctionsAndPlainComparisonsStaysClean(string filter)
    {
        var model = Build($"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({filter});");

        Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void AUserTypeColumnThatTheFilterDoesNotUseIsNotAnError()
    {
        // The table has an enum, a domain, a composite, and a user-collated column; only the columns the filter reads count.
        var model = Build("CREATE PUBLICATION pub_t FOR TABLE app.t (id, n) WHERE (n > 0);");

        Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void EachProblemIsReportedOncePerTable()
    {
        var model = Build("CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ((st = 'on' OR st = 'off') AND ts < now() AND ts > now());");

        Assert.AreEqual(2, model.Diagnostics.Count(static d => d.Severity == SemanticDiagnosticSeverity.Error), string.Join(" ;; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void EachTableOfThePublicationIsCheckedOnItsOwn()
    {
        var model = Build("CREATE TABLE app.u (id int PRIMARY KEY, v int); CREATE PUBLICATION pub_t FOR TABLE app.u WHERE (v > 0), app.t WHERE (st = 'on');");

        var error = model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "table app.t:");
    }

    [TestMethod]
    public void AnUnqualifiedProjectFunctionOnTheSearchPathIsUserDefined()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(Objects + "CREATE PUBLICATION pub_t FOR TABLE app.t WHERE (f(n) > 0);")], searchPath: ["app"]);

        StringAssert.Contains(model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "calls the user-defined function f");
    }

    [TestMethod]
    public void AFunctionNeitherBuiltInNorDeclaredIsAnErrorUnlessTheProjectDeclaresAnExtension()
    {
        const string filter = "CREATE PUBLICATION pub_t FOR TABLE app.t WHERE (mystery_fn(n) > 0);";

        var without = Build(filter, ["app"]);
        var with = Build("CREATE EXTENSION citext; " + filter, ["app"]);

        var error = without.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "calls the function mystery_fn, which is neither built in nor declared by the project");
        var warning = with.Diagnostics.Single(static d => d.Message.Contains("mystery_fn", StringComparison.Ordinal));
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
    }

    [TestMethod]
    public void ACastToATypeNeitherBuiltInNorDeclaredIsReportedLikeAMissingFunction()
    {
        var model = Build("CREATE PUBLICATION pub_t FOR TABLE app.t WHERE (txt::mystery_type IS NOT NULL);", ["app"]);

        StringAssert.Contains(model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Message, "casts to the type mystery_type, which is neither built in nor declared");
    }

    [TestMethod]
    public void TheErrorIsPlacedAtThePublication()
    {
        var tree = new PgQueryParser().Parse(Objects + "CREATE PUBLICATION pub_t FOR TABLE app.t WHERE (st = 'on');") with { FilePath = "/project/sql/p.sql" };
        var model = new SemanticPipeline().Execute([tree]);

        Assert.AreEqual("/project/sql/p.sql", model.Diagnostics.Single(static d => d.Severity == SemanticDiagnosticSeverity.Error).Location?.FilePath);
    }

    [TestMethod]
    public void ThePublicationWithoutARowFilterIsClean()
    {
        var model = Build("CREATE PUBLICATION pub_t FOR TABLE app.t, app.t; CREATE PUBLICATION pub_s FOR TABLES IN SCHEMA app; CREATE PUBLICATION pub_a FOR ALL TABLES;");

        Assert.IsFalse(model.Diagnostics.Any(static d => d.Message.Contains("row filter", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void EveryNonImmutableFunctionTheCheckNamesIsBuiltIn()
    {
        foreach (var name in PublicationRowFilterCheckPass.NonImmutableFunctions)
        {
            Assert.IsTrue(BuiltInFunctions.IsBuiltIn(name), name);
        }
    }

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Objects + sql)], schemas);
}
