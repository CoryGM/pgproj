// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="DeclarationPass"/> records for each object it declares: the first definition a replaced view had, the tables and functions a
/// policy, cast, trigger, and aggregate refer to, a cast's name and method, a user mapping's name and the warning about a written password, the
/// place of an ALTER EVENT TRIGGER for an event trigger the project does not declare, and a publication's columns in order.
/// </summary>
[TestClass]
public sealed class DeclarationPassMappingTests
{
    [TestMethod]
    public void AViewReplacedTwiceKeepsItsFirstDefinition()
    {
        // Arrange
        var tree = new PgQueryParser().Parse("""
            CREATE VIEW public.v AS SELECT 1 AS a;
            CREATE OR REPLACE VIEW public.v AS SELECT 1 AS a, 2 AS b;
            CREATE OR REPLACE VIEW public.v AS SELECT 1 AS a, 2 AS b, 3 AS c;
            """);

        // Act
        var view = Declare(tree).Views.Values.Single();

        // Assert
        var views = tree.Views.ToArray();
        Assert.AreEqual(views[2], view.DeclarationNode);
        Assert.IsNotNull(view.InitialDefinition);
        Assert.AreEqual(views[0], view.InitialDefinition.DeclarationNode);
        Assert.IsNull(view.InitialDefinition.InitialDefinition);
    }

    [TestMethod]
    public void APolicyRefersToItsTable()
    {
        // Act
        var model = Declare("CREATE TABLE public.t (id int); CREATE POLICY po ON public.t USING (true);");

        // Assert
        CollectionAssert.AreEqual(new[] { "t" }, model.Policies.Values.Single().ReferencedTables.ToArray());
    }

    [TestMethod]
    [DataRow("CREATE CAST (int AS text) WITHOUT FUNCTION;", "binary", "")]
    [DataRow("CREATE CAST (int AS text) WITH INOUT;", "inout", "")]
    [DataRow("CREATE CAST (int AS text) WITH FUNCTION public.f(int);", "function", "public.f")]
    public void ACastIsNamedByItsTypesAndRefersToItsFunctionOnly(string sql, string method, string functions)
    {
        // Act
        var cast = Declare(sql).Casts.Values.Single();

        // Assert
        Assert.AreEqual("pg_catalog.int4 AS text", cast.Name);
        Assert.AreEqual(method, cast.Method);
        Assert.AreEqual(functions, string.Join(",", cast.ReferencedFunctions));
    }

    [TestMethod]
    public void AnAggregateRefersToItsArgumentAndStateTypesWithoutVariadicOrArrayMarks()
    {
        // Act
        var aggregate = Declare("CREATE AGGREGATE public.agg(VARIADIC public.ty[]) (SFUNC = sf, STYPE = public.st, MSTYPE = public.mst, MSFUNC = msf, MINVFUNC = mif);")
            .Aggregates.Values.Single();

        // Assert
        CollectionAssert.AreEqual(new[] { "public.ty", "public.st", "public.mst" }, aggregate.ReferencedTypes.ToArray());
    }

    [TestMethod]
    public void AUserMappingIsNamedByItsRoleAndServer()
    {
        // Act
        var model = Declare("CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w; CREATE USER MAPPING FOR bob SERVER s OPTIONS (user 'bob');");

        // Assert
        Assert.AreEqual("bob on s", model.UserMappings.Values.Single().Name);
        Assert.IsEmpty(model.Diagnostics);
    }

    [TestMethod]
    public void AWrittenPasswordAmongOtherOptionsIsAWarning()
    {
        // Act
        var model = Declare(new PgQueryParser().Parse("CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w;\nCREATE USER MAPPING FOR bob SERVER s OPTIONS (user 'bob', password 'secret');") with { FilePath = "x.sql" });

        // Assert
        var warning = model.Diagnostics.Single();
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        StringAssert.StartsWith(warning.Message, "The user mapping for bob on server s writes its password in the project");
        Assert.AreEqual(2, warning.Location?.Line);
    }

    [TestMethod]
    public void AnAlterEventTriggerForAnUndeclaredEventTriggerIsAWarningAtTheStatement()
    {
        // Arrange
        var tree = new PgQueryParser().Parse("CREATE TABLE public.t (id int);\nALTER EVENT TRIGGER nope DISABLE;") with { FilePath = "x.sql" };

        // Act
        var warning = Declare(tree).Diagnostics.Single();

        // Assert
        Assert.AreEqual("ALTER EVENT TRIGGER nope: the project does not declare that event trigger, so the statement is ignored.", warning.Message);
        Assert.AreEqual("x.sql", warning.Location?.FilePath);
        Assert.AreEqual(2, warning.Location?.Line);
    }

    [TestMethod]
    public void ATriggerRefersToItsTableAndToEachPartitionWithAState()
    {
        // Act
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
            CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TABLE public.parted (a int) PARTITION BY RANGE (a);
            CREATE TABLE public.p1 PARTITION OF public.parted FOR VALUES FROM (1) TO (10);
            CREATE TABLE public.p2 PARTITION OF public.parted FOR VALUES FROM (10) TO (20) PARTITION BY RANGE (a);
            CREATE TABLE public.p2_2 PARTITION OF public.p2 FOR VALUES FROM (10) TO (15);
            CREATE TRIGGER aft_row AFTER INSERT ON public.parted FOR EACH ROW EXECUTE FUNCTION public.f();
            ALTER TABLE public.p2_2 ENABLE ALWAYS TRIGGER aft_row;
            ALTER TABLE public.p1 DISABLE TRIGGER aft_row;
            """)]);

        // Assert
        var trigger = model.Triggers.Values.Single();
        CollectionAssert.AreEqual(new[] { "parted", "public.p1", "public.p2_2" }, trigger.ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "public.f" }, trigger.ReferencedFunctions.ToArray());
    }

    [TestMethod]
    public void APublicationsColumnsAreNormalizedInOrder()
    {
        // Act
        var publication = Declare("CREATE TABLE public.t (a int, b int, c int); CREATE PUBLICATION p FOR TABLE public.t (c, a, b);").Publications.Values.Single();

        // Assert
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, publication.Tables.Single().NormalizedColumns.ToArray());
        CollectionAssert.AreEqual(new[] { "c", "a", "b" }, publication.Tables.Single().Columns.ToArray());
    }

    [TestMethod]
    public void NoModelOrTreesIsRefused()
    {
        // Act / Assert
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new DeclarationPass().Execute(null!, [])).ParamName);
        Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new DeclarationPass().Execute(DatabaseModel.Empty, null!)).ParamName);
    }

    private static DatabaseModel Declare(string sql) => Declare(new PgQueryParser().Parse(sql));

    private static DatabaseModel Declare(SqlSyntaxTree tree)
    {
        var model = DatabaseModel.Empty;
        new DeclarationPass().Execute(model, [tree]);
        return model;
    }
}
