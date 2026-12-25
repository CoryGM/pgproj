// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// <see cref="DatabaseModel"/>'s lookups and keys: a materialized view or a sequence found along the search path or in a schema, a collation by either form of
/// its key, and the keys of each kind of object, which are their identities in the graph and in <c>diff</c>.
/// </summary>
[TestClass]
public sealed class DatabaseModelLookupTests
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (id int);
        CREATE MATERIALIZED VIEW app.mv AS SELECT id FROM app.t;
        CREATE VIEW app.v AS SELECT id FROM app.t;
        CREATE SEQUENCE app.s;
        CREATE COLLATION app.ci (provider = icu, locale = 'und');
        """;

    [TestMethod]
    public void AnUnqualifiedMaterializedViewIsFoundAlongTheSearchPastASchemaThatLacksIt()
    {
        // Act
        var model = Build(Objects, ["public", "app"]);

        // Assert
        Assert.AreEqual("app.mv", model.FindMaterializedView(null, "mv")?.Key);
        Assert.AreEqual("app.mv", model.FindMaterializedView("other", " mv ")?.Key);
        Assert.IsNull(model.FindMaterializedView(null, "v"), "a plain view is not a materialized view");
        Assert.IsNull(model.FindMaterializedView(null, "nope"));
        Assert.IsNull(model.FindMaterializedView(null, "other.mv"), "a qualified name is not looked for along the path");
    }

    [TestMethod]
    public void AMaterializedViewIsNotFoundOffTheSearchPath()
    {
        // Act
        var model = Build(Objects, ["public"]);

        // Assert
        Assert.IsNull(model.FindMaterializedView(null, "mv"));
        Assert.AreEqual("app.mv", model.FindMaterializedView("app", "mv")?.Key, "in the schema given");
        Assert.AreEqual("app.mv", model.FindMaterializedView(null, "app.mv")?.Key, "by its key");
    }

    [TestMethod]
    public void AnUnqualifiedSequenceIsFoundAlongTheSearchPathPastASchemaThatLacksIt()
    {
        // Act
        var model = Build(Objects, ["public", "app"]);

        // Assert
        Assert.AreEqual("app.s", model.FindSequence(null, "s")?.Key);
        Assert.AreEqual("app.s", model.FindSequence("other", "s")?.Key);
        Assert.IsNull(model.FindSequence(null, "nope"));
        Assert.IsNull(model.FindSequence(null, "other.s"), "a qualified name is not looked for along the path");
    }

    [TestMethod]
    public void ASequenceIsFoundInTheSchemaGivenWhenThePathDoesNotFindIt()
    {
        // Act
        var model = Build(Objects, ["public"]);

        // Assert
        Assert.AreEqual("app.s", model.FindSequence("app", "s")?.Key);
        Assert.IsNull(model.FindSequence(null, "s"));
        Assert.IsNull(model.FindSequence("  ", "s"), "a blank schema is no schema");
        Assert.IsNull(model.FindSequence(string.Empty, "s"));
    }

    [TestMethod]
    public void ACollationIsFoundByItsKeyWithOrWithoutItsKind()
    {
        // Act
        var model = Build(Objects, ["public"]);

        // Assert
        Assert.IsTrue(model.TryGetCollation("collation:app.ci", out var byKey));
        Assert.AreEqual("collation:app.ci", byKey?.Key);
        Assert.IsTrue(model.TryGetCollation("app.ci", out var byName));
        Assert.AreSame(byKey, byName);
    }

    [TestMethod]
    public void ABlankKeyIsRefused()
    {
        // Act / Assert
        var model = Build(Objects, ["public"]);
        Assert.ThrowsExactly<ArgumentException>(() => model.TryGetTable("  ", out _));
    }

    [TestMethod]
    public void TheSearchPathIsPublicUntilTheProjectSaysOtherwise()
    {
        // Act / Assert
        CollectionAssert.AreEqual(new[] { "public" }, DatabaseModel.Empty.SearchPath.ToArray());
    }

    [TestMethod]
    public void KeysRefuseAnEmptyName()
    {
        // Act / Assert
        Assert.ThrowsExactly<ArgumentException>(() => DatabaseModel.CreateKey("app", string.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => DatabaseModel.QualifyKey("app", string.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => DatabaseModel.CreateTriggerKey("app", "t", string.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => DatabaseModel.CreatePolicyKey("app", "t", string.Empty));
        Assert.ThrowsExactly<ArgumentException>(() => DatabaseModel.CreateEventTriggerKey(string.Empty));
        Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseModel.DisplayKey(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => DatabaseModel.ShownKey(null!));
    }

    [TestMethod]
    public void AColumnKeyWithoutATableIsTheColumnsNameInItsSchema()
    {
        // Act / Assert
        Assert.AreEqual("app.c", DatabaseModel.CreateColumnKey("app", null, "c"));
        Assert.AreEqual("app.c", DatabaseModel.CreateColumnKey("app", string.Empty, "c"));
        Assert.AreEqual("app.t.c", DatabaseModel.CreateColumnKey("app", "t", "c"));
    }

    [TestMethod]
    public void ATableQualifiedNameWithoutATableIsTheNameAsAKeyPart()
    {
        // Act / Assert
        Assert.AreEqual("\"a.b\"", DatabaseModel.CreateTableQualifiedName(null, "a.b"));
        Assert.AreEqual("\"a.b\"", DatabaseModel.CreateTableQualifiedName(string.Empty, "a.b"));
        Assert.AreEqual("t.c", DatabaseModel.CreateTableQualifiedName("t", "c"));
    }

    [TestMethod]
    public void ARoutineKeyHasItsArgumentListUnlessItsSignatureWasNotCaptured()
    {
        // Act / Assert: f() is not the relation f.
        Assert.AreEqual("app.f", DatabaseModel.CreateRoutineKey("app", "f", null));
        Assert.AreEqual("app.f()", DatabaseModel.CreateRoutineKey("app", "f", string.Empty));
        Assert.AreEqual("app.f()", DatabaseModel.CreateRoutineKey("app", "f", " "));
        Assert.AreEqual("app.f(int4)", DatabaseModel.CreateRoutineKey("app", "f", "integer"));
    }

    [TestMethod]
    public void APolicyKeyWithoutATableIsItsNameInItsSchema()
    {
        // Act / Assert
        Assert.AreEqual("policy:app.p", DatabaseModel.CreatePolicyKey("app", null, "p"));
        Assert.AreEqual("policy:app.t.p", DatabaseModel.CreatePolicyKey("app", "t", "p"));
    }

    [TestMethod]
    public void ATypeModifierCommaDoesNotSplitAnArgumentList()
    {
        // Act / Assert: numeric(10,2) is one type; its modifiers are not part of the signature.
        Assert.AreEqual("numeric,int4", DatabaseModel.CanonicalArgumentTypeSignature("numeric(10,2), integer"));
        Assert.AreEqual("int4,numeric", DatabaseModel.CanonicalArgumentTypeSignature("integer, numeric(10, 2)"));
        Assert.AreEqual("int4,int4", DatabaseModel.CanonicalArgumentTypeSignature("int, int4"));
        Assert.AreEqual(string.Empty, DatabaseModel.CanonicalArgumentTypeSignature("  "));
    }

    private static DatabaseModel Build(string sql, IReadOnlyList<string> searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);
}
