using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-415: PostgreSQL creates each element of <c>CREATE SCHEMA s ...</c> with <c>s</c> first on the search path (checked on PostgreSQL 14 to 18), so a name an
/// element writes without a schema is found in <c>s</c> before any other schema. pgproj looked it up along the project's <c>searchPath</c> only: a name only
/// <c>s</c> had was a build error (or, inside <c>nextval('q')</c>, a missing-sequence warning), and a name in both <c>s</c> and <c>public</c> was taken to be
/// <c>public</c>'s. Each test has the name in both schemas, unless it says otherwise.
/// </summary>
[TestClass]
public sealed class SchemaElementSearchPathTests
{
    private const string Public = """
        CREATE TABLE public.a (id int PRIMARY KEY, pub text);
        CREATE SEQUENCE public.q;
        CREATE TYPE public.mood AS ENUM ('ok');
        CREATE FUNCTION public.f() RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';
        CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        """;

    // A function and a type cannot be elements, so the project declares them in s on their own; PostgreSQL would find them in s all the same.
    private const string InS = """
        CREATE SCHEMA s
            CREATE SEQUENCE q
            CREATE TABLE a (id int PRIMARY KEY, n bigint DEFAULT nextval('q'), m int DEFAULT f(), k mood)
            CREATE TABLE c (id int, a_id int REFERENCES a, n bigint DEFAULT nextval('q'::regclass) CHECK (n > f()))
            CREATE INDEX ic ON c ((f() + id))
            CREATE VIEW v AS SELECT id FROM a
            CREATE TRIGGER t BEFORE INSERT ON c FOR EACH ROW EXECUTE FUNCTION trg()
            GRANT SELECT ON a TO PUBLIC;
        CREATE TYPE s.mood AS ENUM ('ok');
        CREATE FUNCTION s.f() RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2';
        CREATE FUNCTION s.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        """;

    [TestMethod]
    public void TheIssuesRepro_BuildsWithoutAWarning()
    {
        var model = Build("CREATE SCHEMA s CREATE SEQUENCE q CREATE TABLE t (id int DEFAULT nextval('q'));");

        Assert.IsEmpty(model.Diagnostics, Dump(model));
    }

    [TestMethod]
    public void ANameOnlyTheSchemaHas_IsFoundByEveryKindOfElement()
    {
        var model = Build("""
            CREATE SCHEMA s
                CREATE SEQUENCE q
                CREATE TABLE a (id int PRIMARY KEY, n bigint DEFAULT nextval('q'))
                CREATE TABLE c (id int, a_id int REFERENCES a, n bigint DEFAULT nextval('q'::regclass) CHECK (n < currval('q')))
                CREATE INDEX ic ON c ((id + nextval('q')))
                CREATE VIEW v AS SELECT id FROM a
                CREATE VIEW w AS SELECT id FROM v
                GRANT SELECT ON a TO PUBLIC;
            """);

        Assert.IsEmpty(model.Diagnostics, Dump(model));
        Assert.Contains("s.a", model.Views["s.v"].ReferencedTables);
        Assert.Contains("s.v", model.Views["s.w"].ReferencedViews);
        Assert.AreEqual("s", ForeignKey(model).ForeignKeyReferencedSchemaName);
    }

