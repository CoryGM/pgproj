// G-459 (package P6)
using PgProj.Diff;

namespace PgProj.Deploy.Tests;

/// <summary>
/// The SQL of an enum type's and a composite type's rebuild under its columns (G-191, G-119), statement by statement: the columns dropped, moved off the type,
/// moved onto the new one, and those whose default is all that names it; the DO blocks that name the column and the type when a value does not fit; the function
/// an array column moves through; and names that need quoting, or have no schema.
/// </summary>
[TestClass]
public sealed class TypeSwapOperationSqlDeployTests
{
    [TestMethod]
    public void AnEnumRebuildDropsMovesAndResetsEachColumnInOrder()
    {
        var operation = new EnumSwapOperation
        {
            NodeId = "app.mood",
            NodeKind = ChangeNodeKind.Type,
            SchemaName = "app",
            TypeName = "mood",
            RemovedLabels = ["sad"],
            Columns =
            [
                new EnumSwapColumn("app", "t", "gone", false, null, false) { Dropped = true },
                new EnumSwapColumn("app", "t", "a", false, "'happy'", true),
                new EnumSwapColumn(null, "u", "b", true, null, false),
                new EnumSwapColumn("app", "t", "c", false, null, false) { MovedToType = "app.feeling", MovedThrough = "text" },
                new EnumSwapColumn(null, "u", "d", false, null, false) { MovedToType = "text" },
                new EnumSwapColumn("app", "t", "e", false, "'x'", true) { DefaultOnly = true },
            ],
        };

        var sql = operation.GenerateSql().ReplaceLineEndings("\n");

        Assert.AreEqual(
            "ALTER TABLE \"app\".\"t\" DROP COLUMN \"gone\";\n"
            + "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"a\" DROP DEFAULT;\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"app\".\"t\" ALTER COLUMN \"a\" TYPE \"app\".\"mood\" USING \"a\"::text::\"app\".\"mood\";\n"
            + "EXCEPTION WHEN invalid_text_representation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a label the enum type % no longer has, so the type was not rebuilt: %', 'app.t.a', 'app.mood', SQLERRM\n"
            + "        USING HINT = 'Change or delete those rows first (a pre-deploy script can), or keep the label.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"a\" SET DEFAULT 'happy';\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"u\" ALTER COLUMN \"b\" TYPE \"app\".\"mood\"[] USING \"b\"::text[]::\"app\".\"mood\"[];\n"
            + "EXCEPTION WHEN invalid_text_representation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a label the enum type % no longer has, so the type was not rebuilt: %', 'u.b', 'app.mood', SQLERRM\n"
            + "        USING HINT = 'Change or delete those rows first (a pre-deploy script can), or keep the label.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"app\".\"t\" ALTER COLUMN \"c\" TYPE app.feeling USING \"c\"::text::app.feeling;\n"
            + "EXCEPTION WHEN invalid_text_representation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a value its new type % cannot take, so it was not moved: %', 'app.t.c', 'app.feeling', SQLERRM\n"
            + "        USING HINT = 'Change or delete those rows first (a pre-deploy script can), or keep the column''s type.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"u\" ALTER COLUMN \"d\" TYPE text USING \"d\"::text;\n"
            + "EXCEPTION WHEN invalid_text_representation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a value its new type % cannot take, so it was not moved: %', 'u.d', 'text', SQLERRM\n"
            + "        USING HINT = 'Change or delete those rows first (a pre-deploy script can), or keep the column''s type.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"e\" DROP DEFAULT;\n"
            + "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"e\" SET DEFAULT 'x';\n"
            + "DROP TYPE \"app\".\"mood_pgproj_old\";",
            sql);
    }

    [TestMethod]
    public void AnEnumWithoutASchemaIsNamedAloneAndItsQuotesAreDoubled()
    {
        var operation = new EnumSwapOperation
        {
            NodeId = "mo\"od",
            NodeKind = ChangeNodeKind.Type,
            SchemaName = null,
            TypeName = "mo\"od",
            RemovedLabels = [],
            Columns = [new EnumSwapColumn(null, "t'1", "c", false, null, false)],
        };

        var sql = operation.GenerateSql().ReplaceLineEndings("\n");

        StringAssert.Contains(sql, "    ALTER TABLE \"t'1\" ALTER COLUMN \"c\" TYPE \"mo\"\"od\" USING \"c\"::text::\"mo\"\"od\";\n", sql);
        StringAssert.Contains(sql, "no longer has, so the type was not rebuilt: %', 't''1.c', 'mo\"od', SQLERRM\n", sql);
        Assert.EndsWith("\nDROP TYPE \"mo\"\"od_pgproj_old\";", sql);
    }

