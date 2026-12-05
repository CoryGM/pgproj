namespace PgProj.Parser.Tests;

/// <summary>
/// G-360: <c>CREATE SCHEMA s CREATE TABLE ... CREATE VIEW ... CREATE INDEX ... CREATE SEQUENCE ... CREATE TRIGGER ... GRANT ...</c>. The elements were
/// put in <c>public</c>, and every reader that scans its statement's text saw the whole <c>CREATE SCHEMA</c>: a second element took the first one's
/// DEFAULT, generated expression, index key or trigger <c>WHEN</c>, an index predicate or a view body ran on to the end of the statement, and a trigger
/// was deployed as the whole <c>CREATE SCHEMA</c>. Each element is now read from its own text, in the schema being created, as PostgreSQL creates it.
/// </summary>
[TestClass]
public sealed class CreateSchemaElementTests
{
    [TestMethod]
    public void EveryElementIsInTheSchemaBeingCreated()
    {
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE TABLE a (id int PRIMARY KEY, n text)
                CREATE SEQUENCE q
                CREATE VIEW v AS SELECT 1 AS x
                CREATE INDEX ia ON a (n)
                CREATE TRIGGER tr BEFORE INSERT ON a FOR EACH ROW EXECUTE FUNCTION public.f()
                GRANT SELECT ON a TO PUBLIC;
            """);

        var table = tree.Tables.Single();
        Assert.AreEqual("s", table.SchemaName);
        Assert.IsFalse(table.IsSchemaDefaulted, "PostgreSQL puts an element in the schema being created; that is not a default the search path may change.");
        Assert.IsTrue(table.Columns.All(static column => column.SchemaName == "s"));
        Assert.IsTrue(tree.Columns.All(static column => column.SchemaName == "s" && !column.IsSchemaDefaulted));
        Assert.IsTrue(tree.Constraints.All(static constraint => constraint.SchemaName == "s" && !constraint.IsSchemaDefaulted));
        Assert.AreEqual("s", tree.Sequences.Single().SchemaName);
        Assert.AreEqual("s", tree.Views.Single().SchemaName);
        Assert.AreEqual("s", tree.Indexes.Single().SchemaName);
        Assert.IsFalse(tree.Indexes.Single().IsSchemaDefaulted);
        Assert.AreEqual("s", tree.Triggers.Single().SchemaName);
        Assert.IsFalse(tree.Triggers.Single().IsSchemaDefaulted);
        Assert.AreEqual("s", tree.Grants.Single().Targets.Single().SchemaName);
        Assert.IsFalse(tree.Diagnostics.Any(static diagnostic => diagnostic.Severity == SqlDiagnosticSeverity.Error), string.Join("\n", tree.Diagnostics));
    }

    [TestMethod]
    public void AnElementQualifiedWithTheSchemaIsInIt_AndAReferenceDefaultsToIt()
    {
        var tree = Parse("CREATE SCHEMA s CREATE TABLE s.a (id int PRIMARY KEY) CREATE TABLE b (a_id int REFERENCES a (id)) CREATE TABLE c (a_id int REFERENCES public.a (id));");

        Assert.AreEqual("s.a s.b s.c", string.Join(' ', tree.Tables.Select(static table => $"{table.SchemaName}.{table.Name}")));
        var references = tree.Constraints.Where(static constraint => constraint.ForeignKeyReferencedTableName is not null).ToDictionary(static constraint => constraint.TableName!);
        Assert.AreEqual("s", references["b"].ForeignKeyReferencedSchemaName);
        Assert.IsTrue(references["b"].IsForeignKeyReferencedSchemaDefaulted, "An unqualified reference is found along the search path, which starts with the schema.");
        Assert.AreEqual("public", references["c"].ForeignKeyReferencedSchemaName);
    }

    [TestMethod]
    public void AnElementInAnotherSchemaIsAnError()
    {
        var tree = Parse("CREATE SCHEMA s CREATE TABLE other.a (id int);");

        var error = tree.Diagnostics.Single(static diagnostic => diagnostic.Severity == SqlDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "(other)");
        StringAssert.Contains(error.Message, "(s)");
    }

    [TestMethod]
    public void TheSchemaOfAnAuthorizationOnlyCreateSchemaIsTheRole()
    {
        Assert.AreEqual("app", Parse("CREATE SCHEMA AUTHORIZATION app CREATE TABLE a (id int);").Tables.Single().SchemaName);
    }

    [TestMethod]
    public void ElementsAfterTheSchemaElementsAreNotInIt()
    {
        var tree = Parse("CREATE SCHEMA s CREATE TABLE a (id int); CREATE TABLE b (id int);");

        Assert.AreEqual("s.a public.b", string.Join(' ', tree.Tables.Select(static table => $"{table.SchemaName}.{table.Name}")));
    }

    [TestMethod]
    public void EveryNodeAnElementMakes_IsMarkedWithTheSchema_SoItsNamesAreFoundThereFirst()
    {
        // G-415: PostgreSQL creates each element with the schema first on the search path.
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE TABLE a (id int PRIMARY KEY, n text DEFAULT f(), CHECK (id > 0))
                CREATE SEQUENCE q
                CREATE VIEW v AS SELECT 1 AS x
                CREATE INDEX ia ON a (n)
                CREATE TRIGGER tr BEFORE INSERT ON a FOR EACH ROW EXECUTE FUNCTION f()
                GRANT SELECT ON a TO PUBLIC;
            CREATE TABLE s.b (id int);
            """);

