namespace PgProj.Deploy.Tests;

/// <summary>
/// G-372: an object that casts to a type a project cast converts to (<c>id::app.mood</c>, with <c>CREATE CAST (int AS app.mood)</c>) is created after the cast,
/// and so after the cast's function, whatever order the files are in; when both are removed it is dropped first. Each create case was planned the wrong way
/// before the fix: nothing ordered a cast.
/// </summary>
[TestClass]
public sealed class CastUseOrderTests
{
    private const string Base = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (id int, n text);
        CREATE FUNCTION app.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$;
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE FUNCTION app.mood_of(i int) RETURNS app.mood LANGUAGE sql IMMUTABLE AS $$SELECT 'a'::app.mood$$;
        CREATE FUNCTION app.int_of(m app.mood) RETURNS int LANGUAGE sql IMMUTABLE AS $$SELECT 1$$;

        """;

    private const string ToMood = " CREATE CAST (int AS app.mood) WITH FUNCTION app.mood_of(int);";
    private const string FromMood = " CREATE CAST (app.mood AS int) WITH FUNCTION app.int_of(app.mood);";
    private const string CastCreate = "CREATE CAST";
    private const string CastDrop = "DROP CAST";

    public static IEnumerable<object[]> Cases()
    {
        // The issue's list: a view, a CHECK, an index expression, a column default, a RETURN body, a policy, a trigger WHEN, a domain CHECK.
        yield return ["CREATE VIEW app.v AS SELECT id::app.mood AS m FROM app.t;" + ToMood, "CREATE OR REPLACE VIEW \"app\".\"v\"", "DROP VIEW \"app\".\"v\""];
        yield return ["ALTER TABLE app.t ADD CONSTRAINT t_k CHECK (id::app.mood IS NOT NULL);" + ToMood, "ALTER TABLE \"app\".\"t\"\nADD CONSTRAINT", "ALTER TABLE \"app\".\"t\" DROP CONSTRAINT"];
        yield return ["CREATE INDEX ix ON app.t ((id::app.mood));" + ToMood, "CREATE INDEX", "DROP INDEX"];
        yield return ["CREATE TABLE app.d (id int, m app.mood DEFAULT 1::app.mood);" + ToMood, "CREATE TABLE \"app\".\"d\"", "DROP TABLE \"app\".\"d\""];
        yield return ["CREATE FUNCTION app.f(i int) RETURNS app.mood LANGUAGE sql RETURN i::app.mood;" + ToMood, "CREATE OR REPLACE FUNCTION \"app\".\"f\"(", "DROP FUNCTION \"app\".\"f\"("];
        yield return ["CREATE POLICY p ON app.t USING (id::app.mood IS NOT NULL);" + ToMood, "CREATE POLICY", "DROP POLICY"];
        yield return ["CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.id::app.mood IS NOT NULL) EXECUTE FUNCTION app.tf();" + ToMood, "CREATE TRIGGER", "DROP TRIGGER"];
        yield return ["CREATE DOMAIN app.dd AS int CHECK (VALUE::app.mood IS NOT NULL);" + ToMood, "CREATE DOMAIN \"app\".\"dd\"", "DROP DOMAIN \"app\".\"dd\""];

        // Also: a procedure body, a generated column, a routine parameter's DEFAULT, a rule's WHERE, a statistics expression.
        yield return ["CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT 1::app.mood; END;" + ToMood, "CREATE OR REPLACE PROCEDURE \"app\".\"p\"", "DROP PROCEDURE \"app\".\"p\""];
        yield return ["CREATE TABLE app.g (id int, b boolean GENERATED ALWAYS AS (id::app.mood IS NOT NULL) STORED);" + ToMood, "CREATE TABLE \"app\".\"g\"", "DROP TABLE \"app\".\"g\""];
        yield return ["CREATE FUNCTION app.f(m app.mood DEFAULT 1::app.mood) RETURNS int LANGUAGE plpgsql AS $$BEGIN RETURN 1; END$$;" + ToMood, "CREATE OR REPLACE FUNCTION \"app\".\"f\"(", "DROP FUNCTION \"app\".\"f\"("];
        yield return ["CREATE RULE r AS ON UPDATE TO app.t WHERE NEW.id::app.mood IS NOT NULL DO ALSO SELECT 1;" + ToMood, "CREATE RULE", "DROP RULE"];
        yield return ["CREATE STATISTICS app.st ON (id::app.mood), n FROM app.t;" + ToMood, "CREATE STATISTICS", "DROP STATISTICS"];

        // A cast from a project type to a built-in one, used as ::int.
        yield return ["CREATE VIEW app.v AS SELECT ('a'::app.mood)::int AS i;" + FromMood, "CREATE OR REPLACE VIEW \"app\".\"v\"", "DROP VIEW \"app\".\"v\""];
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatCastsIsCreatedAfterTheCast(string extra, string userCreate, string userDrop)
        => DependencyOrderAssert.CreatedBefore(Base, extra, CastCreate, userCreate);

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatCastsIsDroppedBeforeTheCast(string extra, string userCreate, string userDrop)
        => DependencyOrderAssert.DroppedBefore(Base, extra, userDrop, CastDrop);

    [TestMethod]
    public void ACastToABaseTypeComesAfterTheType()
    {
        // A base type as init writes one (unqualified names, the cast's file first): its I/O functions return and take the type, so they name it, and the
        // cast to it must still come after the full definition, which comes after the functions.
        DependencyOrderAssert.CreatedBefore(
            "CREATE TABLE public.plain_t (id int);",
            """
            CREATE CAST (integer AS xint4) WITHOUT FUNCTION;
            CREATE TYPE public.xint4;
            CREATE OR REPLACE FUNCTION public.xint4in(cstring) RETURNS xint4 LANGUAGE internal IMMUTABLE STRICT AS $function$int4in$function$;
            CREATE OR REPLACE FUNCTION public.xint4out(xint4) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $function$int4out$function$;
            CREATE OR REPLACE FUNCTION public.xint4recv(internal) RETURNS xint4 LANGUAGE internal IMMUTABLE STRICT AS $function$int4recv$function$;
            CREATE OR REPLACE FUNCTION public.xint4send(xint4) RETURNS bytea LANGUAGE internal IMMUTABLE STRICT AS $function$int4send$function$;
            CREATE TYPE public.xint4 (INPUT = public.xint4in, OUTPUT = public.xint4out, RECEIVE = public.xint4recv, SEND = public.xint4send, INTERNALLENGTH = 4, PASSEDBYVALUE, ALIGNMENT = int4, STORAGE = plain);
            CREATE TABLE public.t (id integer PRIMARY KEY, v public.xint4);
            """,
            "CREATE TYPE public.xint4 (",
            CastCreate);
    }

    [TestMethod]
    public void TheCastsOwnFunctionIsNotOrderedAfterTheCast()
    {
        // A guard, not a case that failed: mood_of casts to app.mood in its body and is the cast's function, so the edge from it to the cast would be a cycle,
        // and is not added.
        DependencyOrderAssert.CreatedBefore(
            "CREATE SCHEMA app; CREATE TYPE app.mood AS ENUM ('a');",
            "CREATE FUNCTION app.mood_of(i int) RETURNS app.mood LANGUAGE sql IMMUTABLE AS $$SELECT 'a'::app.mood$$;" + ToMood,
            "CREATE OR REPLACE FUNCTION \"app\".\"mood_of\"(",
            CastCreate);
    }
}
