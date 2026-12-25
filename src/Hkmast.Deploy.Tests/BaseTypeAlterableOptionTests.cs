// G-460 (package P7)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-267: each base type option <c>ALTER TYPE ... SET</c> changes in place is changed in place, with the function as the project writes it, rather than by dropping
/// and creating the type.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BaseTypeAlterableOptionTests
{
    private const string Functions = """
        CREATE FUNCTION public.xint4in(cstring) RETURNS public.xint4 LANGUAGE internal IMMUTABLE STRICT AS $$int4in$$;
        CREATE FUNCTION public.xint4out(public.xint4) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$int4out$$;
        CREATE FUNCTION public.xint4send(public.xint4) RETURNS bytea LANGUAGE internal IMMUTABLE STRICT AS $$int4send$$;
        CREATE FUNCTION public.xint4typmodin(cstring[]) RETURNS integer LANGUAGE internal IMMUTABLE STRICT AS $$numerictypmodin$$;
        CREATE FUNCTION public.xint4typmodout(integer) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$numerictypmodout$$;
        CREATE FUNCTION public.xint4analyze(internal) RETURNS boolean LANGUAGE internal STRICT AS $$std_typanalyze$$;
        CREATE FUNCTION public.xint4subscript(internal) RETURNS internal LANGUAGE internal IMMUTABLE STRICT AS $$raw_array_subscript_handler$$;

        """;

    private const string Type = "CREATE TYPE public.xint4 (INTERNALLENGTH = 4, INPUT = public.xint4in, OUTPUT = public.xint4out, ALIGNMENT = int4, PASSEDBYVALUE);\n";

    [TestMethod]
    [DataRow("SEND = xint4send")]
    [DataRow("TYPMOD_IN = xint4typmodin")]
    [DataRow("TYPMOD_OUT = xint4typmodout")]
    [DataRow("ANALYZE = xint4analyze")]
    [DataRow("SUBSCRIPT = xint4subscript")]
    public void AnOptionAlterTypeSetsIsChangedInPlace(string option)
    {
        var oldModel = Build(Functions + Type);
        var newModel = Build(Functions + Type.Replace("PASSEDBYVALUE)", "PASSEDBYVALUE, " + option + ")", StringComparison.Ordinal));
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

        var statements = batch.Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Trim())
            .ToArray();
        CollectionAssert.AreEqual(new[] { $"ALTER TYPE \"public\".\"xint4\" SET ({option});" }, statements);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
