// G-459 (package P2)
using static Hkmast.Deploy.Tests.P2DeploySupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// A type changed in place: a base type's alterable options in one <c>ALTER TYPE ... SET</c>, an extension's version, schema, and comment, a composite type's
/// fields, and a domain's default, NOT NULL, checks, and comment.
/// </summary>
[TestClass]
public sealed class TypeInPlaceAlterDeployTests
{
    private const string Functions = """
        CREATE FUNCTION public.xin(cstring) RETURNS public.xt LANGUAGE internal IMMUTABLE STRICT AS $$textin$$;
        CREATE FUNCTION public.xout(public.xt) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$textout$$;
        CREATE FUNCTION public.xrecv(internal) RETURNS public.xt LANGUAGE internal IMMUTABLE STRICT AS $$textrecv$$;

        """;

    private const string BaseType = Functions + "CREATE TYPE public.xt (INTERNALLENGTH = VARIABLE, INPUT = public.xin, OUTPUT = public.xout";

    [TestMethod]
    [DataRow(", STORAGE = external", "STORAGE = external")]
    [DataRow(", STORAGE = main", "STORAGE = main")]
    [DataRow(", STORAGE = extended", "STORAGE = extended")]
    [DataRow(", RECEIVE = public.xrecv, STORAGE = external", "RECEIVE = public.xrecv, STORAGE = external")]
    public void ABaseTypesOptionsAreSetInOneStatement(string options, string expected)
        => Assert.AreEqual($"ALTER TYPE \"public\".\"xt\" SET ({expected});", Alter(BaseType + ");", BaseType + options + ");"));

    [TestMethod]
    public void ABaseTypesStorageLeftOutIsPlain()
        => Assert.AreEqual("ALTER TYPE \"public\".\"xt\" SET (STORAGE = plain);", Alter(BaseType + ", STORAGE = main);", BaseType + ");"));

    [TestMethod]
    public void AnExtensionsVersionSchemaAndCommentAreEachChanged()
    {
        var alters = Alters(Batch("CREATE EXTENSION citext SCHEMA public VERSION '1.5';", "CREATE SCHEMA ext; CREATE EXTENSION citext SCHEMA ext VERSION '1.6'; COMMENT ON EXTENSION citext IS 'c';"));

        CollectionAssert.AreEqual(
            new[] { "ALTER EXTENSION \"citext\" UPDATE TO '1.6';\nALTER EXTENSION \"citext\" SET SCHEMA \"ext\";\nCOMMENT ON EXTENSION \"citext\" IS 'c';" },
            alters.ToArray());
    }

    [TestMethod]
    public void ACompositeTypesFieldsAreDroppedRetypedAndAddedThenItsCommentSet()
        => Assert.AreEqual(
            "ALTER TYPE \"public\".\"ty\" DROP ATTRIBUTE \"c\";\nALTER TYPE \"public\".\"ty\" ALTER ATTRIBUTE \"b\" TYPE bigint;\nALTER TYPE \"public\".\"ty\" ADD ATTRIBUTE \"d\" text;\nCOMMENT ON TYPE \"public\".\"ty\" IS 'x';",
            Alter("CREATE TYPE public.ty AS (b int, c text);", "CREATE TYPE public.ty AS (b bigint, d text); COMMENT ON TYPE public.ty IS 'x';"));

    [TestMethod]
    public void AFieldsTypeWrittenAnotherWayIsNotRetyped()
        => Assert.AreEqual(
            "COMMENT ON TYPE \"public\".\"ty\" IS 'x';",
            Alter("CREATE TYPE public.ty AS (b int4, c character varying(5));", "CREATE TYPE public.ty AS (b integer, c varchar(5)); COMMENT ON TYPE public.ty IS 'x';"));

    [TestMethod]
    public void AFieldAddedToATypeATypedTableIsMadeOfCascadesWhenTheTableIsNew()
    {
        var alters = Alters(Batch("CREATE TYPE public.ty AS (b int);", "CREATE TYPE public.ty AS (b int, c text); CREATE TABLE public.t OF public.ty;"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER TYPE \"public\".\"ty\" ADD ATTRIBUTE \"c\" text CASCADE;", string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AFieldAddedToATypeATypedTableWasMadeOfCascadesWhenTheTableGoes()
    {
        var alters = Alters(Batch("CREATE TYPE public.ty AS (b int); CREATE TABLE public.t OF public.ty;", "CREATE TYPE public.ty AS (b int, c text);"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER TYPE \"public\".\"ty\" ADD ATTRIBUTE \"c\" text CASCADE;", string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void ADomainsDefaultAndNotNullAreSet()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" SET DEFAULT 1;\nALTER DOMAIN \"public\".\"d\" SET NOT NULL;",
            Alter("CREATE DOMAIN public.d AS int;", "CREATE DOMAIN public.d AS int NOT NULL DEFAULT 1;"));

    [TestMethod]
    public void ADomainsNotNullTakenAwayIsDroppedAndItsCommentSet()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" DROP NOT NULL;\nCOMMENT ON TYPE \"public\".\"d\" IS 'c';",
            Alter("CREATE DOMAIN public.d AS int NOT NULL;", "CREATE DOMAIN public.d AS int; COMMENT ON DOMAIN public.d IS 'c';"));

    [TestMethod]
    public void ADomainsCommentTakenAwayIsCleared()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" SET NOT NULL;\nCOMMENT ON TYPE \"public\".\"d\" IS NULL;",
            Alter("CREATE DOMAIN public.d AS int; COMMENT ON DOMAIN public.d IS 'c';", "CREATE DOMAIN public.d AS int NOT NULL;"));

    [TestMethod]
    public void ADomainsNamedCheckTakenAwayIsDroppedAndAValidOneKeptIsLeftAlone()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" DROP CONSTRAINT \"c1\";",
            Alter("CREATE DOMAIN public.d AS int CONSTRAINT c1 CHECK (VALUE > 0) CONSTRAINT c2 CHECK (VALUE < 9);", "CREATE DOMAIN public.d AS int CONSTRAINT c2 CHECK (VALUE < 9);"));

    [TestMethod]
    public void ADomainsNamedCheckMadeValidIsValidated()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" VALIDATE CONSTRAINT \"c1\";",
            Alter("CREATE DOMAIN public.d AS int; ALTER DOMAIN public.d ADD CONSTRAINT c1 CHECK (VALUE > 0) NOT VALID;", "CREATE DOMAIN public.d AS int CONSTRAINT c1 CHECK (VALUE > 0);"));

    [TestMethod]
    public void ADomainsUnnamedCheckMadeValidIsValidatedUnderItsDatabaseName()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" VALIDATE CONSTRAINT \"d_check\";",
            Alter("CREATE DOMAIN public.d AS int; ALTER DOMAIN public.d ADD CONSTRAINT d_check CHECK (VALUE > 0) NOT VALID;", "CREATE DOMAIN public.d AS int CHECK (VALUE > 0);"));

    [TestMethod]
    public void ADomainsUnnamedChecksAreAddedUnnamedAsValidOrNot()
        => Assert.AreEqual(
            "ALTER DOMAIN \"public\".\"d\" ADD CHECK (VALUE > 0) NOT VALID;\nALTER DOMAIN \"public\".\"d\" ADD CHECK (VALUE < 9);",
            Alter("CREATE DOMAIN public.d AS int;", "CREATE DOMAIN public.d AS int; ALTER DOMAIN public.d ADD CHECK (VALUE > 0) NOT VALID; ALTER DOMAIN public.d ADD CHECK (VALUE < 9);"));
}
