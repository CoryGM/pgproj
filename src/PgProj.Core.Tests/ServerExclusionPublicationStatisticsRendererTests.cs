using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core.Tests;

/// <summary>
/// G-366: the parts of <see cref="ServerExclusionConstraintRenderer"/>, <see cref="ServerPublicationFilterRenderer"/> and <see cref="ServerStatisticsExpressionRenderer"/>
/// that need no server: the guards that keep anything but the one constraint, row filter, or element list out of the statements they make, the SQL they make
/// from the project's definition, and reading the server's answer. The server round trip is covered by
/// <c>PgProj.Integration.Tests/ServerRenderedExpressionEndToEndTests</c>.
/// </summary>
[TestClass]
public sealed class ServerExclusionPublicationStatisticsRendererTests
{
    private const string Table = "CREATE SCHEMA app; CREATE TABLE app.t (id int, n text, \"Code\" char(3), r int4range);";

    [TestMethod]
    [DataRow("EXCLUDE USING gist (r WITH &&)")]
    [DataRow("EXCLUDE USING btree (id WITH =, (lower(n)) COLLATE \"C\" text_pattern_ops DESC WITH =) WHERE (id > 0)")]
    public void AnExclusionConstraintIsAccepted(string constraint)
        => Assert.IsTrue(new ServerExclusionConstraintRenderer(new PgQueryParser()).IsExclusionConstraint(constraint));

    [TestMethod]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (id > 0); DROP TABLE app.t")]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (id > 0)), ADD CONSTRAINT x CHECK (true")]
    [DataRow("CHECK (id > 0)")]
    [DataRow("EXCLUDE USING btree (id WITH =")]
    public void AnythingButOneExclusionConstraintIsRejected(string constraint)
        => Assert.IsFalse(new ServerExclusionConstraintRenderer(new PgQueryParser()).IsExclusionConstraint(constraint));

    [TestMethod]
    public void TheExclusionConstraintIsWrittenWithEachElementAsTheKeyItIs()
    {
        var model = Build(Table + " ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (\"Code\" WITH =, (lower(n)) COLLATE \"C\" text_pattern_ops DESC NULLS LAST WITH <>) WHERE (id > 0);");

        Assert.AreEqual(
            "EXCLUDE USING btree (\"Code\" WITH =, (lower(n)) COLLATE \"C\" \"text_pattern_ops\" DESC NULLS LAST WITH <>) WHERE (id > 0)",
            ServerExclusionConstraintRenderer.ConstraintSql(model.Constraints.Values.Single()));
    }

    [TestMethod]
    public void TheServersAnswerIsReadAsAPredicateAndKeys()
    {
        var rendering = ServerExclusionConstraintRenderer.Rendering.Read("""{"where" : "(id > 0)", "keys" : ["id", "lower((code)::text)"]}""");
        Assert.IsNotNull(rendering);
        Assert.AreEqual("(id > 0)", rendering.Where);
        CollectionAssert.AreEqual(new[] { "id", "lower((code)::text)" }, rendering.Keys.ToArray());

        var noWhere = ServerExclusionConstraintRenderer.Rendering.Read("""{"where" : null, "keys" : ["id"]}""");
        Assert.IsNotNull(noWhere);
        Assert.IsNull(noWhere.Where);
    }

    [TestMethod]
    [DataRow("flag = 'Y'")]
    [DataRow("a = ANY (ARRAY[1, 2]) AND name SIMILAR TO 'a%'")]
    public void ARowFilterIsAccepted(string filter)
        => Assert.IsTrue(new ServerPublicationFilterRenderer(new PgQueryParser()).IsRowFilter(filter));

    [TestMethod]
    [DataRow("true); DROP TABLE app.t; SELECT (1")]
    [DataRow("true), app.other WHERE (true")]
    [DataRow("a >")]
    public void AnythingButOneRowFilterIsRejected(string filter)
        => Assert.IsFalse(new ServerPublicationFilterRenderer(new PgQueryParser()).IsRowFilter(filter));

    [TestMethod]
    public void TheStatisticsElementsAreWrittenWithColumnsQuotedAndExpressionsAsWritten()
    {
        var model = Build(Table + " CREATE STATISTICS app.s ON \"Code\", (lower(n)), (id * -1) FROM app.t;");
        var sql = ServerStatisticsExpressionRenderer.ElementsSql(model.Statistics.Values.Single());

        Assert.AreEqual("\"Code\", (lower(n)), (id * -1)", sql);
        Assert.IsTrue(new ServerStatisticsExpressionRenderer(new PgQueryParser()).IsStatisticsElementList(sql));
    }

    [TestMethod]
    [DataRow("(lower(n)) FROM app.t; DROP TABLE app.t; CREATE STATISTICS x ON (id)")]
    [DataRow("(lower(n)) FROM app.t, app.u; CREATE STATISTICS x ON (id)")]
    [DataRow("(lower(n)")]
    public void AnythingButOneElementListIsRejected(string elements)
        => Assert.IsFalse(new ServerStatisticsExpressionRenderer(new PgQueryParser()).IsStatisticsElementList(elements));

    private static DatabaseModel Build(string sql) => new SemanticBuilder().Build([new PgQueryParser().Parse(sql)]);
}