        var element = tree.Nodes.Where(static node => node is not SchemaNode && node is not TableNode { Name: "b" } && node is not ColumnNode { TableName: "b" }).ToArray();
        Assert.IsNotEmpty(element);
        Assert.IsTrue(element.All(static node => node.SchemaElementOf == "s"), string.Join("\n", element.Where(static node => node.SchemaElementOf != "s").Select(static node => node.GetType().Name)));
        Assert.IsTrue(tree.Tables.Single(static table => table.Name == "a").Columns.All(static column => column.SchemaElementOf == "s"));
        Assert.IsTrue(tree.Nodes.OfType<GrantNode>().Single().SchemaElementOf == "s");

        var separate = tree.Tables.Single(static table => table.Name == "b");
        Assert.IsNull(separate.SchemaElementOf);
        Assert.IsTrue(separate.Columns.All(static column => column.SchemaElementOf is null));
    }

    [TestMethod]
    public void AStatementWithoutElements_AndAnAuthorizationOnlySchemaOfTheCurrentUser_MarkNothing()
    {
        Assert.IsTrue(Parse("CREATE SCHEMA s; CREATE TABLE s.a (id int);").Nodes.All(static node => node.SchemaElementOf is null));

        // The schema is named after whoever runs the script, so the elements go to the default schema (G-360) and are not given a schema to look in first.
        Assert.IsTrue(Parse("CREATE SCHEMA AUTHORIZATION CURRENT_USER CREATE TABLE a (id int);").Nodes.All(static node => node.SchemaElementOf is null));
        Assert.AreEqual("app", Parse("CREATE SCHEMA AUTHORIZATION app CREATE TABLE a (id int);").Tables.Single().SchemaElementOf);
    }

    [TestMethod]
    public void EachTableKeepsItsOwnDefaultAndGeneratedExpression()
    {
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE TABLE a (id int DEFAULT 1, g int GENERATED ALWAYS AS (id * 2) STORED)
                CREATE TABLE b (id int DEFAULT 2, g int GENERATED ALWAYS AS (id * 3) STORED);
            """);

        var tables = tree.Tables.ToDictionary(static table => table.Name!);
        Assert.AreEqual("1", tables["a"].Columns.Single(static column => column.Name == "id").RawDefaultExpression);
        Assert.AreEqual("2", tables["b"].Columns.Single(static column => column.Name == "id").RawDefaultExpression);
        Assert.AreEqual("id * 2", tables["a"].Columns.Single(static column => column.Name == "g").GeneratedExpression);
        Assert.AreEqual("id * 3", tables["b"].Columns.Single(static column => column.Name == "g").GeneratedExpression);
    }

    [TestMethod]
    public void EachIndexKeepsItsOwnKeyAndPredicate()
    {
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE TABLE a (id int, n text)
                CREATE INDEX ia ON a (lower(n)) WHERE id > 1
                CREATE INDEX ib ON a (upper(n)) WHERE id > 2;
            """);

        var indexes = tree.Indexes.ToDictionary(static index => index.Name!);
        Assert.AreEqual("lower(n)", indexes["ia"].KeyElements.Single().RawExpression);
        Assert.AreEqual("upper(n)", indexes["ib"].KeyElements.Single().RawExpression);
        Assert.AreEqual("id > 1", indexes["ia"].RawPredicateExpression);
        Assert.AreEqual("id > 2", indexes["ib"].RawPredicateExpression);
    }

    [TestMethod]
    public void EachViewKeepsItsOwnBody()
    {
        var tree = Parse("CREATE SCHEMA s CREATE VIEW va AS SELECT 1 AS x CREATE VIEW vb AS SELECT 2 AS y;");

        var views = tree.Views.ToDictionary(static view => view.Name!);
        Assert.AreEqual("SELECT 1 AS x", views["va"].RawBodyExpression!.Trim());
        Assert.AreEqual("SELECT 2 AS y", views["vb"].RawBodyExpression!.Trim());
    }

    [TestMethod]
    public void EachTriggerKeepsItsOwnConditionAndStatement()
    {
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE TABLE a (id int)
                CREATE TRIGGER t1 BEFORE INSERT ON a FOR EACH ROW WHEN (NEW.id > 1) EXECUTE FUNCTION public.f()
                CREATE TRIGGER t2 BEFORE INSERT ON s.a FOR EACH ROW WHEN (NEW.id > 2) EXECUTE FUNCTION public.f();
            """);

        var triggers = tree.Triggers.ToDictionary(static trigger => trigger.Name!);
        Assert.AreEqual("NEW.id > 1", triggers["t1"].RawWhenCondition);
        Assert.AreEqual("NEW.id > 2", triggers["t2"].RawWhenCondition);
        // What is deployed is the element as written, its table qualified with the schema PostgreSQL gives it.
        Assert.AreEqual("CREATE TRIGGER t1 BEFORE INSERT ON s.a FOR EACH ROW WHEN (NEW.id > 1) EXECUTE FUNCTION public.f()", triggers["t1"].RawStatement);
        Assert.AreEqual("CREATE TRIGGER t2 BEFORE INSERT ON s.a FOR EACH ROW WHEN (NEW.id > 2) EXECUTE FUNCTION public.f()", triggers["t2"].RawStatement);
    }

    [TestMethod]
    public void AQuotedSchemaQualifiesATriggersTableQuoted()
    {
        var trigger = Parse("CREATE SCHEMA \"My S\" CREATE TABLE a (id int) CREATE TRIGGER t1 BEFORE INSERT ON a FOR EACH ROW EXECUTE FUNCTION public.f();").Triggers.Single();

        Assert.AreEqual("My S", trigger.SchemaName);
        Assert.AreEqual("CREATE TRIGGER t1 BEFORE INSERT ON \"My S\".a FOR EACH ROW EXECUTE FUNCTION public.f()", trigger.RawStatement);
    }

    [TestMethod]
    public void EachSequenceAndGrantIsItsOwn()
    {
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE SEQUENCE q1 START 5
                CREATE SEQUENCE q2 START 7
                CREATE TABLE a (id int)
                GRANT SELECT ON a TO PUBLIC WITH GRANT OPTION
                GRANT INSERT ON a TO PUBLIC;
            """);

        Assert.AreEqual("s.q1 s.q2", string.Join(' ', tree.Sequences.Select(static sequence => $"{sequence.SchemaName}.{sequence.Name}")));
        Assert.AreEqual(2, tree.Grants.Count());
        Assert.IsTrue(tree.Grants.All(static grant => grant.Targets.Single().SchemaName == "s"));
        Assert.IsFalse(tree.Diagnostics.Any(static diagnostic => diagnostic.Severity == SqlDiagnosticSeverity.Warning && diagnostic.Message.Contains("CREATE SCHEMA", StringComparison.Ordinal)), string.Join("\n", tree.Diagnostics));
    }

    [TestMethod]
    public void AnElementsPlaceIsItsOwnText_InTheFile()
    {
        const string sql = "-- head\nCREATE SCHEMA s\n    CREATE TABLE a (id int)\n    CREATE VIEW v AS SELECT 1 AS x;\n";
        var tree = Parse(sql);

        var table = tree.Tables.Single();
        var view = tree.Views.Single();
        Assert.AreEqual(3, table.Range!.Line);
        Assert.AreEqual(5, table.Range.Column);
        Assert.AreEqual(4, view.Range!.Line);
        Assert.AreEqual(5, view.Range.Column);
        Assert.AreEqual(4, view.Range.EndLine, "The view's place ends with its own text, before the semicolon.");
        var column = table.Columns.Single();
        Assert.AreEqual(3, column.Range!.Line);
        Assert.AreEqual(21, column.Range.Column);
    }

    [TestMethod]
    public void ElementsWithCommentsAndStringsThatLookLikeCreateAreToldApart()
    {
        var tree = Parse("""
            CREATE SCHEMA s
                -- CREATE TABLE not_this (x int)
                CREATE TABLE a (id int DEFAULT 1, t text DEFAULT 'CREATE TABLE z (q int)')
                /* GRANT SELECT ON a TO PUBLIC */
                CREATE VIEW v AS SELECT 'CREATE VIEW w AS SELECT 1' AS x;
            """);

        Assert.AreEqual("a", tree.Tables.Single().Name);
        Assert.AreEqual("'CREATE TABLE z (q int)'", tree.Tables.Single().Columns.Single(static column => column.Name == "t").RawDefaultExpression);
        Assert.AreEqual("SELECT 'CREATE VIEW w AS SELECT 1' AS x", tree.Views.Single().RawBodyExpression!.Trim());
        Assert.AreEqual(0, tree.Grants.Count());
    }

    [TestMethod]
    public void ACommentAfterAnElementIsNotPartOfIt()
    {
        // A trigger and a view's query are deployed as written with a semicolon after them, which a trailing -- comment would swallow.
        var tree = Parse("""
            CREATE SCHEMA s
                CREATE TABLE a (id int)
                CREATE TRIGGER t1 BEFORE INSERT ON a FOR EACH ROW EXECUTE FUNCTION public.f() -- the first
                CREATE VIEW v AS SELECT 1 AS x -- the last
                ;
            """);

        Assert.AreEqual("CREATE TRIGGER t1 BEFORE INSERT ON s.a FOR EACH ROW EXECUTE FUNCTION public.f()", tree.Triggers.Single().RawStatement);
        Assert.AreEqual("SELECT 1 AS x", tree.Views.Single().RawBodyExpression!.Trim());
    }

    private static SqlSyntaxTree Parse(string sql) => new PgQueryParser().Parse(sql);
}
