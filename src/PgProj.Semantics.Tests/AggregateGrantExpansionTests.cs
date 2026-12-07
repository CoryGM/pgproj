using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-388: in PostgreSQL <c>GRANT ... ON ALL FUNCTIONS IN SCHEMA s</c> applies to the schema's aggregates as well as its functions (never its procedures), so the grant
/// expands to an atom for each aggregate, named as a function, the way <c>GRANT ... ON FUNCTION s.ag(int)</c> names one. <c>ALL PROCEDURES</c> covers the procedures
/// and <c>ALL ROUTINES</c> all three (G-429, checked on PostgreSQL 18); a <c>REVOKE ... ON ALL ... IN SCHEMA</c> is not modeled and gives nothing.
/// </summary>
[TestClass]
public sealed class AggregateGrantExpansionTests
{
    private const string Objects = """
        CREATE SCHEMA app; CREATE SCHEMA other;
        CREATE FUNCTION app.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;
        CREATE PROCEDURE app.p() LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE AGGREGATE app.ag(integer) (SFUNC = int4pl, STYPE = integer);
        CREATE AGGREGATE app."Mixed"(integer, VARIADIC text[]) (SFUNC = array_append, STYPE = integer[]);
        CREATE AGGREGATE other.ag2(integer) (SFUNC = int4pl, STYPE = integer);
        """;

    [TestMethod]
    public void AllFunctionsInSchemaExpandsToTheSchemasAggregatesAndFunctionsAndNotItsProceduresOrOtherSchemas()
    {
        var targets = Targets("GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA app TO r;");

        CollectionAssert.AreEquivalent(new[] { "function:app.f(int4)", "function:app.ag(int4)", "function:app.Mixed(int4,text[])" }, targets);
    }

    [TestMethod]
    public void AllFunctionsInSchemaWithAllPrivilegesGivesAnAggregateExecute()
    {
        var model = Build("GRANT ALL ON ALL FUNCTIONS IN SCHEMA app TO r;");

        var atoms = model.Grants.Values.SelectMany(grant => GrantExpansion.Expand(grant, model)).ToArray();

        Assert.IsTrue(atoms.Any(static atom => atom.Target == "function:app.ag(int4)" && atom.Grantee == "r" && atom.Privilege == "EXECUTE"), string.Join(", ", atoms));
    }

    [TestMethod]
    public void AGrantOnOneAggregateByNameIsTheSameAtomAsTheOneAllFunctionsGives()
    {
        var byName = Targets("GRANT EXECUTE ON FUNCTION app.ag(integer) TO r;");

        CollectionAssert.AreEqual(new[] { "function:app.ag(int4)" }, byName);
    }

    [TestMethod]
    public void AllProceduresInSchemaExpandsToTheSchemasProceduresOnly()
    {
        CollectionAssert.AreEquivalent(new[] { "procedure:app.p()" }, Targets("GRANT EXECUTE ON ALL PROCEDURES IN SCHEMA app TO r;"));
    }

    [TestMethod]
    public void AllRoutinesInSchemaExpandsToTheSchemasFunctionsAggregatesAndProcedures()
    {
        var targets = Targets("GRANT EXECUTE ON ALL ROUTINES IN SCHEMA app TO r;");

        CollectionAssert.AreEquivalent(new[] { "function:app.f(int4)", "function:app.ag(int4)", "function:app.Mixed(int4,text[])", "procedure:app.p()" }, targets);
    }

    [TestMethod]
    [DataRow("REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA app FROM r;")]
    [DataRow("REVOKE EXECUTE ON ALL ROUTINES IN SCHEMA app FROM PUBLIC;")]
    [DataRow("REVOKE EXECUTE ON ALL PROCEDURES IN SCHEMA app FROM PUBLIC;")]
    public void ARevokeOnAllInSchemaIsNotModeledAndGivesNothing(string sql)
    {
        var model = Build(sql);

        Assert.IsEmpty(model.Grants);
        StringAssert.Contains(model.Diagnostics.Single(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning).Message, "not modeled");
    }

    [TestMethod]
    public void ADefaultPrivilegeRuleOnFunctionsOrRoutinesIsToleratedOnAnAggregate()
    {
        // PostgreSQL's ALTER DEFAULT PRIVILEGES ... ON FUNCTIONS covers aggregates created afterwards; the tolerance is by the target's kind, which an aggregate shares.
        foreach (var kind in new[] { "FUNCTIONS", "ROUTINES" })
        {
            var model = Build($"ALTER DEFAULT PRIVILEGES IN SCHEMA app GRANT EXECUTE ON {kind} TO r;");

            Assert.IsTrue(GrantExpansion.DefaultPrivilegeTolerance(model)(new GrantAtom("function:app.ag(int4)", "r", "EXECUTE", false)), kind);
        }
    }

    [TestMethod]
    [DataRow("app.ag(integer)", "app.ag(int4)")]
    [DataRow("app.\"Mixed\"(integer, text[])", "app.Mixed(int4,text[])")]
    public void ARevokeFromPublicOnAnAggregateIsOneRevokedDefaultKeyedAsTheAggregateIs(string target, string key)
    {
        // G-400: the live loader writes REVOKE ALL ON FUNCTION name(argument types) FROM PUBLIC for an aggregate; it is keyed as the aggregate's own name is, so the diff pairs them.
        var model = Build($"REVOKE ALL ON FUNCTION {target} FROM PUBLIC;");

        var revoke = model.Grants.Values.Single();
        Assert.IsTrue(revoke.RevokesDefault);
        Assert.AreEqual($"function:{key}", revoke.ObjectKey);
        Assert.AreEqual(key.Substring(key.IndexOf('.') + 1), revoke.ObjectName);
        Assert.IsTrue(model.Aggregates.Values.Any(aggregate => GrantExpansion.RoutineObjectName(aggregate) == revoke.ObjectName), "The revoke names a declared aggregate.");
    }

    [TestMethod]
    public void AnOrderedSetAggregateIsNamedByItsDirectAndAggregatedArgumentTypes()
    {
        // PostgreSQL names an ordered-set aggregate in a GRANT or REVOKE by the argument types of pg_proc.proargtypes (direct arguments, then aggregated ones), which is how
        // the live loader writes it (oidvectortypes).
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(
            "CREATE SCHEMA app; CREATE AGGREGATE app.pct(double precision ORDER BY double precision) (SFUNC = ordered_set_transition, STYPE = internal, FINALFUNC = percentile_disc_final); "
            + "REVOKE ALL ON FUNCTION app.pct(double precision, double precision) FROM PUBLIC;")]);

        var revoke = model.Grants.Values.Single();
        Assert.IsTrue(model.Aggregates.Values.Any(aggregate => GrantExpansion.RoutineObjectName(aggregate) == revoke.ObjectName), $"{revoke.ObjectName} against {string.Join(", ", model.Aggregates.Values.Select(GrantExpansion.RoutineObjectName))}");
    }

    private static string[] Targets(string sql)
    {
        var model = Build(sql);
        return model.Grants.Values.SelectMany(grant => GrantExpansion.Expand(grant, model)).Select(static atom => atom.Target).Distinct().ToArray();
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Objects + sql)]);
}
