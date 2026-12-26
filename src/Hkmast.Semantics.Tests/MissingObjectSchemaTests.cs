using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>G-486: warnings about missing objects look in the right schema.</summary>
[TestClass]
public sealed class MissingObjectSchemaTests
{
    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string[] Messages(DatabaseModel model, string source)
        => model.Diagnostics.Where(diagnostic => diagnostic.Source == source).Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    [DataRow("CONSTRAINT fk FOREIGN KEY (pid) REFERENCES b.p (id)", DisplayName = "a table constraint")]
    [DataRow("FOREIGN KEY (pid) REFERENCES b.p (id)", DisplayName = "an unnamed one")]
    public void AForeignKeyToAnotherSchemaLooksForItsColumnsInThatSchema(string foreignKey)
    {
        // Act: a.p has no id, b.p does; the key references b.p. It warned of a missing column id on a.p.
        var model = Build($"CREATE SCHEMA a; CREATE SCHEMA b; CREATE TABLE b.p (id int PRIMARY KEY); CREATE TABLE a.p (x int); CREATE TABLE a.c (pid int, {foreignKey});");

        // Assert
        Assert.IsEmpty(Messages(model, "SemanticBinder"));
    }

    [TestMethod]
    public void AForeignKeyToAMissingColumnInAnotherSchemaNamesThatTable()
    {
        // Act
        var model = Build("CREATE SCHEMA a; CREATE SCHEMA b; CREATE TABLE b.p (id int PRIMARY KEY); CREATE TABLE a.p (nope int); CREATE TABLE a.c (pid int, CONSTRAINT fk FOREIGN KEY (pid) REFERENCES b.p (nope));");

        // Assert
        CollectionAssert.AreEqual(new[] { "Constraint 'a.c.fk' references missing foreign key column 'nope' on table 'b.p'." }, Messages(model, "SemanticBinder"));
    }

    [TestMethod]
    public void APlpgsqlBodyReadingAMissingTableInASchemaDeclaredOnlyByCreateSchemaIsWarned()
    {
        // Act: app has nothing in it but its CREATE SCHEMA; the function fails when it runs. There was no warning, as for a schema of another system.
        var model = Build("CREATE SCHEMA app; CREATE FUNCTION public.f() RETURNS void LANGUAGE plpgsql AS $$ BEGIN PERFORM 1 FROM app.missing; END $$;");

        // Assert
        CollectionAssert.AreEqual(
            new[] { "The PL/pgSQL body of function 'public.f()' names table or view 'app.missing', which the project does not define." },
            Messages(model, "PlpgsqlBodyReferencePass"));
    }

    [TestMethod]
    public void ASchemaTheProjectDoesNotDeclareIsStillLeftAlone()
    {
        // Act: cron is another system's schema.
        var model = Build("CREATE FUNCTION public.f() RETURNS void LANGUAGE plpgsql AS $$ BEGIN PERFORM 1 FROM cron.job; END $$;");

        // Assert
        Assert.IsEmpty(Messages(model, "PlpgsqlBodyReferencePass"));
    }
}