    [TestMethod]
    public void ANameInTheSchemaAndInPublic_IsTheSchemas()
    {
        var model = Build(Public + InS);

        Assert.IsFalse(model.HasErrors, Dump(model));
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("missing", StringComparison.Ordinal)), Dump(model));

        // A foreign key's table, a view's table, a column's type, a trigger's function.
        Assert.AreEqual("s", ForeignKey(model).ForeignKeyReferencedSchemaName);
        Assert.Contains("s.a", model.Views["s.v"].ReferencedTables);
        Assert.DoesNotContain("public.a", model.Views["s.v"].ReferencedTables);
        Assert.AreEqual("s.mood", model.Tables["s.a"].Columns.Single(static column => column.Name == "k").DataType);
        Assert.AreEqual("s.trg", model.Triggers.Values.Single().FunctionName);

        // A function a DEFAULT or an index calls.
        CollectionAssert.Contains(model.Tables["s.a"].Columns.Single(static column => column.Name == "m").ResolvedFunctions.Select(static function => function.Key).ToArray(), "s.f()");
        CollectionAssert.DoesNotContain(model.Tables["s.a"].Columns.Single(static column => column.Name == "m").ResolvedFunctions.Select(static function => function.Key).ToArray(), "public.f()");
        CollectionAssert.Contains(model.Indexes.Values.Single(static index => index.Name == "ic").ResolvedFunctions.Select(static function => function.Key).ToArray(), "s.f()");
        CollectionAssert.DoesNotContain(model.Indexes.Values.Single(static index => index.Name == "ic").ResolvedFunctions.Select(static function => function.Key).ToArray(), "public.f()");

        // A function a CHECK calls.
        var check = model.Constraints.Values.Single(static constraint => constraint.TableName == "c" && constraint.CheckExpressionNode is not null);
        CollectionAssert.Contains(check.ReferencedFunctions.ToArray(), "s.f");
        CollectionAssert.DoesNotContain(check.ReferencedFunctions.ToArray(), "f");
        CollectionAssert.DoesNotContain(check.ReferencedFunctions.ToArray(), "public.f");

        // A grant's target.
        Assert.AreEqual("s", model.Grants.Values.Single().SchemaName);
    }

    [TestMethod]
    public void ANameOnlyPublicHas_IsStillFound()
    {
        var model = Build(Public + """
            CREATE SCHEMA s
                CREATE TABLE c (id int, a_id int REFERENCES a, n bigint DEFAULT nextval('q'), m int DEFAULT f(), k mood)
                CREATE VIEW v AS SELECT pub FROM a
                CREATE TRIGGER t BEFORE INSERT ON c FOR EACH ROW EXECUTE FUNCTION trg()
                GRANT SELECT ON a TO PUBLIC;
            """);

        Assert.IsEmpty(model.Diagnostics, Dump(model));
        Assert.AreEqual("public", ForeignKey(model).ForeignKeyReferencedSchemaName);
        Assert.Contains("public.a", model.Views["s.v"].ReferencedTables);
        Assert.AreEqual("mood", model.Tables["s.c"].Columns.Single(static column => column.Name == "k").DataType);
        Assert.AreEqual("trg", model.Triggers.Values.Single().FunctionName);
        Assert.AreEqual("public", model.Grants.Values.Single().SchemaName);
    }

    [TestMethod]
    public void AQualifiedName_IsTheOneWritten()
    {
        var model = Build(Public + """
            CREATE SCHEMA s
                CREATE TABLE a (id int PRIMARY KEY)
                CREATE SEQUENCE q
                CREATE TABLE c (id int, a_id int REFERENCES public.a, n bigint DEFAULT nextval('public.q'), k public.mood)
                CREATE VIEW v AS SELECT pub FROM public.a;
            """);

        Assert.IsEmpty(model.Diagnostics, Dump(model));
        Assert.AreEqual("public", ForeignKey(model).ForeignKeyReferencedSchemaName);
        Assert.Contains("public.a", model.Views["s.v"].ReferencedTables);
        Assert.DoesNotContain("s.a", model.Views["s.v"].ReferencedTables);
        Assert.AreEqual("public.mood", model.Tables["s.c"].Columns.Single(static column => column.Name == "k").DataType);
    }

    [TestMethod]
    public void AnObjectOfTheSchemaWrittenOnItsOwn_ResolvesAlongTheProjectsPath()
    {
        // Only an element is created with its schema first on the path: CREATE VIEW s.w on its own runs on the session's path, where a is public's.
        var model = Build(Public + InS + "CREATE VIEW s.w AS SELECT pub FROM a; CREATE TABLE s.d (id int, a_id int REFERENCES a, k mood);");

        Assert.Contains("public.a", model.Views["s.w"].ReferencedTables);
        Assert.DoesNotContain("s.a", model.Views["s.w"].ReferencedTables);
        Assert.AreEqual("public", model.Constraints.Values.Single(static constraint => constraint.TableName == "d" && constraint.ForeignKeyReferencedTable is not null).ForeignKeyReferencedSchemaName);
        Assert.AreEqual("mood", model.Tables["s.d"].Columns.Single(static column => column.Name == "k").DataType);
    }

    [TestMethod]
    public void TheSchemaComesBeforeTheProjectsSearchPath()
    {
        // With searchPath [app, public], an element of s looks in s, then app, then public.
        var model = new SemanticPipeline().Execute(
            [new PgQueryParser("app").Parse("""
                CREATE SCHEMA app;
                CREATE TABLE app.a (id int PRIMARY KEY, app text);
                CREATE TABLE app.b (id int PRIMARY KEY, app text);
                CREATE TABLE public.b (id int PRIMARY KEY, pub text);
                CREATE SCHEMA s
                    CREATE TABLE a (id int PRIMARY KEY)
                    CREATE TABLE c (a_id int REFERENCES a, b_id int REFERENCES b)
                    CREATE VIEW v AS SELECT a.id, b.app FROM a, b;
                """)],
            searchPath: ["app", "public"]);

        Assert.IsFalse(model.HasErrors, Dump(model));
        var foreignKeys = model.Constraints.Values.Where(static constraint => constraint.ForeignKeyReferencedTable is not null).ToDictionary(static constraint => constraint.ForeignKeyReferencedTable!);
        Assert.AreEqual("s", foreignKeys["a"].ForeignKeyReferencedSchemaName);
        Assert.AreEqual("app", foreignKeys["b"].ForeignKeyReferencedSchemaName);
        CollectionAssert.IsSubsetOf(new[] { "s.a", "app.b" }, model.Views["s.v"].ReferencedTables.ToArray());
    }

    [TestMethod]
    public void TheElementsSearchPath_IsTheSchemaThenThePathOfItsSchema()
    {
        var model = Build(Public + InS + "CREATE VIEW s.w AS SELECT 1 AS x;");

        CollectionAssert.AreEqual(new[] { "s", "public" }, model.SearchPathFor(model.Views["s.v"]).ToArray());
        CollectionAssert.AreEqual(new[] { "s", "public" }, model.SearchPathFor(model.Tables["s.a"].Columns[0]).ToArray());
        CollectionAssert.AreEqual(new[] { "public" }, model.SearchPathFor(model.Views["s.w"]).ToArray());
        Assert.AreEqual("s", SchemaElementSearchPath.SchemaOf(model.Indexes.Values.Single()));
        Assert.AreEqual("s", SchemaElementSearchPath.SchemaOf(model.Triggers.Values.Single()));
        Assert.AreEqual("s", SchemaElementSearchPath.SchemaOf(model.Sequences["s.q"]));
        Assert.AreEqual("s", SchemaElementSearchPath.SchemaOf(ForeignKey(model)));
        Assert.IsNull(SchemaElementSearchPath.SchemaOf(model.Sequences["public.q"]));
        Assert.IsNull(SchemaElementSearchPath.SchemaOf(model.Views["s.w"]));
    }

    private static ConstraintDefinition ForeignKey(DatabaseModel model)
        => model.Constraints.Values.Single(static constraint => constraint.ForeignKeyReferencedTable is not null);

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string Dump(DatabaseModel model) => string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity}: {diagnostic.Message}"));
}