    [TestMethod]
    public void TheRenameOutOfTheWayQuotesTheTypeAndItsOldName()
    {
        var operation = new EnumSwapRenameOperation { NodeId = "mood", NodeKind = ChangeNodeKind.Type, SchemaName = null, TypeName = "Mood" };

        Assert.AreEqual("ALTER TYPE \"Mood\" RENAME TO \"Mood_pgproj_old\";", operation.GenerateSql());
    }

    [TestMethod]
    public void ASwapNameNeedsATypeNameAndASuffix()
    {
        Assert.AreEqual("typeName", Assert.ThrowsExactly<ArgumentNullException>(static () => EnumSwapRenameOperation.SwapName(null!, "_x")).ParamName);
        Assert.AreEqual("suffix", Assert.ThrowsExactly<ArgumentNullException>(static () => EnumSwapRenameOperation.SwapName("t", null!)).ParamName);
    }

    [TestMethod]
    public void ACompositeRebuildMovesItsColumnsInPlaceAndAnArrayThroughAFunctionMadeForIt()
    {
        var operation = new CompositeSwapOperation
        {
            NodeId = "app.c",
            NodeKind = ChangeNodeKind.Type,
            SchemaName = "app",
            TypeName = "c",
            OldFieldNames = ["p", "q"],
            NewFieldNames = ["q", "p", "r"],
            Columns =
            [
                new EnumSwapColumn("app", "t", "gone", false, null, false) { Dropped = true },
                new EnumSwapColumn("app", "t", "a", false, "ROW(1, 2, 3)::app.c", true),
                new EnumSwapColumn(null, "u", "b", true, null, false),
            ],
        };

        var sql = operation.GenerateSql().ReplaceLineEndings("\n");

        Assert.AreEqual(
            "CREATE FUNCTION \"app\".\"c_pgproj_move\"(v \"app\".\"c_pgproj_old\"[], c text) RETURNS \"app\".\"c\"[] LANGUAGE plpgsql AS $pgproj_move$\n"
            + "BEGIN\n"
            + "    IF v IS NULL THEN RETURN NULL; END IF;\n"
            + "    IF array_ndims(v) IS NULL THEN RETURN '{}'; END IF;\n"
            + "    IF array_ndims(v) > 1 THEN\n"
            + "        RAISE EXCEPTION 'the column % holds a multi-dimensional array, which pgproj does not move to the changed composite type %', c, 'app.c'\n"
            + "            USING ERRCODE = 'feature_not_supported', HINT = 'Change the column by hand (ALTER TABLE ... ALTER COLUMN ... TYPE ... USING ...), or keep the type.';\n"
            + "    END IF;\n"
            + "    RETURN ARRAY(SELECT CASE WHEN v[i]::text IS NULL THEN NULL ELSE ROW((v[i]).\"q\", (v[i]).\"p\", NULL)::text::\"app\".\"c\" END FROM generate_subscripts(v, 1) AS i ORDER BY i);\n"
            + "END\n"
            + "$pgproj_move$;\n"
            + "ALTER TABLE \"app\".\"t\" DROP COLUMN \"gone\";\n"
            + "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"a\" DROP DEFAULT;\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"app\".\"t\" ALTER COLUMN \"a\" TYPE \"app\".\"c\" USING CASE WHEN \"a\"::text IS NULL THEN NULL ELSE ROW((\"a\").\"q\", (\"a\").\"p\", NULL)::text::\"app\".\"c\" END;\n"
            + "EXCEPTION WHEN data_exception OR integrity_constraint_violation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a value the composite type % cannot take after the change, so the type was not rebuilt: %', 'app.t.a', 'app.c', SQLERRM\n"
            + "        USING ERRCODE = SQLSTATE, HINT = 'Change those rows first (a pre-deploy script can), or keep the field''s type.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"a\" SET DEFAULT ROW(1, 2, 3)::app.c;\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"u\" ALTER COLUMN \"b\" TYPE \"app\".\"c\"[] USING \"app\".\"c_pgproj_move\"(\"b\", 'u.b');\n"
            + "EXCEPTION WHEN data_exception OR integrity_constraint_violation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a value the composite type % cannot take after the change, so the type was not rebuilt: %', 'u.b', 'app.c', SQLERRM\n"
            + "        USING ERRCODE = SQLSTATE, HINT = 'Change those rows first (a pre-deploy script can), or keep the field''s type.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "DROP FUNCTION \"app\".\"c_pgproj_move\"(\"app\".\"c_pgproj_old\"[], text);\n"
            + "DROP TYPE \"app\".\"c_pgproj_old\";",
            sql);
    }

