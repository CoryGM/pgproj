// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: what <c>DeepDependencyPass</c> reads from an expression's names, and what <c>DependencyPass</c> records from a statement. A name of two parts
/// is a type or a relation when the project has one by that key, else a table's column; one of three parts is a schema's table's column; one of four is
/// refused with a warning at its owner. A constraint depends on its table, and a routine's parameter types come before its result's.
/// </summary>
[TestClass]
public sealed class DeepDependencyTests
{
    private const string File = "/project/sql/dependencies.sql";

    private const string TableAndCheck = """
        CREATE TABLE public.t (a int);
        ALTER TABLE public.t ADD CONSTRAINT c CHECK (a > 0);
        CREATE VIEW public.v AS SELECT 1 AS x;
        """;

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }], schemas);

    /// <summary>Runs the pass on the constraint <c>public.t.c</c> of <paramref name="sql"/>, its CHECK being <paramref name="identifier"/> alone.</summary>
    private static ConstraintDefinition CheckOf(string sql, string identifier)
    {
        var model = Build(sql);
        const string key = "public.t.c";
        var constraint = model.Constraints[key] with
        {
            CheckExpressionNode = ExpressionNode.Identifier(identifier),
            ReferencedTables = [],
            ReferencedColumns = [],
            ReferencedTypes = [],
            ReferencedFunctions = [],
        };
        var constraints = new Dictionary<string, ConstraintDefinition>(model.Constraints, SqlIdentifiers.NameComparer) { [key] = constraint };
        var mapped = new DeepDependencyPass().Execute(model with { Constraints = constraints });
        Assert.HasCount(model.Diagnostics.Count, mapped.Diagnostics, "a name of two or three parts is no malformed name");
        return mapped.Constraints[key];
    }

    [TestMethod]
    public void ANameOfTwoPartsIsATablesColumn()
    {
        var check = CheckOf(TableAndCheck, "t.a");

        CollectionAssert.AreEqual(new[] { "t" }, check.ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "t.a" }, check.ReferencedColumns.ToArray());
        Assert.IsEmpty(check.ReferencedTypes);
    }

    [TestMethod]
    public void ANameOfThreePartsIsASchemasTablesColumn()
    {
        var check = CheckOf(TableAndCheck, "public.t.a");

        CollectionAssert.AreEqual(new[] { "public.t" }, check.ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "public.t.a" }, check.ReferencedColumns.ToArray());
    }

    [TestMethod]
    public void ANameOfTwoPartsThatIsATypesKeyIsThatType()
    {
        var check = CheckOf("CREATE TYPE public.mood AS ENUM ('a');" + TableAndCheck, "public.mood");

        CollectionAssert.AreEqual(new[] { "public.mood" }, check.ReferencedTypes.ToArray());
        Assert.IsEmpty(check.ReferencedTables);
        Assert.IsEmpty(check.ReferencedColumns);
    }

    [TestMethod]
    [DataRow("public.t")]
    [DataRow("public.v")]
    public void ANameOfTwoPartsThatIsARelationsKeyIsThatRelation(string identifier)
    {
        var check = CheckOf("CREATE TYPE public.mood AS ENUM ('a');" + TableAndCheck, identifier);

        CollectionAssert.AreEqual(new[] { identifier }, check.ReferencedTables.ToArray());
        Assert.IsEmpty(check.ReferencedColumns);
        Assert.IsEmpty(check.ReferencedTypes);
    }

    [TestMethod]
    public void ANameOfTwoPartsIsAColumnWhenTheProjectHasNoTable()
    {
        var model = Build("""
            CREATE TYPE public.mood AS ENUM ('a');
            CREATE MATERIALIZED VIEW public.mv AS SELECT 1 AS a;
            CREATE INDEX i ON public.mv (a) WHERE a > 0;
            """);
        const string key = "public.i";
        var index = model.Indexes[key] with
        {
            PredicateExpressionNode = ExpressionNode.Identifier("mv.a"),
            ReferencedTables = [],
            ReferencedColumns = [],
        };
        var indexes = new Dictionary<string, IndexDefinition>(model.Indexes, SqlIdentifiers.NameComparer) { [key] = index };

        var mapped = new DeepDependencyPass().Execute(model with { Indexes = indexes }).Indexes[key];

        CollectionAssert.AreEqual(new[] { "mv" }, mapped.ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "mv.a" }, mapped.ReferencedColumns.ToArray());
    }

    [TestMethod]
    public void ANameOfFourPartsIsAWarningAtItsOwner()
    {
        var model = Build("""
            CREATE TABLE public.t (a int,
                d int DEFAULT db.public.t.a);
            CREATE INDEX i ON public.t (a)
                WHERE db.public.t.a > 0;
            ALTER TABLE public.t
                ADD CONSTRAINT c CHECK (db.public.t.a > 0);
            """, schemas: ["public"]);

        var reports = model.Diagnostics
            .Where(static diagnostic => diagnostic.Source == nameof(DeepDependencyPass))
            .Select(static diagnostic => $"{diagnostic.Severity} {diagnostic.Location?.Line}: {diagnostic.Message}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        CollectionAssert.AreEqual(
            new[]
            {
                "Warning 2: Column 'public.t.d' contains an identifier with unknown shape 'db.public.t.a'.",
                "Warning 3: Index 'public.i' contains an identifier with unknown shape 'db.public.t.a'.",
                "Warning 6: Constraint 'public.t.c' contains an identifier with unknown shape 'db.public.t.a'.",
            },
            reports,
            string.Join(Environment.NewLine, reports));
    }

    [TestMethod]
    public void AConstraintDependsOnItsTable()
    {
        var model = Build(TableAndCheck.Replace("CHECK (a > 0)", "CHECK (true)", StringComparison.Ordinal));

        CollectionAssert.Contains(model.Constraints["public.t.c"].ReferencedTables.ToArray(), "public.t");
    }

    [TestMethod]
    public void ATableRecordsItsColumnsByTheirTablesName()
    {
        var model = Build("CREATE TABLE public.t (a int, b int);");

        CollectionAssert.IsSubsetOf(new[] { "t.a", "t.b" }, model.Tables["public.t"].ReferencedColumns.ToArray());
    }

    [TestMethod]
    public void ARoutinesMissingParameterTypeIsReportedBeforeItsMissingResultType()
    {
        var model = Build("CREATE FUNCTION public.f(x public.p1) RETURNS public.r1 LANGUAGE sql AS $$ SELECT NULL::public.r1 $$;");

        var missing = model.Diagnostics
            .Where(static diagnostic => diagnostic.Source == nameof(TypeResolutionPass))
            .Select(static diagnostic => diagnostic.Message)
            .ToArray();
        CollectionAssert.AreEqual(
            new[] { "Function 'public.f(p1)' references missing type 'public.p1'.", "Function 'public.f(p1)' references missing type 'public.r1'." },
            missing,
            string.Join(Environment.NewLine, missing));
    }
}
