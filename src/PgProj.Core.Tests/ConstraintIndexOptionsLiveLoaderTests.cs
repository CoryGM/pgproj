namespace PgProj.Core.Tests;

/// <summary>
/// G-195: <c>pg_get_constraintdef</c> does not print a primary key's or unique constraint's <c>WITH (...)</c>, so the live loader adds its index's options where
/// the grammar puts them: after the columns and any <c>INCLUDE</c>, before <c>USING INDEX TABLESPACE</c> and the deferrability.
/// </summary>
[TestClass]
public sealed class ConstraintIndexOptionsLiveLoaderTests
{
    [TestMethod]
    [DataRow("PRIMARY KEY (id)", "fillfactor=80", "PRIMARY KEY (id) WITH (fillfactor=80)")]
    [DataRow("UNIQUE NULLS NOT DISTINCT (a) INCLUDE (b)", "fillfactor=60, deduplicate_items=off", "UNIQUE NULLS NOT DISTINCT (a) INCLUDE (b) WITH (fillfactor=60, deduplicate_items=off)")]
    [DataRow("UNIQUE (a) DEFERRABLE INITIALLY DEFERRED", "fillfactor=60", "UNIQUE (a) WITH (fillfactor=60) DEFERRABLE INITIALLY DEFERRED")]
    [DataRow("PRIMARY KEY (id) USING INDEX TABLESPACE fast DEFERRABLE", "fillfactor=90", "PRIMARY KEY (id) WITH (fillfactor=90) USING INDEX TABLESPACE fast DEFERRABLE")]
    public void TheOptionsGoWhereTheGrammarPutsThem(string definition, string options, string expected)
    {
        Assert.AreEqual(expected, LiveDatabaseModelLoader.WithIndexOptions(definition, options));
    }

    [TestMethod]
    [DataRow("UNIQUE (\"a DEFERRABLE\")", "fillfactor=70", "UNIQUE (\"a DEFERRABLE\") WITH (fillfactor=70)")]
    [DataRow("UNIQUE (\"x INITIALLY y\", \"b NOT DEFERRABLE\") DEFERRABLE", "fillfactor=70", "UNIQUE (\"x INITIALLY y\", \"b NOT DEFERRABLE\") WITH (fillfactor=70) DEFERRABLE")]
    [DataRow("PRIMARY KEY (\"k USING INDEX TABLESPACE \") USING INDEX TABLESPACE \"t DEFERRABLE\"", "fillfactor=70", "PRIMARY KEY (\"k USING INDEX TABLESPACE \") WITH (fillfactor=70) USING INDEX TABLESPACE \"t DEFERRABLE\"")]
    public void AKeywordInsideAQuotedNameIsNotWhereTheOptionsGo(string definition, string options, string expected)
    {
        // G-380: the place was found with IndexOf on the text, so the options went inside a quoted column name.
        Assert.AreEqual(expected, LiveDatabaseModelLoader.WithIndexOptions(definition, options));
    }

    [TestMethod]
    public void ADefinitionWithoutOptionsIsUnchanged()
    {
        Assert.AreEqual("PRIMARY KEY (id)", LiveDatabaseModelLoader.WithIndexOptions("PRIMARY KEY (id)", null));
        Assert.AreEqual("PRIMARY KEY (id)", LiveDatabaseModelLoader.WithIndexOptions("PRIMARY KEY (id)", string.Empty));
    }
}