    [TestMethod]
    public void ACompositeRebuildMakesTheFunctionWhenAnyArrayColumnNeedsIt()
    {
        var operation = CompositeSwap(
            ["p", "q"],
            ["q", "p"],
            new EnumSwapColumn("app", "t", "a", false, null, false),
            new EnumSwapColumn("app", "t", "b", true, null, false));

        var sql = operation.GenerateSql();

        StringAssert.Contains(sql, "CREATE FUNCTION \"app\".\"c_pgproj_move\"", sql);
        StringAssert.Contains(sql, "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"b\" TYPE \"app\".\"c\"[] USING \"app\".\"c_pgproj_move\"(\"b\", 'app.t.b');", sql);
    }

    [TestMethod]
    public void ACompositeRebuildMakesNoFunctionForAnArrayColumnMovedOffTheType()
    {
        var operation = CompositeSwap(
            ["p", "q"],
            ["q", "p"],
            new EnumSwapColumn("app", "t", "a", true, null, false) { MovedToType = "text[]" });

        var sql = operation.GenerateSql();

        Assert.DoesNotContain("pgproj_move", sql);
    }

    [TestMethod]
    public void ACompositeWhoseFieldsLineUpMovesAnArrayThroughItsText()
    {
        var operation = CompositeSwap(["p", "q"], ["p", "q"], new EnumSwapColumn("app", "t", "b", true, null, false));

        var sql = operation.GenerateSql();

        StringAssert.Contains(sql, "ALTER TABLE \"app\".\"t\" ALTER COLUMN \"b\" TYPE \"app\".\"c\"[] USING \"b\"::text::\"app\".\"c\"[];", sql);
        Assert.DoesNotContain("pgproj_move", sql);
    }

    [TestMethod]
    public void AColumnMovedOffACompositeGoesStraightToItsNewTypeInABlockThatNamesIt()
    {
        var operation = CompositeSwap(
            ["p"],
            ["p"],
            new EnumSwapColumn(null, "u", "m", false, "'x'", true) { MovedToType = "text" },
            new EnumSwapColumn("app", "t", "n", false, null, false) { MovedToType = "app.d", MovedThrough = "text" });

        var sql = operation.GenerateSql().ReplaceLineEndings("\n");

        Assert.AreEqual(
            "ALTER TABLE \"u\" ALTER COLUMN \"m\" DROP DEFAULT;\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"u\" ALTER COLUMN \"m\" TYPE text USING \"m\"::text;\n"
            + "EXCEPTION WHEN data_exception OR integrity_constraint_violation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a value its new type % cannot take, so it was not moved: %', 'u.m', 'text', SQLERRM\n"
            + "        USING ERRCODE = SQLSTATE, HINT = 'Change those rows first (a pre-deploy script can), or keep the column''s type.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "ALTER TABLE \"u\" ALTER COLUMN \"m\" SET DEFAULT 'x';\n"
            + "DO $pgproj$\n"
            + "BEGIN\n"
            + "    ALTER TABLE \"app\".\"t\" ALTER COLUMN \"n\" TYPE app.d USING \"n\"::text::app.d;\n"
            + "EXCEPTION WHEN data_exception OR integrity_constraint_violation THEN\n"
            + "    RAISE EXCEPTION 'the column % holds a value its new type % cannot take, so it was not moved: %', 'app.t.n', 'app.d', SQLERRM\n"
            + "        USING ERRCODE = SQLSTATE, HINT = 'Change those rows first (a pre-deploy script can), or keep the column''s type.';\n"
            + "END\n"
            + "$pgproj$;\n"
            + "DROP TYPE \"app\".\"c_pgproj_old\";",
            sql);
    }

