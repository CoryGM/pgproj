using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-490: <c>ADD GENERATED ... AS IDENTITY</c> on a column that is not NOT NULL is refused, as PostgreSQL refuses it (each case checked on PostgreSQL 18). It built,
/// and made the column NOT NULL.
/// </summary>
[TestClass]
public sealed class AddIdentityNullabilityTests
{
    private const string AddIdentity = "ALTER TABLE public.t ALTER COLUMN a ADD GENERATED ALWAYS AS IDENTITY;";

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a int);", "must be declared NOT NULL before identity can be added", DisplayName = "nullable")]
    [DataRow("CREATE TABLE public.t (a int CHECK (a IS NOT NULL));", "must be declared NOT NULL before identity can be added", DisplayName = "a CHECK does not count")]
    [DataRow("CREATE TABLE public.t (a int, b int PRIMARY KEY);", "must be declared NOT NULL before identity can be added", DisplayName = "another column's primary key")]
    [DataRow("CREATE TABLE public.t (a int); ALTER TABLE public.t ADD CONSTRAINT n NOT NULL a NOT VALID;", "has a NOT VALID NOT NULL constraint, which must be validated before identity can be added", DisplayName = "NOT VALID")]
    public void AnIdentityOnAColumnThatMayBeNullIsRefused(string table, string reason)
    {
        var diagnostic = Build(table, "\n" + AddIdentity).Diagnostics.Single();

        Assert.AreEqual($"ALTER TABLE public.t ALTER COLUMN a ADD GENERATED: column a {reason}.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.AreEqual(("/b.sql", 2), (diagnostic.Location?.FilePath, diagnostic.Location?.Line));
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a int NOT NULL);", AddIdentity, DisplayName = "the column's NOT NULL")]
    [DataRow("CREATE TABLE public.t (a int PRIMARY KEY);", AddIdentity, DisplayName = "the column's PRIMARY KEY")]
    [DataRow("CREATE TABLE public.t (a int, b int, PRIMARY KEY (b, a));", AddIdentity, DisplayName = "the table's PRIMARY KEY")]
    [DataRow("CREATE TABLE public.t (a int);", AddIdentity, "ALTER TABLE public.t ADD CONSTRAINT n NOT NULL a;", DisplayName = "a constraint in a file read later")]
    [DataRow("CREATE TABLE public.t (a int);", AddIdentity, "ALTER TABLE ONLY public.t ADD CONSTRAINT k PRIMARY KEY (a);", DisplayName = "a primary key in a file read later")]
    [DataRow("CREATE UNIQUE INDEX i ON public.t (a); CREATE TABLE public.t (a int); ALTER TABLE public.t ADD CONSTRAINT k PRIMARY KEY USING INDEX i;", AddIdentity, DisplayName = "a primary key from an index")]
    [DataRow("CREATE TABLE public.t (a int); ALTER TABLE public.t ALTER COLUMN a SET NOT NULL;", AddIdentity, DisplayName = "SET NOT NULL, which is not modeled")]
    public void AnIdentityOnANotNullColumnIsAccepted(params string[] files)
    {
        var model = Build(files);

        Assert.IsEmpty(model.Diagnostics.Where(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error).Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual("ALWAYS", model.Tables["public.t"].Columns.Single(static column => column.Name == "a").IdentityGeneration);
    }

    private static DatabaseModel Build(params string[] files)
        => new SemanticPipeline().Execute([.. files.Select(static (sql, index) => new PgQueryParser().Parse(sql) with { FilePath = $"/{(char)('a' + index)}.sql" })], ["public"]);
}
