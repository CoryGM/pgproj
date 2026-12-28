// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the binder's symbol table finds (G-460): every built-in type name PostgreSQL has, matched as the parser writes it; a table, a column, a function,
/// and a type by key, by bare name when only one object has it, and by the owner's schema; a name two objects share found by neither of them.
/// </summary>
[TestClass]
public sealed class SymbolTableTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE SCHEMA other;
        CREATE TABLE app.p (id int, x int);
        CREATE TABLE other.p (id int);
        CREATE TABLE app.q (x int, w int);
        CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE VIEW app.v AS SELECT 1 AS one;
        """;

    [TestMethod]
    [DataRow("bigint")]
    [DataRow("bigserial")]
    [DataRow("bit")]
    [DataRow("bool")]
    [DataRow("boolean")]
    [DataRow("box")]
    [DataRow("bytea")]
    [DataRow("char")]
    [DataRow("character")]
    [DataRow("character varying")]
    [DataRow("cidr")]
    [DataRow("date")]
    [DataRow("decimal")]
    [DataRow("double precision")]
    [DataRow("inet")]
    [DataRow("int")]
    [DataRow("int2")]
    [DataRow("int4")]
    [DataRow("int8")]
    [DataRow("integer")]
    [DataRow("interval")]
    [DataRow("json")]
    [DataRow("jsonb")]
    [DataRow("line")]
    [DataRow("lseg")]
    [DataRow("macaddr")]
    [DataRow("money")]
    [DataRow("numeric")]
    [DataRow("path")]
    [DataRow("pg_lsn")]
    [DataRow("point")]
    [DataRow("polygon")]
    [DataRow("real")]
    [DataRow("serial")]
    [DataRow("smallint")]
    [DataRow("smallserial")]
    [DataRow("text")]
    [DataRow("time")]
    [DataRow("timetz")]
    [DataRow("timestamp")]
    [DataRow("timestamptz")]
    [DataRow("tsquery")]
    [DataRow("tsvector")]
    [DataRow("txid_snapshot")]
    [DataRow("uuid")]
    [DataRow("varchar")]
    [DataRow("xml")]
    [DataRow("bpchar")]
    [DataRow("float4")]
    [DataRow("float8")]
    [DataRow("varbit")]
    [DataRow("cid")]
    [DataRow("circle")]
    [DataRow("datemultirange")]
    [DataRow("int2vector")]
    [DataRow("int4multirange")]
    [DataRow("int8multirange")]
    [DataRow("jsonpath")]
    [DataRow("macaddr8")]
    [DataRow("name")]
    [DataRow("nummultirange")]
    [DataRow("oid")]
    [DataRow("oidvector")]
    [DataRow("pg_snapshot")]
    [DataRow("regclass")]
    [DataRow("regconfig")]
    [DataRow("regdictionary")]
    [DataRow("regnamespace")]
    [DataRow("regoper")]
    [DataRow("regoperator")]
    [DataRow("regproc")]
    [DataRow("regprocedure")]
    [DataRow("regrole")]
    [DataRow("regtype")]
    [DataRow("tid")]
    [DataRow("xid")]
    [DataRow("xid8")]
    [DataRow("any")]
    [DataRow("anyarray")]
    [DataRow("anycompatible")]
    [DataRow("anycompatiblearray")]
    [DataRow("anycompatiblemultirange")]
    [DataRow("anycompatiblenonarray")]
    [DataRow("anycompatiblerange")]
    [DataRow("anyelement")]
    [DataRow("anyenum")]
    [DataRow("anymultirange")]
    [DataRow("anynonarray")]
    [DataRow("anyrange")]
    [DataRow("cstring")]
    [DataRow("event_trigger")]
    [DataRow("fdw_handler")]
    [DataRow("index_am_handler")]
    [DataRow("internal")]
    [DataRow("language_handler")]
    [DataRow("opaque")]
    [DataRow("record")]
    [DataRow("table_am_handler")]
    [DataRow("trigger")]
    [DataRow("tsm_handler")]
    [DataRow("unknown")]
    [DataRow("void")]
    public void EachBuiltInTypeNameIsKnown(string name)
    {
        var symbols = new SymbolTable(DatabaseModel.Empty);

        Assert.IsTrue(symbols.IsKnownBuiltInType(name), name);
        Assert.IsTrue(symbols.IsKnownBuiltInType(name + "[]"), name + "[]");
        Assert.IsTrue(symbols.IsKnownBuiltInType("pg_catalog." + name), "pg_catalog." + name);
        Assert.IsTrue(symbols.IsKnownBuiltInType("PG_CATALOG." + name), "PG_CATALOG." + name);
        Assert.IsTrue(symbols.IsKnownBuiltInType("  " + name + "  "), "padded " + name);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("Name")]
    [DataRow("Date")]
    [DataRow("app.mood")]
    [DataRow("int4[][]")]
    public void ANameThatIsNoBuiltInTypeIsNotKnown(string name)
        => Assert.IsFalse(new SymbolTable(DatabaseModel.Empty).IsKnownBuiltInType(name), $"'{name}'");

    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.ThrowsExactly<ArgumentNullException>(() => new SymbolTable(null!));

    [TestMethod]
    public void ATableIsFoundByKeyAndByAnUnsharedBareName()
    {
        var symbols = new SymbolTable(Build(Schema));

        Assert.IsTrue(symbols.TryGetTable("app.p", out var byKey));
        Assert.AreEqual("app.p", byKey?.Key);
        Assert.IsTrue(symbols.TryGetTable(" app.q ", out var padded));
        Assert.AreEqual("app.q", padded?.Key);
        Assert.IsTrue(symbols.TryGetTable("q", out var bare));
        Assert.AreEqual("app.q", bare?.Key);
    }

    [TestMethod]
    public void ABareNameTwoTablesShareFindsNeither()
    {
        var symbols = new SymbolTable(Build(Schema));

        Assert.IsFalse(symbols.TryGetTable("p", out var table));
        Assert.IsNull(table);
        Assert.IsTrue(symbols.TryGetTable("other.p", out var other));
        Assert.AreEqual("other.p", other?.Key);
    }

    [TestMethod]
    public void AColumnIsFoundByKeyByTableAndNameAndByAnUnsharedName()
    {
        var symbols = new SymbolTable(Build(Schema));

        Assert.IsTrue(symbols.TryGetColumn("app.q.w", out var byKey));
        Assert.AreEqual("app.q.w", byKey?.Key);
        Assert.IsTrue(symbols.TryGetColumn("q.w", out var byTable));
        Assert.AreEqual("app.q.w", byTable?.Key);
        Assert.IsTrue(symbols.TryGetColumn("w", out var bare));
        Assert.AreEqual("app.q.w", bare?.Key);
        Assert.IsFalse(symbols.TryGetColumn("x", out _), "x is a column of app.p and of app.q.");
        Assert.IsFalse(symbols.TryGetColumn("p.id", out _), "p.id is a column of app.p and of other.p.");
    }

    [TestMethod]
    public void AColumnWithNoTableNameIsFoundByItsKeyAndName()
    {
        var model = Build(Schema);
        var table = model.Tables["app.q"];
        model = model with
        {
            Tables = new Dictionary<string, TableDefinition>(model.Tables, SqlIdentifiers.NameComparer)
            {
                ["app.q"] = table with { Columns = [.. table.Columns.Select(static column => column with { TableName = null })] },
            },
        };

        var symbols = new SymbolTable(model);

        Assert.IsTrue(symbols.TryGetColumn("app.q.w", out var byKey));
        Assert.AreEqual("app.q.w", byKey?.Key);
        Assert.IsTrue(symbols.TryGetColumn("w", out _));
    }

    [TestMethod]
    public void AnEmptyNameIsNotRegistered()
    {
        var model = Build(Schema);
        model = model with
        {
            Tables = new Dictionary<string, TableDefinition>(model.Tables, SqlIdentifiers.NameComparer)
            {
                ["app.q"] = model.Tables["app.q"] with { Name = string.Empty },
            },
        };

        var symbols = new SymbolTable(model);

        Assert.IsFalse(symbols.TryGetTable(string.Empty, out _));
        Assert.IsTrue(symbols.TryGetTable("app.q", out _));
    }

    [TestMethod]
    public void AFunctionAndATypeAreFoundByKeyAndByBareName()
    {
        var model = Build(Schema);
        var function = model.Functions.Values.Single(static candidate => candidate.Name == "f");
        var symbols = new SymbolTable(model);

        Assert.IsTrue(symbols.TryGetFunction(function.Key, out var byKey));
        Assert.AreSame(function, byKey);
        Assert.IsTrue(symbols.TryGetFunction("f", out var bareFunction));
        Assert.AreSame(function, bareFunction);
        Assert.IsTrue(symbols.TryGetType("app.mood", out var type));
        Assert.AreEqual("app.mood", type?.Key);
        Assert.IsTrue(symbols.TryGetType("mood", out var bareType));
        Assert.AreEqual("app.mood", bareType?.Key);
    }

    [TestMethod]
    public void AnOwnersSchemaFindsANameTheBareLookupCannot()
    {
        var model = Build(Schema);
        var symbols = new SymbolTable(model);
        var inApp = model.Views["app.v"];
        var inOther = model.Tables["other.p"];

        Assert.IsTrue(symbols.TryGetTable(inApp, "p", out var fromApp));
        Assert.AreEqual("app.p", fromApp?.Key);
        Assert.IsTrue(symbols.TryGetTable(inOther, "p", out var fromOther));
        Assert.AreEqual("other.p", fromOther?.Key);
        Assert.AreEqual("app.p", symbols.ResolveTable(inApp, "p")?.Key);
    }

    [TestMethod]
    public void AKeyIsFoundWhateverTheOwner()
    {
        var model = Build(Schema);
        var symbols = new SymbolTable(model);
        var noSchema = model.Views["app.v"] with { SchemaName = null };

        Assert.IsTrue(symbols.TryGetTable(noSchema, "other.p", out var table));
        Assert.AreEqual("other.p", table?.Key);
        Assert.IsTrue(symbols.TryGetType(noSchema, "app.mood", out var type));
        Assert.AreEqual("app.mood", type?.Key);
    }

    [TestMethod]
    public void ANameNeitherLookupFindsIsNotFound()
    {
        var model = Build(Schema);
        var symbols = new SymbolTable(model);
        var inApp = model.Views["app.v"];
        var noSchema = inApp with { SchemaName = null };

        Assert.IsFalse(symbols.TryGetTable(inApp, "nope", out var missing));
        Assert.IsNull(missing);
        Assert.IsFalse(symbols.TryGetTable(noSchema, "p", out var shared), "p is in two schemas, and an owner with no schema has none to look in.");
        Assert.IsNull(shared);
        Assert.IsNull(symbols.ResolveTable(noSchema, "p"));
        Assert.IsFalse(symbols.TryGetFunction(inApp, "nofn", out _));
        Assert.IsNull(symbols.ResolveFunction(inApp, "nofn"));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