    [TestMethod]
    public void ACompositeWithoutASchemaIsNamedAloneInTheRefusalText()
    {
        var operation = new CompositeSwapOperation
        {
            NodeId = "c",
            NodeKind = ChangeNodeKind.Type,
            SchemaName = null,
            TypeName = "c",
            OldFieldNames = ["p"],
            NewFieldNames = ["p"],
            Columns = [new EnumSwapColumn(null, "t", "a", false, null, false)],
        };

        var sql = operation.GenerateSql().ReplaceLineEndings("\n");

        StringAssert.Contains(sql, "    ALTER TABLE \"t\" ALTER COLUMN \"a\" TYPE \"c\" USING CASE WHEN \"a\"::text IS NULL THEN NULL ELSE ROW((\"a\").\"p\")::text::\"c\" END;\n", sql);
        StringAssert.Contains(sql, "so the type was not rebuilt: %', 't.a', 'c', SQLERRM\n", sql);
        Assert.EndsWith("\nDROP TYPE \"c_pgproj_old\";", sql);
    }

    [TestMethod]
    public void FieldsLineUpOnlyWhenBothTypesHaveTheSameFieldsInTheSameOrder()
    {
        Assert.IsTrue(CompositeSwap(["p", "q"], ["p", "q"]).FieldsLineUp);
        Assert.IsFalse(CompositeSwap(["p", "q"], ["q", "p"]).FieldsLineUp);
        Assert.IsFalse(CompositeSwap(["p", "q"], ["p"]).FieldsLineUp);
        Assert.IsFalse(CompositeSwap(["p"], ["p", "q"]).FieldsLineUp);
        Assert.IsFalse(CompositeSwap(["p", "q"], ["p", "r"]).FieldsLineUp);
    }

    [TestMethod]
    public void ARowByNameTakesEachNewFieldFromTheOldFieldOfItsNameOrNull()
    {
        var row = CompositeRow.ByName(["p", "q"], ["q", "r"]);

        Assert.AreEqual("CASE WHEN v::text IS NULL THEN NULL ELSE ROW((v).\"q\", NULL)::text::t END", row.Expression("v", "t"));
        CollectionAssert.AreEqual(new[] { "p", "q" }, row.SourceFieldNames.ToArray());
    }

    [TestMethod]
    public void ARowWithANestedFieldDoesNotLineUpEvenWhenItsFieldsDo()
    {
        var nested = new CompositeRow(["x"], [new CompositeFieldSource("x", "x")]);
        var row = new CompositeRow(["a", "b"], [new CompositeFieldSource("a", "a"), new CompositeFieldSource("b", "b") { Nested = nested, NestedType = "\"n\"" }]);

        Assert.IsFalse(row.LinesUp);
    }

    [TestMethod]
    public void ADroppedColumnIsOnlyDroppedThoughItHasALiveDefault()
    {
        var gone = new EnumSwapColumn("app", "t", "gone", false, "'x'", true) { Dropped = true };
        var enumSwap = new EnumSwapOperation { NodeId = "app.mood", NodeKind = ChangeNodeKind.Type, SchemaName = "app", TypeName = "mood", RemovedLabels = ["sad"], Columns = [gone] };

        foreach (var sql in new[] { enumSwap.GenerateSql(), CompositeSwap(["p"], ["p"], gone).GenerateSql() })
        {
            StringAssert.Contains(sql, "ALTER TABLE \"app\".\"t\" DROP COLUMN \"gone\";", sql);
            Assert.DoesNotContain("DEFAULT", sql);
        }
    }

    private static CompositeSwapOperation CompositeSwap(IReadOnlyList<string> oldFields, IReadOnlyList<string> newFields, params EnumSwapColumn[] columns)
        => new()
        {
            NodeId = "app.c",
            NodeKind = ChangeNodeKind.Type,
            SchemaName = "app",
            TypeName = "c",
            OldFieldNames = oldFields,
            NewFieldNames = newFields,
            Columns = columns,
        };
}
