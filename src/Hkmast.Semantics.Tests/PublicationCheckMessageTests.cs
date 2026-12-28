// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-398, G-402, G-403: what <c>build</c> says about a publication PostgreSQL refuses or whose tables' <c>UPDATE</c> and <c>DELETE</c> would fail, in full, and how a
/// publication's options are put in the form two spellings share (G-134).
/// </summary>
[TestClass]
public sealed class PublicationCheckMessageTests
{
    private const string Rule = "PostgreSQL accepts only columns of built-in types, constants, built-in operators, built-in collations, and immutable built-in functions in a row filter, so publish would fail with 'invalid publication WHERE expression'.";

    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TYPE public.mood AS ENUM ('a');
        CREATE TYPE app.amood AS ENUM ('a');
        CREATE COLLATION public.pci (provider = icu, locale = 'und');
        CREATE COLLATION app.aci (provider = icu, locale = 'und');
        CREATE AGGREGATE app.myagg(integer) (SFUNC = int4pl, STYPE = integer);
        CREATE FUNCTION app.f(int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT $1';
        CREATE TABLE app.t (id int PRIMARY KEY, n int, txt text);
        ALTER TABLE app.t REPLICA IDENTITY FULL;

        """;

    [TestMethod]
    [DataRow("array_agg"), DataRow("avg"), DataRow("bit_and"), DataRow("bit_or"), DataRow("bit_xor"), DataRow("bool_and"), DataRow("bool_or"), DataRow("corr")]
    [DataRow("count"), DataRow("covar_pop"), DataRow("covar_samp"), DataRow("every"), DataRow("json_agg"), DataRow("json_object_agg"), DataRow("jsonb_agg")]
    [DataRow("jsonb_object_agg"), DataRow("max"), DataRow("min"), DataRow("mode"), DataRow("percentile_cont"), DataRow("percentile_disc"), DataRow("stddev")]
    [DataRow("stddev_pop"), DataRow("stddev_samp"), DataRow("string_agg"), DataRow("sum"), DataRow("var_pop"), DataRow("var_samp"), DataRow("variance"), DataRow("xmlagg")]
    public void EachBuiltInAggregateIsRefusedInARowFilter(string aggregate)
    {
        // Act
        var model = Build($"CREATE PUBLICATION p FOR TABLE app.t WHERE ({aggregate}(n) IS NOT NULL);");

        // Assert
        Assert.AreEqual($"The publication p, table app.t: its row filter calls the aggregate function {aggregate}. {Rule}", Errors(model).Single());
    }

    [TestMethod]
    [DataRow("regr_count(*) > 0", "regr_count")]
    [DataRow("regr_avgx(DISTINCT n, n) > 0", "regr_avgx")]
    [DataRow("regr_sxx(n, n) FILTER (WHERE n > 0) > 0", "regr_sxx")]
    [DataRow("regr_syy(n, n ORDER BY n) > 0", "regr_syy")]
    public void ACallWrittenAsAnAggregatesIsRefusedThoughItsNameIsNotListed(string filter, string name)
    {
        // Act
        var model = Build($"CREATE PUBLICATION p FOR TABLE app.t WHERE ({filter});");

        // Assert
        Assert.AreEqual($"The publication p, table app.t: its row filter calls the aggregate function {name}. {Rule}", Errors(model).Single());
    }

    [TestMethod]
    [DataRow("ctid"), DataRow("xmin"), DataRow("xmax"), DataRow("cmin"), DataRow("cmax"), DataRow("tableoid")]
    public void EachSystemColumnIsRefusedInARowFilter(string column)
    {
        // Act
        var model = Build($"CREATE PUBLICATION p FOR TABLE app.t WHERE ({column} IS NOT NULL);");

        // Assert
        Assert.AreEqual($"The publication p, table app.t: its row filter uses the system column {column}. {Rule}", Errors(model).Single());
    }

    [TestMethod]
    [DataRow("n::pg_catalog.nonexistent_t IS NOT NULL", "casts to the type nonexistent_t, which is neither built in nor declared by the project")]
    [DataRow("n::pg_catalog.mood IS NOT NULL", "casts to the type mood, which is neither built in nor declared by the project")]
    [DataRow("n::nope.t IS NOT NULL", "casts to the type nope.t, which is neither built in nor declared by the project")]
    [DataRow("x.now() > '2020-01-01'", "calls the function x.now, which is neither built in nor declared by the project")]
    [DataRow("\"PG_CATALOG\".lower(txt) = ''", "calls the function PG_CATALOG.lower, which is neither built in nor declared by the project")]
    public void AnElementNeitherBuiltInNorDeclaredIsNamedAsWrittenOnce(string filter, string problem)
    {
        // Act: CREATE EXTENSION makes such a name a warning (it may be the extension's), and pg_catalog's types are found only there.
        var model = Build($"CREATE EXTENSION citext; CREATE PUBLICATION p FOR TABLE app.t WHERE ({filter});");

        // Assert
        var diagnostics = model.Diagnostics.Where(static d => d.Source == "PublicationRowFilterCheckPass").ToArray();
        Assert.AreEqual(1, diagnostics.Length, string.Join(" | ", diagnostics.Select(static d => d.Message)));
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, diagnostics[0].Severity);
        Assert.AreEqual($"The publication p, table app.t: its row filter {problem}. {Rule}", diagnostics[0].Message);
    }

    [TestMethod]
    [DataRow("n::mood IS NOT NULL", "casts to the user-defined type mood")]
    [DataRow("app.myagg(n) > 0", "calls the user-defined function app.myagg")]
    [DataRow("app.f(n) > 0", "calls the user-defined function app.f")]
    [DataRow("txt COLLATE pci = ''", "uses the user-defined collation pci")]
    public void AUserDefinedElementIsRefusedOnce(string filter, string problem)
    {
        // Act
        var model = Build($"CREATE PUBLICATION p FOR TABLE app.t WHERE ({filter});");

        // Assert
        Assert.AreEqual($"The publication p, table app.t: its row filter {problem}. {Rule}", Errors(model).Single());
        Assert.AreEqual(1, model.Diagnostics.Count(static d => d.Source == "PublicationRowFilterCheckPass"));
    }

    [TestMethod]
    [DataRow("n::amood IS NOT NULL")]
    [DataRow("txt COLLATE aci = ''")]
    public void ATypeOrCollationOfTheTablesSchemaOffTheSearchPathIsRefused(string filter)
    {
        // Act: PostgreSQL refuses it either way (not found on the path, or a user-defined one), even with an extension declared.
        var model = Build($"CREATE EXTENSION citext; CREATE PUBLICATION p FOR TABLE app.t WHERE ({filter});");

        // Assert
        var diagnostic = model.Diagnostics.Single(static d => d.Source == "PublicationRowFilterCheckPass");
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity, diagnostic.Message);
    }

    [TestMethod]
    public void ACastToAnExtensionsTypeOnATableTheProjectDoesNotDeclareIsAWarning()
    {
        // Act: with no table there is no schema of the table's to look in.
        var model = Build("CREATE EXTENSION citext; CREATE PUBLICATION p FOR TABLE app.nope WHERE (n::citext IS NOT NULL);");

        // Assert
        var diagnostic = model.Diagnostics.Single(static d => d.Source == "PublicationRowFilterCheckPass");
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.AreEqual($"The publication p, table app.nope: its row filter casts to the type citext, which is neither built in nor declared by the project. {Rule}", diagnostic.Message);
    }

    [TestMethod]
    public void AColumnOfATypeNeitherBuiltInNorDeclaredIsNamed()
    {
        // Act
        var model = Build("CREATE TABLE app.u (id int PRIMARY KEY, x nope.thing); ALTER TABLE app.u REPLICA IDENTITY FULL; CREATE PUBLICATION p FOR TABLE app.u WHERE (x IS NOT NULL);");

        // Assert
        var diagnostic = model.Diagnostics.Single(static d => d.Source == "PublicationRowFilterCheckPass");
        Assert.AreEqual($"The publication p, table app.u: its row filter uses the column x, whose type nope.thing is neither built in nor declared by the project. {Rule}", diagnostic.Message);
    }

    [TestMethod]
    public void AKeylessTableIsOneWarningThatSaysWhyAndWhatFails()
    {
        // Act
        var model = Build("CREATE TABLE app.k (n int); CREATE PUBLICATION p FOR TABLE app.k WHERE (n > 0);");

        // Assert: its filter gets no second warning.
        Assert.AreEqual(
            "The publication p, table app.k: the table has no replica identity key (it has no primary key and its replica identity is the default), and the publication publishes update and delete, "
            + "so PostgreSQL fails the table's update and delete with 'cannot update table \"k\" because it does not have a replica identity and publishes updates', whatever the publication's row filter. "
            + "publish succeeds, but the application's statements fail: add a primary key, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
            ReplicaIdentityWarnings(model).Single());
    }

    [TestMethod]
    public void ATableWhoseIdentityIsNothingPublishingDeletesIsWarnedAboutItsDeletes()
    {
        // Act
        var model = Build("CREATE TABLE app.k (id int PRIMARY KEY); ALTER TABLE app.k REPLICA IDENTITY NOTHING; CREATE PUBLICATION p FOR TABLE app.k WITH (publish = 'insert, delete');");

        // Assert
        Assert.AreEqual(
            "The publication p, table app.k: the table has no replica identity key (its replica identity is NOTHING), and the publication publishes delete, "
            + "so PostgreSQL fails the table's delete with 'cannot delete from table \"k\" because it does not have a replica identity and publishes deletes', whatever the publication's row filter. "
            + "publish succeeds, but the application's statements fail: add a primary key, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
            ReplicaIdentityWarnings(model).Single());
    }

    [TestMethod]
    public void AFilterOnAColumnOutsideThePrimaryKeyIsWarnedAboutInFull()
    {
        // Act
        var model = Build("CREATE TABLE app.k (id int, id2 int, a int, PRIMARY KEY (id, id2)); CREATE PUBLICATION p FOR TABLE app.k WHERE (a > 0);");

        // Assert
        Assert.AreEqual(
            "The publication p, table app.k: its row filter uses the column a, which is not in the replica identity (the replica identity is the primary key (id, id2)). "
            + "The publication publishes update and delete, and PostgreSQL then fails the table's update and delete with 'cannot update table'. "
            + "publish succeeds, but the application's statements fail: use only replica identity columns in the filter, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
            ReplicaIdentityWarnings(model).Single());
    }

    [TestMethod]
    public void AFilterOnColumnsOutsideAnIndexPublishingDeletesNamesThemAll()
    {
        // Act: the primary key's own index as the identity.
        var model = Build("CREATE TABLE app.k (id int PRIMARY KEY, a int, b int); ALTER TABLE app.k REPLICA IDENTITY USING INDEX k_pkey; CREATE PUBLICATION p FOR TABLE app.k WHERE (b > 0 AND a > 0 AND id > 0) WITH (publish = 'delete');");

        // Assert
        Assert.AreEqual(
            "The publication p, table app.k: its row filter uses the columns a, b, which are not in the replica identity (the replica identity index covers only (id)). "
            + "The publication publishes delete, and PostgreSQL then fails the table's delete with 'cannot delete from table'. "
            + "publish succeeds, but the application's statements fail: use only replica identity columns in the filter, set REPLICA IDENTITY FULL or USING INDEX, or leave update and delete out of the publication's 'publish' option.",
            ReplicaIdentityWarnings(model).Single());
    }

    [TestMethod]
    public void AUniqueConstraintsIndexAsTheIdentityCoversItsColumns()
    {
        // Act
        var model = Build("CREATE TABLE app.k (id int PRIMARY KEY, b int, CONSTRAINT k_b_key UNIQUE (b)); ALTER TABLE app.k REPLICA IDENTITY USING INDEX k_b_key; CREATE PUBLICATION p FOR TABLE app.k WHERE (b > 0);");

        // Assert
        Assert.IsEmpty(ReplicaIdentityWarnings(model));
    }

    [TestMethod]
    public void TheIdentityIndexIsTheTablesOwnNotAnotherIndexOfIt()
    {
        // Act: a plain index of the table comes first.
        var model = Build("CREATE TABLE app.k (id int PRIMARY KEY, a int, c int); CREATE INDEX k_plain ON app.k (c); CREATE UNIQUE INDEX k_a ON app.k (a); ALTER TABLE app.k REPLICA IDENTITY USING INDEX k_a; CREATE PUBLICATION p FOR TABLE app.k WHERE (a > 0);");

        // Assert
        Assert.IsEmpty(ReplicaIdentityWarnings(model));
    }

    [TestMethod]
    public void AnIdentityIndexTheProjectDoesNotDeclareCoversNothing()
    {
        // Act
        var model = Build("CREATE TABLE app.k (id int PRIMARY KEY, a int); ALTER TABLE app.k REPLICA IDENTITY USING INDEX nope_idx; CREATE PUBLICATION p FOR TABLE app.k WHERE (a > 0);");

        // Assert
        StringAssert.Contains(ReplicaIdentityWarnings(model).Single(), "uses the column a, which is not in the replica identity (the replica identity index covers only ()).");
    }

    [TestMethod]
    public void AFilterOnATableTheProjectDoesNotDeclareOrOnAPartitionedTableIsNotChecked()
    {
        // Act
        var model = Build("""
            CREATE TABLE app.part (id int, a int, PRIMARY KEY (id)) PARTITION BY RANGE (id);
            CREATE PUBLICATION p FOR TABLE app.nope WHERE (a > 0), app.part WHERE (a > 0);
            """);

        // Assert
        Assert.IsEmpty(ReplicaIdentityWarnings(model));
    }

    [TestMethod]
    public void PublishGeneratedColumnsNoneIsLeftOutAndAnotherValueIsKept()
    {
        // Act
        var none = PublicationOptions.Normalize(new Dictionary<string, string> { ["publish_generated_columns"] = " None " });
        var stored = PublicationOptions.Normalize(new Dictionary<string, string> { ["publish_generated_columns"] = " Stored " });

        // Assert
        Assert.IsEmpty(none);
        Assert.AreEqual("stored", stored["publish_generated_columns"]);
    }

    [TestMethod]
    [DataRow("true"), DataRow("on"), DataRow("1"), DataRow("yes"), DataRow("t"), DataRow(" ON ")]
    public void EachSpellingOfTrueIsTrue(string value)
    {
        // Act
        var normalized = PublicationOptions.Normalize(new Dictionary<string, string> { ["publish_via_partition_root"] = value });

        // Assert
        Assert.AreEqual("true", normalized["publish_via_partition_root"]);
    }

    [TestMethod]
    [DataRow("false"), DataRow("off"), DataRow("0"), DataRow("no")]
    public void EachSpellingOfFalseIsLeftOut(string value)
    {
        // Act / Assert
        Assert.IsEmpty(PublicationOptions.Normalize(new Dictionary<string, string> { ["publish_via_partition_root"] = value }));
    }

    private static string[] Errors(DatabaseModel model)
        => [.. model.Diagnostics.Where(static d => d.Severity == SemanticDiagnosticSeverity.Error).Select(static d => d.Message)];

    private static string[] ReplicaIdentityWarnings(DatabaseModel model)
        => [.. model.Diagnostics.Where(static d => d.Source == "PublicationReplicaIdentityCheckPass").Select(static d => d.Message)];

    private static DatabaseModel Build(string statements)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Objects + statements)]);
}
