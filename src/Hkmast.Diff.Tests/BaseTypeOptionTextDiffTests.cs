using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: the text a base type's options are shown in when they differ (G-267): every option, PostgreSQL's default for one not stated (<c>NONE</c> for a function or
/// <c>DEFAULT</c>, <c>VARIABLE</c> for the length), the storage and alignment by name, and <c>from LIKE</c> for the four values <c>LIKE</c> gives.
/// </summary>
[TestClass]
public sealed class BaseTypeOptionTextDiffTests
{
    private const string Functions = """
        CREATE FUNCTION public.t_in(cstring) RETURNS public.t LANGUAGE internal IMMUTABLE STRICT AS $$int4in$$;
        CREATE FUNCTION public.t_out(public.t) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$int4out$$;

        """;

    [TestMethod]
    public void EveryOptionIsShownInItsComparisonForm()
    {
        var detail = Detail(
            "CREATE TYPE public.t (INPUT = public.t_in, OUTPUT = public.t_out, INTERNALLENGTH = VARIABLE, ALIGNMENT = double, STORAGE = external, CATEGORY = 'N', PREFERRED = true, DEFAULT = 'z', ELEMENT = integer, DELIMITER = ';', COLLATABLE = true);",
            "CREATE TYPE public.t (INPUT = public.t_in, OUTPUT = public.t_out, INTERNALLENGTH = 0, PASSEDBYVALUE, ALIGNMENT = int2, STORAGE = main);");

        Assert.AreEqual(
            "ALIGNMENT = double, ANALYZE = NONE, CATEGORY = 'N', COLLATABLE = true, DEFAULT = 'z', DELIMITER = ';', ELEMENT = int4, INPUT = public.t_in, INTERNALLENGTH = VARIABLE, "
            + "OUTPUT = public.t_out, PASSEDBYVALUE = false, PREFERRED = true, RECEIVE = NONE, SEND = NONE, STORAGE = external, SUBSCRIPT = pg_catalog.raw_array_subscript_handler, "
            + "TYPMOD_IN = NONE, TYPMOD_OUT = NONE",
            detail.OldValue);
        Assert.AreEqual(
            "ALIGNMENT = int2, ANALYZE = NONE, CATEGORY = 'U', COLLATABLE = false, DEFAULT = NONE, DELIMITER = ',', ELEMENT = NONE, INPUT = public.t_in, INTERNALLENGTH = 0, "
            + "OUTPUT = public.t_out, PASSEDBYVALUE = true, PREFERRED = false, RECEIVE = NONE, SEND = NONE, STORAGE = main, SUBSCRIPT = NONE, TYPMOD_IN = NONE, TYPMOD_OUT = NONE",
            detail.NewValue);
    }

    [TestMethod]
    public void WhatLikeGivesIsShownAsFromLike()
    {
        var detail = Detail(
            "CREATE TYPE public.t (INPUT = public.t_in, OUTPUT = public.t_out, LIKE = integer);",
            "CREATE TYPE public.t (INPUT = public.t_in, OUTPUT = public.t_out, INTERNALLENGTH = 8, ALIGNMENT = char, STORAGE = plain);");

        Assert.AreEqual(
            "ALIGNMENT = from LIKE, ANALYZE = NONE, CATEGORY = 'U', COLLATABLE = false, DEFAULT = NONE, DELIMITER = ',', ELEMENT = NONE, INPUT = public.t_in, INTERNALLENGTH = from LIKE, "
            + "LIKE = int4, OUTPUT = public.t_out, PASSEDBYVALUE = from LIKE, PREFERRED = false, RECEIVE = NONE, SEND = NONE, STORAGE = from LIKE, SUBSCRIPT = NONE, TYPMOD_IN = NONE, "
            + "TYPMOD_OUT = NONE",
            detail.OldValue);
        StringAssert.Contains(detail.NewValue, "ALIGNMENT = char, ", "As PostgreSQL stores it (G-456).");
        StringAssert.Contains(detail.NewValue, "STORAGE = plain, ");
    }

    [TestMethod]
    [DataRow("ALIGNMENT = int4", "ALIGNMENT = int2", "ALIGNMENT = int2")]
    [DataRow("ALIGNMENT = int4", "ALIGNMENT = double", "ALIGNMENT = double")]
    [DataRow("STORAGE = plain", "STORAGE = external", "STORAGE = external")]
    [DataRow("STORAGE = plain", "STORAGE = extended", "STORAGE = extended")]
    [DataRow("STORAGE = plain", "STORAGE = plain, PREFERRED = true", "PREFERRED = true")]
    [DataRow("STORAGE = plain", "STORAGE = plain, DELIMITER = ';'", "DELIMITER = ';'")]
    public void EachValueIsShownByItsName(string find, string replace, string shown)
    {
        // A fixed-length type keeps its alignment as written (a variable-length one is at least int4).
        const string Type = "CREATE TYPE public.t (INPUT = public.t_in, OUTPUT = public.t_out, INTERNALLENGTH = 8, ALIGNMENT = int4, STORAGE = plain);";
        var detail = Detail(Type, Type.Replace(find, replace, StringComparison.Ordinal));

        StringAssert.Contains(detail.NewValue + ", ", shown + ", ");
    }

    [TestMethod]
    public void CharAlignmentIsShownByItsName()
    {
        // As pg_type.typalign stores it, the form a database's type is read in.
        const string Type = "CREATE TYPE public.t (INPUT = public.t_in, OUTPUT = public.t_out, INTERNALLENGTH = 8, ALIGNMENT = int4, STORAGE = plain);";
        var newModel = Build(Type);
        newModel.Types = newModel.Types.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value with { BaseTypeOptions = pair.Value.BaseTypeOptions! with { Alignment = "c" } },
            SqlIdentifiers.NameComparer);

        var detail = new DiffEngine().Diff(Build(Type), newModel).Modified.Single().Details.Single();

        StringAssert.Contains(detail.NewValue, "ALIGNMENT = char, ");
    }

    private static ModificationDetail Detail(string oldType, string newType)
    {
        var detail = new DiffEngine().Diff(Build(oldType), Build(newType)).Modified.Single().Details.Single();
        Assert.AreEqual(nameof(TypeDefinition.BaseTypeOptions), detail.PropertyName);
        return detail;
    }

    private static DatabaseModel Build(string type) => new SemanticPipeline().Execute([new PgQueryParser().Parse(Functions + type)]);
}
