// G-459 (package P1)
using Hkmast.Diff;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.CreateSqlSupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-459: the <c>CREATE EXTENSION</c>, <c>CREATE TYPE</c>, <c>CREATE OPERATOR</c>, <c>CREATE CAST</c> and <c>CREATE SEQUENCE</c> <c>publish</c> writes, found by mutation
/// testing: an extension or base type built from the model when its text was not read, a range type's options, a composite type's comments, an operator or cast missing
/// what its statement needs, a cast's function arguments, and a sequence's type, owner and comment.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TypeOperatorCastSequenceCreateSqlDeployTests
{
    private const string BaseType = """
        CREATE TYPE public.xint4;
        CREATE FUNCTION public.xint4in(cstring) RETURNS public.xint4 LANGUAGE internal IMMUTABLE STRICT AS $$int4in$$;
        CREATE FUNCTION public.xint4out(public.xint4) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$int4out$$;
        CREATE TYPE public.xint4 (INPUT = xint4in, OUTPUT = xint4out, INTERNALLENGTH = 4, PASSEDBYVALUE, ALIGNMENT = int4);
        """;

    [TestMethod]
    public void AnExtensionStatedWithCommentIsCreatedThenCommented()
    {
        const string sql = "CREATE EXTENSION hstore;\nCOMMENT ON EXTENSION hstore IS 'ext';";

        Assert.AreEqual("CREATE EXTENSION hstore;\nCOMMENT ON EXTENSION \"hstore\" IS 'ext';", CreateSql(sql, Build(sql).Types.Keys.Single()));
    }

    [TestMethod]
    public void AnExtensionWithoutItsTextIsBuiltWithTheSchemaAndVersionItStates()
    {
        var extension = Build("CREATE SCHEMA ext;\nCREATE EXTENSION hstore SCHEMA ext VERSION '1.8';").Types.Values.Single() with { ExtensionWrittenText = null };

        Assert.AreEqual("CREATE EXTENSION \"hstore\" SCHEMA \"ext\" VERSION '1.8';", Generate(extension, ChangeNodeKind.Type));
        Assert.AreEqual("CREATE EXTENSION \"hstore\";", Generate(extension with { ExtensionSchemaStated = false, ExtensionVersion = null }, ChangeNodeKind.Type));
    }

    [TestMethod]
    public void AnExtensionWhoseStatedSchemaHasNoNameIsCreatedWithoutOne()
    {
        var extension = Build("CREATE SCHEMA ext;\nCREATE EXTENSION hstore SCHEMA ext;").Types.Values.Single() with { ExtensionWrittenText = null };

        Assert.AreEqual("CREATE EXTENSION \"hstore\";", Generate(extension with { SchemaName = null }, ChangeNodeKind.Type));
        Assert.AreEqual("CREATE EXTENSION \"hstore\";", Generate(extension with { SchemaName = "" }, ChangeNodeKind.Type));
    }

    [TestMethod]
    public void ABaseTypeWithoutItsTextIsBuiltWithEveryOptionExplicit()
    {
        var type = BaseTypeWithoutText(new BaseTypeOptionsDefinition
        {
            Functions = new Dictionary<string, string> { ["INPUT"] = "public.xint4in", ["OUTPUT"] = "public.xint4out" },
        });

        Assert.AreEqual(
            "CREATE TYPE \"public\".\"xint4\" (INPUT = public.xint4in, OUTPUT = public.xint4out, INTERNALLENGTH = VARIABLE, ALIGNMENT = int4, STORAGE = plain, "
                + "CATEGORY = 'U', PREFERRED = false, DELIMITER = ',', COLLATABLE = false);",
            Generate(type, ChangeNodeKind.Type));
    }

    [TestMethod]
    public void ABaseTypeWithoutItsTextIsBuiltWithTheOptionsItStatesAndItsFunctionsAsWritten()
    {
        var type = BaseTypeWithoutText(new BaseTypeOptionsDefinition
        {
            Functions = new Dictionary<string, string> { ["INPUT"] = "public.xint4in", ["OUTPUT"] = "public.xint4out", ["RECEIVE"] = "public.xint4recv" },
            WrittenFunctions = new Dictionary<string, string> { ["INPUT"] = "xint4in", ["OUTPUT"] = "xint4out" },
            Like = "integer",
            InternalLength = 8,
            PassedByValue = true,
            Alignment = "d",
            Storage = "x",
            Category = "N",
            Preferred = true,
            Default = "it's",
            Element = "integer",
            Delimiter = ";",
            Collatable = true,
        });

        Assert.AreEqual(
            "CREATE TYPE \"public\".\"xint4\" (INPUT = xint4in, OUTPUT = xint4out, RECEIVE = public.xint4recv, LIKE = integer, INTERNALLENGTH = 8, PASSEDBYVALUE, ALIGNMENT = double, "
                + "STORAGE = extended, CATEGORY = 'N', PREFERRED = true, DEFAULT = 'it''s', ELEMENT = integer, DELIMITER = ';', COLLATABLE = true);",
            Generate(type, ChangeNodeKind.Type));
    }

    [TestMethod]
    [DataRow("c", "e", 0, "INTERNALLENGTH = 0, ALIGNMENT = char, STORAGE = external")]
    [DataRow("s", "m", 2, "INTERNALLENGTH = 2, ALIGNMENT = int2, STORAGE = main")]
    public void ABaseTypesAlignmentAndStorageCodesAreWrittenAsTheirNames(string alignment, string storage, int length, string expected)
    {
        var type = BaseTypeWithoutText(new BaseTypeOptionsDefinition { Alignment = alignment, Storage = storage, InternalLength = length });

        Assert.Contains($" ({expected}, CATEGORY", Generate(type, ChangeNodeKind.Type));
    }

    [TestMethod]
    public void ABaseTypeWithoutItsTextOrOptionsIsBuiltWithTheDefaults()
    {
        Assert.AreEqual(
            "CREATE TYPE \"public\".\"xint4\" (INTERNALLENGTH = VARIABLE, ALIGNMENT = int4, STORAGE = plain, CATEGORY = 'U', PREFERRED = false, DELIMITER = ',', COLLATABLE = false);",
            Generate(BaseTypeWithoutText(null), ChangeNodeKind.Type));
    }

    [TestMethod]
    public void ARangeTypeIsWrittenWithEveryOptionItStatesAndItsComment()
    {
        const string sql = """
            CREATE TYPE public.r AS RANGE (subtype = float8, subtype_opclass = float8_ops, collation = "C", canonical = public.can, subtype_diff = float8mi, multirange_type_name = public.rm);
            COMMENT ON TYPE public.r IS 'rc';
            """;

        Assert.AreEqual(
            "CREATE TYPE \"public\".\"r\" AS RANGE (SUBTYPE = float8, SUBTYPE_OPCLASS = float8_ops, COLLATION = \"C\", CANONICAL = public.can, SUBTYPE_DIFF = float8mi, MULTIRANGE_TYPE_NAME = public.rm);\n"
                + "COMMENT ON TYPE \"public\".\"r\" IS 'rc';",
            CreateSql(sql, "public.r"));
    }

    [TestMethod]
    public void ACompositeTypeIsWrittenWithItsFieldsAsWrittenThenItsCommentsEachOnALine()
    {
        const string sql = "CREATE TYPE public.c AS (x integer, y text COLLATE \"C\");\nCOMMENT ON TYPE public.c IS 'tc';\nCOMMENT ON COLUMN public.c.x IS 'xc';";

        Assert.AreEqual(
            "CREATE TYPE \"public\".\"c\" AS (\n    \"x\" integer,\n    \"y\" text COLLATE \"C\"\n);\nCOMMENT ON TYPE \"public\".\"c\" IS 'tc';\nCOMMENT ON COLUMN \"public\".\"c\".\"x\" IS 'xc';",
            CreateSql(sql, "public.c"));
    }

    [TestMethod]
    public void ACompositeFieldKnownWithoutItsTextIsWrittenWithItsType()
    {
        var type = Build("CREATE TYPE public.c AS (x int4);").Types.Values.Single();

        Assert.AreEqual(
            "CREATE TYPE \"public\".\"c\" AS (\n    \"x\" int4\n);",
            Generate(type with { CompositeFields = type.CompositeFields.Select(static field => field with { RawType = null }).ToList() }, ChangeNodeKind.Type));
    }

    [TestMethod]
    [DataRow("CREATE FUNCTION public.f(public.c, character varying) RETURNS int LANGUAGE sql AS 'SELECT 1';", "(public.c, character varying)", DisplayName = "one the project declares, with its argument types")]
    [DataRow("CREATE EXTENSION x;", "", DisplayName = "one it does not, as written")]
    public void ACastsFunctionWrittenWithoutArgumentTypes(string declared, string arguments)
    {
        var cast = Build("CREATE TYPE public.c AS (a int);\n" + declared + "\nCREATE CAST (public.c AS int) WITH FUNCTION public.f;").Casts.Values.Single();

        Assert.AreEqual($"CREATE CAST (public.c AS int)\n    WITH FUNCTION \"public\".\"f\"{arguments};", Generate(cast, ChangeNodeKind.Cast));
    }

    [TestMethod]
    public void AnOperatorWithoutASchemaIsNamedAloneAndOneWithoutItsFunctionIsRefused()
    {
        var definition = Build("CREATE FUNCTION public.f(int, int) RETURNS boolean LANGUAGE sql AS 'select true';\nCREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.f);")
            .Operators.Values.Single();

        Assert.AreEqual("CREATE OPERATOR === (\n    LEFTARG = int,\n    RIGHTARG = int,\n    FUNCTION = \"public\".\"f\"\n);", Generate(definition with { SchemaName = null }, ChangeNodeKind.Operator));
        Assert.IsTrue(IsRefused(definition with { FunctionName = null }, ChangeNodeKind.Operator));
        Assert.IsTrue(IsRefused(definition with { OperatorName = " " }, ChangeNodeKind.Operator));
        Assert.IsFalse(IsRefused(definition, ChangeNodeKind.Operator));
    }

    [TestMethod]
    public void AnOperatorWithOneOperandIsDroppedWithNoneForTheOther()
    {
        const string sql = "CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'select 1';\nCREATE OPERATOR public.!! (RIGHTARG = int, FUNCTION = public.f);\nCREATE OPERATOR public.## (LEFTARG = int, FUNCTION = public.f);";

        var statements = Statements(Publish(Build(sql), Build("CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'select 1';")));

        CollectionAssert.Contains(statements, "DROP OPERATOR \"public\".!! (NONE, int);");
        CollectionAssert.Contains(statements, "DROP OPERATOR \"public\".## (int, NONE);");
    }

    [TestMethod]
    public void ACastsFunctionIsWrittenWithEachOfItsArguments()
    {
        const string sql = """
            CREATE TYPE public.a AS (x int);
            CREATE TYPE public.b AS (x int);
            CREATE FUNCTION public.f(public.a, integer, boolean) RETURNS public.b LANGUAGE sql AS 'select null';
            CREATE CAST (public.a AS public.b) WITH FUNCTION public.f(public.a, integer, boolean) AS ASSIGNMENT;
            """;

        Assert.AreEqual("CREATE CAST (public.a AS public.b)\n    WITH FUNCTION \"public\".\"f\"(public.a, integer, boolean) AS ASSIGNMENT;", CreateSql(sql, Build(sql).Casts.Keys.Single()));
    }

    [TestMethod]
    public void ACastWithoutItsTypesIsRefusedAndOneWithoutAFunctionIsWithoutFunction()
    {
        var cast = Build("CREATE TYPE public.a AS (x int);\nCREATE CAST (int[] AS public.a) WITH INOUT;").Casts.Values.Single();

        Assert.IsTrue(IsRefused(cast with { SourceType = null }, ChangeNodeKind.Cast));
        Assert.IsTrue(IsRefused(cast with { TargetType = " " }, ChangeNodeKind.Cast));
        Assert.IsFalse(IsRefused(cast, ChangeNodeKind.Cast));
        Assert.AreEqual("CREATE CAST (int[] AS public.a)\n    WITHOUT FUNCTION;", Generate(cast with { Method = "function", FunctionName = null }, ChangeNodeKind.Cast));
    }

    [TestMethod]
    public void ACastsTypesKnownWithoutTheirTextAreWrittenAsAColumnsTypeIs()
    {
        var cast = Build("CREATE TYPE public.a AS (x int);\nCREATE CAST (integer[][] AS public.a) WITH INOUT;").Casts.Values.Single();

        Assert.AreEqual("CREATE CAST (integer[][] AS public.a)\n    WITH INOUT;", Generate(cast with { WrittenTypes = new Dictionary<string, string>() }, ChangeNodeKind.Cast));
    }

    [TestMethod]
    public void AnIdentitysSequenceIsLeftToItsColumnWithANoteSayingSo()
    {
        const string sql = "CREATE TABLE public.idt (id int GENERATED ALWAYS AS IDENTITY);";

        Assert.AreEqual(
            "-- Sequence \"public\".\"idt_id_seq\" is created implicitly by its identity column; no explicit CREATE SEQUENCE required.",
            CreateSql(sql, "public.idt_id_seq"));
    }

    [TestMethod]
    public void ASequenceIsWrittenWithItsTypeOptionsOwnerAndComment()
    {
        const string sql = """
            CREATE TABLE public.t (a int);
            CREATE SEQUENCE public.s1 AS integer INCREMENT BY 2 OWNED BY public.t.a;
            CREATE SEQUENCE public.s2;
            COMMENT ON SEQUENCE public.s2 IS 'sc';
            """;

        Assert.AreEqual("CREATE SEQUENCE \"public\".\"s1\" AS integer INCREMENT BY 2 OWNED BY public.t.\"a\";", Generate(Build(sql).Sequences["public.s1"], ChangeNodeKind.Sequence));
        Assert.AreEqual("CREATE SEQUENCE \"public\".\"s2\";\nCOMMENT ON SEQUENCE \"public\".\"s2\" IS 'sc';", CreateSql(sql, "public.s2"));
    }

    [TestMethod]
    public void ASequenceOwnedByATableButNoColumnIsWrittenWithoutAnOwner()
    {
        var sequence = Build("CREATE TABLE public.t (a int);\nCREATE SEQUENCE public.s1 OWNED BY public.t.a;").Sequences.Values.Single();

        Assert.AreEqual("CREATE SEQUENCE \"public\".\"s1\";", Generate(sequence with { OwnedByColumn = null }, ChangeNodeKind.Sequence));
        Assert.AreEqual("CREATE SEQUENCE \"public\".\"s1\";", Generate(sequence with { OwnedByTable = " " }, ChangeNodeKind.Sequence));
    }

    private static TypeDefinition BaseTypeWithoutText(BaseTypeOptionsDefinition? options)
        => Build(BaseType).Types["public.xint4"] with { BaseTypeWrittenText = null, BaseTypeOptions = options };

    [TestMethod]
    public void ACompositeFieldIsWrittenAsWrittenNotAsItsNormalizedName()
    {
        // "char" quoted is the one-byte type; unquoted, char is character(1).
        const string sql = "CREATE TYPE public.c AS (x \"char\");";

        Assert.AreEqual("CREATE TYPE \"public\".\"c\" AS (\n    \"x\" \"char\"\n);", CreateSql(sql, "public.c"));
    }
}
