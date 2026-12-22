// G-459 (package P6)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// An enum's labels changed in place (G-183, G-191): a rename of its first label, and a rename whose old label the database does not have, which does nothing.
/// </summary>
[TestClass]
public sealed class EnumLabelAdditionsDeployTests
{
    [TestMethod]
    public void TheFirstLabelIsRenamedInPlace()
    {
        var script = Script("CREATE TYPE public.mood AS ENUM ('a', 'b');", "-- @renamed-label: a -> z\nCREATE TYPE public.mood AS ENUM ('z', 'b');");

        Assert.AreEqual("ALTER TYPE \"public\".\"mood\" RENAME VALUE 'a' TO 'z';", script.Trim());
    }

    [TestMethod]
    public void ARenameOfALabelTheDatabaseDoesNotHaveDoesNothing()
    {
        var script = Script("CREATE TYPE public.mood AS ENUM ('a', 'b');", "-- @renamed-label: gone -> c\nCREATE TYPE public.mood AS ENUM ('a', 'b', 'c');");

        Assert.AreEqual("ALTER TYPE \"public\".\"mood\" ADD VALUE 'c';", script.Trim());
    }

    private static string Script(string oldSql, string newSql)
    {
        var oldModel = Build(oldSql);
        var newModel = Build(newSql);
        var generator = new ScriptGenerator();
        return generator.GenerateSqlScript(generator.Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
