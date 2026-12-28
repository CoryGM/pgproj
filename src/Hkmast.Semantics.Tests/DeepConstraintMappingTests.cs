// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: what <c>DeepConstraintMappingPass</c> does with a constraint: a foreign key without a column list takes its target's primary key, found in the
/// target's own schema, and is refused where that cannot be done; a table that is not there is reported, schema by schema; and a function an element of
/// <c>CREATE SCHEMA</c> calls is that schema's only when it has one of that name.
/// </summary>
[TestClass]
public sealed class DeepConstraintMappingTests
{
    private const string File = "/project/sql/constraints.sql";

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }]);

    private static string[] Messages(DatabaseModel model) => model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    public void AForeignKeyWithoutColumnsTakesThePrimaryKeyOfItsTargetInTheTargetsSchema()
    {
        var model = Build("""
            CREATE SCHEMA a;
            CREATE SCHEMA b;
            CREATE TABLE a.p (code text PRIMARY KEY);
            CREATE TABLE b.p (id int PRIMARY KEY);
            CREATE TABLE a.c (pid int REFERENCES b.p);
            """);

        CollectionAssert.AreEqual(new[] { "id" }, model.Constraints["a.c.c_pid_fkey"].ForeignKeyReferencedColumns.ToArray());
        Assert.IsFalse(model.HasErrors, string.Join(Environment.NewLine, Messages(model)));
    }

    [TestMethod]
    public void AForeignKeyWithoutColumnsToATableWithNoPrimaryKeyIsRefusedAtTheTablesName()
    {
        var model = Build("""
            CREATE TABLE public.p (id int);
            CREATE TABLE public.c (pid int REFERENCES public.p);
            """);

        var foreignKey = model.Constraints["public.c.c_pid_fkey"];
        var refusal = model.Diagnostics.Single(static diagnostic => diagnostic.Message.StartsWith("Foreign key 'public.c.c_pid_fkey' omits its referenced columns", StringComparison.Ordinal));
        Assert.AreEqual("Foreign key 'public.c.c_pid_fkey' omits its referenced columns, but table 'public.p' has no primary key to reference.", refusal.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, refusal.Severity);
        Assert.IsNotNull(foreignKey.ReferencedTableLocation);
        Assert.AreNotEqual(foreignKey.Location, foreignKey.ReferencedTableLocation);
        Assert.AreEqual(foreignKey.ReferencedTableLocation, refusal.Location);
    }

    [TestMethod]
    public void AForeignKeyWithoutColumnsOfAnotherCountThanThePrimaryKeyIsRefusedAndTakesNone()
    {
        var model = Build("""
            CREATE TABLE public.p (a int, b int, PRIMARY KEY (a, b));
            CREATE TABLE public.c (x int, FOREIGN KEY (x) REFERENCES public.p);
            """);

        CollectionAssert.Contains(Messages(model), "Foreign key 'public.c.c_x_fkey' has 1 column(s) but the primary key of 'public.p' has 2.");
        Assert.IsEmpty(model.Constraints["public.c.c_x_fkey"].ForeignKeyReferencedColumns);
    }

    [TestMethod]
    public void AConstraintOnATableThatIsNotThereIsReported()
    {
        var model = Build("ALTER TABLE public.nope ADD CONSTRAINT nope_check CHECK (a > 0);");

        var report = model.Diagnostics.Single(static diagnostic => diagnostic.Source == nameof(DeepConstraintMappingPass) && diagnostic.Message.Contains("missing table", StringComparison.Ordinal));
        Assert.AreEqual("Constraint 'public.nope.nope_check' references missing table 'public.nope'.", report.Message);
    }

    [TestMethod]
    public void ATableOfTheSameNameInAnotherSchemaIsNotTheForeignKeysTable()
    {
        var model = Build("""
            CREATE SCHEMA a;
            CREATE TABLE a.p (id int PRIMARY KEY);
            CREATE TABLE a.c (pid int REFERENCES b.p (id));
            """);

        CollectionAssert.Contains(Messages(model), "Constraint 'a.c.c_pid_fkey' references missing foreign key table 'b.p'.");
    }

    [TestMethod]
    public void AForeignKeyToATableThatIsNotThereNamesItWithItsSchema()
    {
        var model = Build("CREATE TABLE public.c (pid int REFERENCES nope (id));");

        CollectionAssert.Contains(model.Constraints["public.c.c_pid_fkey"].ReferencedTables.ToArray(), "public.nope");
    }

    [TestMethod]
    public void EachConstraintIsOfItsKindByItsSqlName()
    {
        var model = Build("""
            CREATE TABLE public.p (id int PRIMARY KEY, code text UNIQUE, n int CHECK (n > 0), r int4range, EXCLUDE USING gist (r WITH &&));
            CREATE TABLE public.c (pid int REFERENCES public.p (id));
            """);

        CollectionAssert.AreEquivalent(
            new[] { "primary key", "unique", "check", "exclude", "foreign key" },
            model.Constraints.Values.Select(static constraint => constraint.ConstraintType).ToArray(),
            string.Join(", ", model.Constraints.Values.Select(static constraint => constraint.ConstraintType)));
    }

    [TestMethod]
    public void AFunctionOfASchemaElementIsTheSchemasOnlyWhenItHasOneOfThatName()
    {
        var model = Build("""
            CREATE FUNCTION public.positive(n int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT n > 0 $$;
            CREATE FUNCTION s.other(n int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT n > 0 $$;
            CREATE SCHEMA s CREATE TABLE t (n int CONSTRAINT t_n_check CHECK (positive(n)));
            """);

        var functions = model.Constraints["s.t.t_n_check"].ReferencedFunctions.ToArray();
        Assert.IsFalse(functions.Contains("s.positive"), string.Join(", ", functions));
    }
}
