// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: <c>SemanticPlaces</c> finds where an object was written from its key alone, in every collection of the model (a dependency cycle names its
/// objects so), and where a missing type is named: a column's type, the first column of a table that names it (by its written type too, qualified or
/// not, an array or not), else the object.
/// </summary>
[TestClass]
public sealed class SemanticPlacesTests
{
    private const string File = "/project/sql/places.sql";

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }]);

    [TestMethod]
    public void AnObjectOfEveryKindIsFoundByItsKey()
    {
        var model = Build("""
            CREATE TABLE public.t (id int PRIMARY KEY, b int);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            CREATE FUNCTION public.f(a int, b int) RETURNS int LANGUAGE sql AS $$ SELECT a + b $$;
            CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE FUNCTION public.ef() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$;
            CREATE PROCEDURE public.p() LANGUAGE sql AS $$ SELECT 1 $$;
            CREATE TYPE public.mood AS ENUM ('a', 'b');
            CREATE SEQUENCE public.s;
            CREATE INDEX t_b ON public.t (b);
            CREATE TRIGGER trg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf();
            CREATE POLICY pol ON public.t USING (id > 0);
            CREATE RULE r AS ON UPDATE TO public.t DO ALSO NOTHING;
            CREATE AGGREGATE public.agg(int) (SFUNC = int4pl, STYPE = int);
            CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.f);
            CREATE CAST (public.mood AS text) WITH INOUT;
            CREATE EVENT TRIGGER et ON ddl_command_start EXECUTE FUNCTION public.ef();
            CREATE COLLATION public.c1 (provider = icu, locale = 'und');
            CREATE STATISTICS public.st ON id, b FROM public.t;
            CREATE TEXT SEARCH DICTIONARY public.d1 (TEMPLATE = simple);
            CREATE TEXT SEARCH CONFIGURATION public.c2 (PARSER = default);
            CREATE PUBLICATION pub FOR TABLE public.t;
            """);

        var expected = new (string Key, int Line)[]
        {
            ("public.t", 1), ("public.v", 2), ("public.f(int4,int4)", 3), ("public.p()", 6), ("public.mood", 7), ("public.s", 8), ("public.t_b", 9),
            ("public.t.t_pkey", 1), ("trigger:public.t.trg", 10), ("policy:public.t.pol", 11), ("rule:public.t.r", 12), ("public.agg(int4)", 13),
            ("public.===(int4,int4)", 14), ("cast:(mood AS text)", 15), ("event trigger:et", 16), ("collation:public.c1", 17), ("statistics:public.st", 18),
            ("tsdictionary:public.d1", 19), ("tsconfiguration:public.c2", 20), ("publication:pub", 21),
        };
        foreach (var (key, line) in expected)
        {
            var place = SemanticPlaces.Find(model, key);
            Assert.AreEqual(File, place?.FilePath, key);
            Assert.AreEqual(line, place?.Line, key);
        }

        // The constraint's place is its own, not its table's statement.
        Assert.AreEqual(model.Constraints["public.t.t_pkey"].Location, SemanticPlaces.Find(model, "public.t.t_pkey"));
        Assert.IsNull(SemanticPlaces.Find(model, "public.nothing"));
    }

    [TestMethod]
    public void ABlankKeyHasNoPlace()
    {
        var model = Build("CREATE TABLE public.t (id int);");

        Assert.IsNull(SemanticPlaces.Find(model, null!));
        Assert.IsNull(SemanticPlaces.Find(model, " "));
        Assert.ThrowsExactly<ArgumentNullException>(static () => SemanticPlaces.Find(null!, "public.t"));
    }

    [TestMethod]
    public void AMissingTypeOfATypedTableIsPlacedAtTheTable()
    {
        var model = Build("CREATE TABLE app.t OF app.missing_type;");

        var place = model.Diagnostics.Single(static diagnostic => diagnostic.Message == "Table 'app.t' references missing type 'app.missing_type'.").Location;
        Assert.AreEqual(model.Tables["app.t"].Location, place);
        Assert.IsNotNull(place);
    }

    [TestMethod]
    public void NoOwnerHasNoPlaceAndAColumnIsPlacedAtItsType()
    {
        var table = Build("CREATE TABLE app.t (\n  id int,\n  kind app.thing\n);").Tables["app.t"];

        Assert.IsNull(SemanticPlaces.OfType(null, "app.thing"));
        Assert.AreEqual(table.Columns[1].TypeLocation, SemanticPlaces.OfType(table.Columns[1], "app.thing"));
        Assert.AreEqual(3, table.Columns[1].TypeLocation?.Line);
    }

    // The table cases below give the columns no references of their own where the case is about the written type, so that only the written type can find
    // the column.

    [TestMethod]
    public void ATableIsPlacedAtTheFirstColumnThatReferencesTheType()
    {
        var table = Build("CREATE TABLE app.t (\n  id int,\n  a app.other,\n  b app.thing,\n  c app.thing\n);").Tables["app.t"];

        Assert.AreEqual(4, SemanticPlaces.OfType(table, "app.thing")?.Line);
    }

    [TestMethod]
    [DataRow("app.thing", "app.thing", DisplayName = "as written")]
    [DataRow("app.thing[]", "app.thing", DisplayName = "an array")]
    [DataRow("app.thing [] []", "app.thing", DisplayName = "an array of two dimensions, spaced")]
    [DataRow("thing", "app.thing", DisplayName = "without its schema")]
    public void ATableIsPlacedAtTheColumnWhoseWrittenTypeNamesTheType(string written, string reference)
    {
        var table = Build("CREATE TABLE app.t (\n  id int,\n  a int,\n  b int\n);").Tables["app.t"];
        var columns = table.Columns.Select(static column => column with { ReferencedTypes = [] }).ToArray();
        columns[2] = columns[2] with { RawType = written };

        Assert.AreEqual(4, SemanticPlaces.OfType(table with { Columns = columns }, reference)?.Line);

        // The same through the column's data type.
        columns[2] = columns[2] with { RawType = "int", DataType = written };
        Assert.AreEqual(4, SemanticPlaces.OfType(table with { Columns = columns }, reference)?.Line);
    }

    [TestMethod]
    public void AColumnWithAnotherOrNoWrittenTypeIsPassedOver()
    {
        var table = Build("CREATE TABLE app.t (\n  id int,\n  a int,\n  b int\n);").Tables["app.t"];
        var columns = table.Columns.Select(static column => column with { ReferencedTypes = [] }).ToArray();
        columns[0] = columns[0] with { RawType = null, DataType = null };
        columns[1] = columns[1] with { RawType = " ", DataType = "other.thing" };
        columns[2] = columns[2] with { RawType = "app.thing" };

        Assert.AreEqual(4, SemanticPlaces.OfType(table with { Columns = columns }, "app.thing")?.Line);
    }

    [TestMethod]
    public void AColumnWithNoPlaceIsPassedOverAndWithNoneTheTableIsThePlace()
    {
        var table = Build("CREATE TABLE app.t (\n  id int,\n  a app.thing,\n  b app.thing\n);").Tables["app.t"];
        var columns = table.Columns.ToArray();
        columns[1] = columns[1] with { TypeLocation = null };

        Assert.AreEqual(4, SemanticPlaces.OfType(table with { Columns = columns }, "app.thing")?.Line);

        columns[2] = columns[2] with { TypeLocation = null };
        Assert.AreEqual(table.Location, SemanticPlaces.OfType(table with { Columns = columns }, "app.thing"));
        Assert.IsNotNull(table.Location);
    }
}
