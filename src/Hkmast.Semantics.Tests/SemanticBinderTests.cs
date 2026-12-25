// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="SemanticBinder"/> binds and reports (G-460): each name an object refers to is resolved to the project's node (by key, by the owner's
/// schema, by bare name), kept once; a name it cannot resolve is reported, unless PostgreSQL itself provides it (a built-in type or relation, a table's
/// row type) or another pass reports it; an index's and a constraint's own table, and the columns a key names, are checked. The diagnostics checked here
/// are the binder's own: each test binds the model again with no diagnostics in it.
/// </summary>
[TestClass]
public sealed class SemanticBinderTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TABLE app.p (id int PRIMARY KEY, x int);
        CREATE TABLE app.c (id int, y int);
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE VIEW app.v AS SELECT id FROM app.p;
        CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        """;

    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.ThrowsExactly<ArgumentNullException>(() => new SemanticBinder().Execute(null!));

    [TestMethod]
    public void AnIndexOnAMissingTableIsReportedAndItsColumnsAreNotChecked()
    {
        // The predicate's x is some other table's column: the index's own table is missing, so no column of it can be checked.
        var bound = Rebind(Build(Schema + "CREATE INDEX di ON app.nope (id) WHERE x > 0;"));

        CollectionAssert.AreEquivalent(
            new[]
            {
                "Index 'app.di' references missing table 'app.nope'.",
                "Index 'app.di' references missing table 'nope'.",
                "Index 'app.di' references missing owning table 'nope'.",
            },
            Messages(bound));
    }

    [TestMethod]
    public void AnIndexOnASystemCatalogDoesNotReportTheCatalogAsAMissingTable()
    {
        var bound = Rebind(Build(Schema + "CREATE INDEX sysi ON pg_catalog.pg_class (relname);"));

        Assert.IsFalse(Messages(bound).Any(static message => message.Contains("references missing table", StringComparison.Ordinal)), string.Join(" | ", Messages(bound)));
    }

    [TestMethod]
    public void AConstraintOnAMissingTableIsReportedAndItsKeyColumnsAreNotChecked()
    {
        var bound = Rebind(Build(Schema + "ALTER TABLE app.zzz ADD CONSTRAINT zpk PRIMARY KEY (x);"));

        CollectionAssert.AreEquivalent(
            new[]
            {
                "Constraint 'app.zzz.zpk' references missing table 'app.zzz'.",
                "Constraint 'app.zzz.zpk' references missing owning table 'zzz'.",
            },
            Messages(bound));
    }

    [TestMethod]
    public void AKeyColumnTheTableDoesNotHaveIsReportedWithItsKind()
    {
        var bound = Rebind(Build(Schema + "CREATE TABLE app.k (id int, CONSTRAINT kpk PRIMARY KEY (nope), CONSTRAINT kuq UNIQUE (id, nope2));"));

        CollectionAssert.AreEquivalent(
            new[]
            {
                "Constraint 'app.k.kpk' references missing primary key column 'nope' on table 'app.k'.",
                "Constraint 'app.k.kuq' references missing unique column 'nope2' on table 'app.k'.",
            },
            Messages(bound));
    }

    [TestMethod]
    public void ABlankKeyColumnIsSkipped()
    {
        var model = EditConstraint(Build(Schema), "app.p.p_pkey", constraint => constraint with { PrimaryKeyColumns = ["id", " "], UniqueColumns = [" "] });

        Assert.IsEmpty(Messages(Rebind(model)));
    }

    [TestMethod]
    public void AKeyOnTheTablesOwnColumnsIsNotReported()
        => Assert.IsEmpty(Messages(Rebind(Build(Schema + "CREATE TABLE app.k (id int, n int, CONSTRAINT kpk PRIMARY KEY (id), CONSTRAINT kuq UNIQUE (n));"))));

    [TestMethod]
    public void EachReferenceResolvesToItsNodeOnceWhicheverWayItIsWritten()
    {
        var model = Build(Schema);
        var function = model.Functions.Values.Single(static candidate => candidate.Name == "f");
        model = EditView(model, "app.v", view => view with
        {
            ReferencedTables = ["app.p", "p", "app.p"],
            ReferencedColumns = ["app.p.id", "p.id", "app.p.id"],
            ReferencedTypes = ["app.mood", "mood", "app.mood"],
            ReferencedFunctions = ["app.f", "f", "app.f"],
        });

        var bound = Rebind(model);
        var view = bound.Views["app.v"];

        CollectionAssert.AreEqual(new[] { "app.p" }, view.ResolvedTables.Select(static table => table.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.p.id" }, view.ResolvedColumns.Select(static column => column.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.mood" }, view.ResolvedTypes.Select(static type => type.Key).ToArray());
        CollectionAssert.AreEqual(new[] { function.Key }, view.ResolvedFunctions.Select(static found => found.Key).ToArray());
        Assert.IsEmpty(Messages(bound));
    }

    [TestMethod]
    public void TheBindingIsKeptOnEachKindOfNode()
    {
        var bound = Rebind(Build(Schema + """
            CREATE TABLE app.t (id int DEFAULT app.f(), m app.mood);
            CREATE INDEX ti ON app.t (id);
            ALTER TABLE app.t ADD CONSTRAINT tc CHECK (id > 0);
            CREATE FUNCTION app.g(m app.mood) RETURNS SETOF app.p LANGUAGE sql AS $$ SELECT * FROM app.p $$;
            """));

        var table = bound.Tables["app.t"];
        CollectionAssert.Contains(table.ResolvedTables.Select(static node => node.Key).ToArray(), "app.t");
        CollectionAssert.Contains(table.Columns.Single(static column => column.Name == "id").ResolvedFunctions.Select(static node => node.Name).ToArray(), "f");
        CollectionAssert.AreEqual(new[] { "app.t.id" }, bound.Indexes["app.ti"].ResolvedColumns.Select(static node => node.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.t.id" }, bound.Constraints["app.t.tc"].ResolvedColumns.Select(static node => node.Key).ToArray());
        var function = bound.Functions.Values.Single(static candidate => candidate.Name == "g");
        CollectionAssert.AreEqual(new[] { "app.mood" }, function.ResolvedTypes.Select(static node => node.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.p" }, function.ResolvedTables.Select(static node => node.Key).ToArray());
        Assert.IsEmpty(Messages(bound));
    }

    [TestMethod]
    public void ABlankReferenceIsSkipped()
    {
        var model = EditView(Build(Schema), "app.v", view => view with
        {
            ReferencedTables = [" "],
            ReferencedColumns = [" "],
            ReferencedTypes = [" "],
            ReferencedFunctions = [" "],
        });

        var bound = Rebind(model);
        var view = bound.Views["app.v"];

        Assert.IsEmpty(Messages(bound));
        Assert.IsEmpty(view.ResolvedTables);
        Assert.IsEmpty(view.ResolvedColumns);
        Assert.IsEmpty(view.ResolvedTypes);
        Assert.IsEmpty(view.ResolvedFunctions);
    }

    [TestMethod]
    public void AnOwnerWithNoSchemaStillResolvesABareName()
    {
        var model = EditView(Build(Schema), "app.v", view => view with
        {
            SchemaName = null,
            ReferencedTables = ["p"],
            ReferencedTypes = ["mood", "nope"],
        });

        var bound = Rebind(model);
        var view = bound.Views["app.v"];

        CollectionAssert.AreEqual(new[] { "app.p" }, view.ResolvedTables.Select(static table => table.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "app.mood" }, view.ResolvedTypes.Select(static type => type.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "View 'app.v' references missing type 'nope'." }, Messages(bound));
    }

    [TestMethod]
    public void ABareTypeIsTheOneInTheOwnersSchema()
    {
        var model = EditView(Build("CREATE TYPE public.mood AS ENUM ('z');\n" + Schema), "app.v", view => view with { ReferencedTypes = ["mood"] });

        var view = Rebind(model).Views["app.v"];

        CollectionAssert.AreEqual(new[] { "app.mood" }, view.ResolvedTypes.Select(static type => type.Key).ToArray());
    }

    [TestMethod]
    public void AnIndexIsOnTheTableInItsOwnSchema()
    {
        var bound = Rebind(Build("CREATE TABLE public.t (a int);\nCREATE SCHEMA app;\nCREATE TABLE app.t (b int);\nCREATE INDEX i ON app.t (b);"));

        CollectionAssert.AreEqual(new[] { "app.t.b" }, bound.Indexes["app.i"].ResolvedColumns.Select(static column => column.Key).ToArray());
        Assert.IsEmpty(Messages(bound));
    }

    [TestMethod]
    public void AnIndexColumnOfAnotherTableIsReported()
    {
        // A materialized view of the same name on the search path does not make the table's index an index on that view.
        var model = EditIndex(Build(Schema + "CREATE MATERIALIZED VIEW public.c AS SELECT 1 AS one;\nCREATE INDEX ci ON app.c (y);"), "app.ci", index => index with { ReferencedColumns = ["app.p.x"] });

        CollectionAssert.AreEqual(new[] { "Index 'app.ci' binds column 'app.p.x' that does not belong to table 'app.c'." }, Messages(Rebind(model)));
    }

    [TestMethod]
    public void AnIndexOnAMaterializedViewChecksNoColumns()
    {
        var model = EditIndex(Build(Schema + "CREATE MATERIALIZED VIEW app.mv AS SELECT id FROM app.p;\nCREATE INDEX mvi ON app.mv (id);"), "app.mvi", index => index with { ReferencedColumns = ["app.p.x", "nope"] });

        Assert.IsEmpty(Messages(Rebind(model)));
    }

    [TestMethod]
    public void AMissingTypeIsReportedButNotABuiltInTypeOrARowType()
    {
        var model = EditView(Build(Schema), "app.v", view => view with
        {
            ReferencedTypes =
            [
                "app.nope",
                "app.p", "p", "app.v", "v",
                "bit varying", "daterange", "int4range", "int8range", "numrange",
                "time with time zone", "time without time zone", "timestamp with time zone", "timestamp without time zone",
                "tsmultirange", "tsrange", "tstzmultirange", "tstzrange",
                "int4[][]", "varchar(10)", "numeric(10, 2)[]", "pg_catalog.daterange", "timestamp  with   time zone",
            ],
        });

        CollectionAssert.AreEqual(new[] { "View 'app.v' references missing type 'app.nope'." }, Messages(Rebind(model)));
    }

    [TestMethod]
    public void AMissingTypeAlreadyReportedIsNotReportedAgain()
    {
        var model = EditView(Build(Schema), "app.v", view => view with { ReferencedTypes = ["app.nope"] });
        var earlier = SemanticDiagnostics.Warning("View 'app.v' references missing type 'app.nope'.", null, "TypeResolutionPass");

        var bound = new SemanticBinder().Execute(model with { Diagnostics = [earlier] });

        CollectionAssert.AreEqual(new[] { earlier.Message }, Messages(bound));
    }

    [TestMethod]
    public void AForeignKeysOwnTableIsLeftToItsOwnReportButAnyOtherMissingTableIsReported()
    {
        // The foreign key's table is written without a schema: it is the constraint's schema's.
        var model = EditConstraint(Build(Schema + "CREATE TABLE app.d (id int REFERENCES app.p (id));"), "app.d.d_id_fkey", constraint => constraint with
        {
            ForeignKeyReferencedTable = "zp",
            ForeignKeyReferencedSchemaName = null,
            ReferencedTables = ["app.d", "zp", "app.zp", "app.other"],
        });

        CollectionAssert.AreEqual(new[] { "Constraint 'app.d.d_id_fkey' references missing table 'app.other'." }, Messages(Rebind(model)));
    }

    [TestMethod]
    public void AForeignKeyToAQualifiedTableChecksItsColumns()
    {
        var model = EditConstraint(Build(Schema + "CREATE TABLE app.d (id int REFERENCES app.p (id));"), "app.d.d_id_fkey", constraint => constraint with
        {
            ForeignKeyReferencedTable = "app.p",
            ForeignKeyReferencedColumns = ["id", " ", "nope"],
        });

        CollectionAssert.AreEqual(new[] { "Constraint 'app.d.d_id_fkey' references missing foreign key column 'nope' on table 'app.p'." }, Messages(Rebind(model)));
    }

    [TestMethod]
    public void AMissingTableANonForeignKeyConstraintNamesIsPlacedAtTheConstraint()
    {
        var place = new SemanticLocation("tables.sql", 3);
        var model = EditConstraint(Build(Schema + "ALTER TABLE app.c ADD CONSTRAINT cc CHECK (y > 0);"), "app.c.cc", constraint => constraint with
        {
            ReferencedTables = ["app.c", "app.gone"],
            Location = place,
            ReferencedTableLocation = new SemanticLocation("tables.sql", 9),
        });

        var missing = Rebind(model).Diagnostics.Single();

        Assert.AreEqual("Constraint 'app.c.cc' references missing table 'app.gone'.", missing.Message);
        Assert.AreEqual(place, missing.Location);
    }

    [TestMethod]
    public void AMissingTableAForeignKeyNamesBesidesItsTargetIsPlacedAtTheConstraint()
    {
        var place = new SemanticLocation("tables.sql", 3);
        var model = EditConstraint(Build(Schema + "CREATE TABLE app.d (id int REFERENCES app.p (id));"), "app.d.d_id_fkey", constraint => constraint with
        {
            ForeignKeyReferencedTable = "p",
            ForeignKeyReferencedSchemaName = null,
            ReferencedTables = ["app.d", "p", "app.gone"],
            Location = place,
            ReferencedTableLocation = new SemanticLocation("tables.sql", 9),
        });

        var missing = Rebind(model).Diagnostics.Single();

        Assert.AreEqual("Constraint 'app.d.d_id_fkey' references missing table 'app.gone'.", missing.Message);
        Assert.AreEqual(place, missing.Location);
    }

    [TestMethod]
    public void AnIndexOrAConstraintWithNoTableNameSaysSo()
    {
        var model = Build(Schema + "CREATE INDEX ci ON app.c (y);\nALTER TABLE app.c ADD CONSTRAINT cc CHECK (y > 0);");
        model = EditIndex(model, "app.ci", index => index with { TableName = null, ReferencedTables = [], ReferencedColumns = [] });
        model = EditConstraint(model, "app.c.cc", constraint => constraint with { TableName = null, ReferencedTables = [], ReferencedColumns = [] });

        CollectionAssert.AreEquivalent(
            new[]
            {
                "Index 'app.ci' references missing owning table '<null>'.",
                "Constraint 'app.c.cc' references missing owning table '<null>'.",
            },
            Messages(Rebind(model)));
    }

    [TestMethod]
    public void AFunctionInAPolicysSubqueryIsChecked()
    {
        var bound = Rebind(Build(Schema + """
            ALTER TABLE app.c ENABLE ROW LEVEL SECURITY;
            CREATE POLICY pol ON app.c USING (EXISTS (SELECT 1 FROM app.p WHERE app.nofn(p.x)));
            """));

        CollectionAssert.Contains(Messages(bound), "Policy 'app.c.pol' references missing function 'app.nofn'.");
    }

    private static string[] Messages(DatabaseModel model)
        => [.. model.Diagnostics.Select(static diagnostic => diagnostic.Message)];

    private static DatabaseModel Rebind(DatabaseModel model)
        => new SemanticBinder().Execute(model with { Diagnostics = [] });

    private static DatabaseModel EditView(DatabaseModel model, string key, Func<ViewDefinition, ViewDefinition> edit)
        => model with { Views = Edited(model.Views, key, edit) };

    private static DatabaseModel EditIndex(DatabaseModel model, string key, Func<IndexDefinition, IndexDefinition> edit)
        => model with { Indexes = Edited(model.Indexes, key, edit) };

    private static DatabaseModel EditConstraint(DatabaseModel model, string key, Func<ConstraintDefinition, ConstraintDefinition> edit)
        => model with { Constraints = Edited(model.Constraints, key, edit) };

    private static Dictionary<string, T> Edited<T>(IReadOnlyDictionary<string, T> map, string key, Func<T, T> edit)
        => new(map, SqlIdentifiers.NameComparer) { [key] = edit(map[key]) };

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
