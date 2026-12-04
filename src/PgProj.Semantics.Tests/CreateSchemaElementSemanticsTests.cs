using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-360: the objects written as elements of <c>CREATE SCHEMA s CREATE ...</c> are the schema's in the model, each with its own text, and an unqualified
/// reference between them (a foreign key's table, an index's or a trigger's table, a grant's target) is the element in that schema.
/// </summary>
[TestClass]
public sealed class CreateSchemaElementSemanticsTests
{
    private const string Sql = """
        CREATE FUNCTION public.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE SCHEMA s
            CREATE TABLE a (id int PRIMARY KEY, n text DEFAULT 'a')
            CREATE TABLE b (id int PRIMARY KEY, a_id int REFERENCES a (id), n text DEFAULT 'b')
            CREATE SEQUENCE q START 5
            CREATE VIEW va AS SELECT 1 AS x
            CREATE VIEW vb AS SELECT 2 AS y
            CREATE INDEX ia ON a (lower(n)) WHERE id > 1
            CREATE INDEX ib ON b (upper(n)) WHERE id > 2
            CREATE TRIGGER t1 BEFORE INSERT ON a FOR EACH ROW WHEN (NEW.id > 1) EXECUTE FUNCTION public.touch()
            CREATE TRIGGER t2 BEFORE INSERT ON b FOR EACH ROW WHEN (NEW.id > 2) EXECUTE FUNCTION public.touch()
            GRANT SELECT ON a TO PUBLIC;
        """;

    [TestMethod]
    public void TheElementsAreTheSchemasObjects_EachWithItsOwnText()
    {
        var model = Build(Sql);

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error), Dump(model));
        CollectionAssert.AreEquivalent(new[] { "s.a", "s.b" }, model.Tables.Keys.ToArray());
        Assert.AreEqual("'a'", model.Tables["s.a"].Columns.Single(static column => column.Name == "n").RawDefaultExpression);
        Assert.AreEqual("'b'", model.Tables["s.b"].Columns.Single(static column => column.Name == "n").RawDefaultExpression);
        Assert.IsTrue(model.Sequences.ContainsKey("s.q"));
        CollectionAssert.AreEquivalent(new[] { "s.va", "s.vb" }, model.Views.Keys.ToArray());
        Assert.AreEqual("SELECT 2 AS y", model.Views["s.vb"].RawBodyExpression!.Trim());

        var indexes = model.Indexes.Values.ToDictionary(static index => index.Name);
        Assert.AreEqual("s", indexes["ia"].SchemaName);
        Assert.AreEqual("b", indexes["ib"].TableName);
        Assert.AreEqual("upper(n)", indexes["ib"].KeyElements.Single().RawExpression);
        Assert.AreEqual("id > 2", indexes["ib"].RawPredicateExpression);

        var triggers = model.Triggers.Values.ToDictionary(static trigger => trigger.Name);
        Assert.AreEqual("s", triggers["t2"].SchemaName);
        Assert.AreEqual("NEW.id > 2", triggers["t2"].RawWhenCondition);
        Assert.AreEqual("CREATE TRIGGER t2 BEFORE INSERT ON s.b FOR EACH ROW WHEN (NEW.id > 2) EXECUTE FUNCTION public.touch()", triggers["t2"].RawStatement);

        var foreignKey = model.Constraints.Values.Single(static constraint => constraint.ForeignKeyReferencedTable is not null);
        Assert.AreEqual("s", foreignKey.ForeignKeyReferencedSchemaName);
        Assert.AreEqual("s", model.Grants.Values.Single().SchemaName);
    }

    [TestMethod]
    public void TheSameObjectsWrittenAsStatementsOfTheirOwnAreTheSameModel()
    {
        var separate = Build("""
            CREATE FUNCTION public.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE SCHEMA s;
            CREATE TABLE s.a (id int PRIMARY KEY, n text DEFAULT 'a');
            CREATE TABLE s.b (id int PRIMARY KEY, a_id int REFERENCES s.a (id), n text DEFAULT 'b');
            CREATE SEQUENCE s.q START 5;
            CREATE VIEW s.va AS SELECT 1 AS x;
            CREATE VIEW s.vb AS SELECT 2 AS y;
            CREATE INDEX ia ON s.a (lower(n)) WHERE id > 1;
            CREATE INDEX ib ON s.b (upper(n)) WHERE id > 2;
            CREATE TRIGGER t1 BEFORE INSERT ON s.a FOR EACH ROW WHEN (NEW.id > 1) EXECUTE FUNCTION public.touch();
            CREATE TRIGGER t2 BEFORE INSERT ON s.b FOR EACH ROW WHEN (NEW.id > 2) EXECUTE FUNCTION public.touch();
            GRANT SELECT ON s.a TO PUBLIC;
            """);
        var elements = Build(Sql);

        CollectionAssert.AreEquivalent(separate.GetAllNodes().Select(static node => node.Key).ToArray(), elements.GetAllNodes().Select(static node => node.Key).ToArray());
        CollectionAssert.AreEqual(Columns(separate), Columns(elements));
        Assert.AreEqual(separate.Views["s.vb"].RawBodyExpression!.Trim(), elements.Views["s.vb"].RawBodyExpression!.Trim());
        CollectionAssert.AreEqual(Indexes(separate), Indexes(elements));
        CollectionAssert.AreEqual(
            separate.Triggers.Values.OrderBy(static trigger => trigger.Key, StringComparer.Ordinal).Select(static trigger => $"{trigger.Key}|{trigger.RawWhenCondition}").ToArray(),
            elements.Triggers.Values.OrderBy(static trigger => trigger.Key, StringComparer.Ordinal).Select(static trigger => $"{trigger.Key}|{trigger.RawWhenCondition}").ToArray());
    }

    [TestMethod]
    public void AnUnqualifiedNameInAnElementsQueryThatOnlyTheSchemaHasIsAnError()
    {
        // PostgreSQL finds it, since the schema is first on the search path while the elements are created; publish runs a view's query as written on the
        // project's searchPath, where it is not found, so build says so instead of letting publish fail.
        var model = Build("CREATE SCHEMA s CREATE TABLE a (id int) CREATE VIEW v AS SELECT id FROM a;");

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "s.v");
        StringAssert.Contains(error.Message, "s.a");
    }

    private static string[] Columns(DatabaseModel model)
        => model.Tables.Values.SelectMany(static table => table.Columns)
            .Select(static column => $"{column.Key}|{column.DataType}|{column.RawDefaultExpression}|{column.IsNullable}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static string[] Indexes(DatabaseModel model)
        => model.Indexes.Values
            .Select(static index => $"{index.Key}|{index.SchemaName}.{index.TableName}|{string.Join(',', index.KeyElements.Select(static element => element.Name ?? element.RawExpression))}|{index.RawPredicateExpression}")
            .Order(StringComparer.Ordinal)
            .ToArray();

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string Dump(DatabaseModel model) => string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity}: {diagnostic.Message}"));
}
