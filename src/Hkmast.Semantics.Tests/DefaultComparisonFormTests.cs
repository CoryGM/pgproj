// G-460 (package P2)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: the comparison form of a <c>DEFAULT</c> (<see cref="DefaultExpressionCanonicalizer"/>), which decides whether <c>diff</c> sees a changed default when it
/// has no server rendering to compare. Found by mutation testing: each fold (a cast of the column's own type, a search-path schema, a sign, comments, spacing) is
/// shown to fold what it should and nothing else, and text a fold does not recognize is kept as it is rather than lost or thrown on.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DefaultComparisonFormTests
{
    /// <summary>A literal cast to the column's own type is the literal; a numeric one is the number, as PostgreSQL's <c>'-1'::integer</c> is written <c>-1</c>.</summary>
    [TestMethod]
    [DataRow("smallint default '-1'::smallint", "-1")]
    [DataRow("smallint default '-1'::int2", "-1")]
    [DataRow("real default '1.5'::real", "1.5")]
    [DataRow("double precision default '1.5'::double precision", "1.5")]
    [DataRow("numeric default '1.5'::numeric", "1.5")]
    [DataRow("numeric(10,2) default '1.5'::numeric(10,2)", "1.5")]
    [DataRow("integer default '1'::pg_catalog.int4", "1")]
    [DataRow("char(1) default 'a'::char", "'a'")]
    [DataRow("char(1) default 'a'::bpchar", "'a'")]
    [DataRow("text default 'a'::\"text\"", "'a'")]
    [DataRow("text default 'a'::pg_catalog.\"text\"", "'a'")]
    public void ALiteralCastToTheColumnsOwnTypeComparesAsTheLiteral(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>A cast to another type, an array type, or a qualified name is part of the default, and so is anything after the cast.</summary>
    [TestMethod]
    [DataRow("integer[] default '{1}'::integer", "'{1}'::integer")]
    [DataRow("integer[] default '{1}'::integer[]", "'{1}'")]
    [DataRow("integer default '1'::int4 + 1", "'1'::int4 + 1")]
    [DataRow("text default 'a'::text.y", "'a'::text.y")]
    [DataRow("text default 'a'::text[]", "'a'::text[]")]
    [DataRow("numeric default '1e5'::numeric", "'1e5'")]
    [DataRow("integer default E'1'::int4", "E'1'")]
    public void ACastThatIsNotTheColumnsOwnPlainTypeIsKept(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>An enum in <c>public</c> is printed without its schema, so <c>'a'::public.mood</c> on a <c>public.mood</c> column is <c>'a'</c>.</summary>
    [TestMethod]
    public void ACastToTheColumnsOwnTypeInPublicComparesAsTheLiteral()
    {
        var model = Build("create type public.mood as enum ('a', 'b'); create table public.t (c public.mood default 'a'::public.mood);");

        Assert.AreEqual("'a'", model.Tables["public.t"].Columns.Single().GetComparableDefaultExpression());
    }

    /// <summary>
    /// <c>public</c> and <c>pg_catalog</c> are on the search path, so PostgreSQL prints a name in them unqualified; a schema of that name in the middle of a longer
    /// name, a composite field, and a sequence name in a call that is not a sequence function are left alone.
    /// </summary>
    [TestMethod]
    [DataRow("text default \"pg_catalog\".now()", "now()")]
    [DataRow("text default x.public.f()", "x.public.f()")]
    [DataRow("text default currval('public.s')", "currval('s')")]
    [DataRow("text default setval('public.s', 1)", "setval('s', 1)")]
    [DataRow("text default lower('public.s')", "lower('public.s')")]
    public void OnlyASearchPathSchemaInFrontOfANameIsDropped(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>A <c>NULL</c> constant is no default; <c>NULL</c> inside a longer expression is.</summary>
    [TestMethod]
    public void ANullCastFollowedByMoreIsADefault()
    {
        Assert.AreEqual("null::text || 'a'", Comparable("text default null::text || 'a'"));
    }

    /// <summary>A minus before a number is its sign only where an operand starts: after an operator, an opening bracket, or a comma.</summary>
    [TestMethod]
    [DataRow("integer default 1 - 1", "1 - 1")]
    [DataRow("integer default 2 * - 1", "2 * -1")]
    [DataRow("integer default abs(- 1)", "abs(-1)")]
    [DataRow("integer default greatest(1, - 1)", "greatest(1, -1)")]
    [DataRow("integer default a[- 1]", "a[-1]")]
    public void AMinusIsASignOnlyWhereAnOperandStarts(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>Redundant outer parentheses are dropped, counting square brackets as nesting.</summary>
    [TestMethod]
    [DataRow("integer default (a[1])", "a[1]")]
    [DataRow("integer default (c).f", "(c).f")]
    public void OuterParenthesesAreDroppedOnlyWhenTheyEncloseTheWholeDefault(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>Spacing is one space between tokens, none inside brackets, before a comma, a dot, or a cast, or between a name and its call or subscript.</summary>
    [TestMethod]
    [DataRow("text default f( a , b )", "f(a, b)")]
    [DataRow("text default a [ 1 ] [ 2 ]", "a[1][2]")]
    [DataRow("text default s . f ( x )", "s.f(x)")]
    [DataRow("text default 'a' :: int8", "'a'::int8")]
    [DataRow("text default x :: text", "x::text")]
    [DataRow("text default \"F\" (x)", "\"F\"(x)")]
    [DataRow("text default x * (1)", "x * (1)")]
    [DataRow("text default a  +  b", "a + b")]
    [DataRow("text default (x)::text", "(x)::text")]
    [DataRow("text default a || b", "a || b")]
    [DataRow("text default x + 1", "x + 1")]
    [DataRow("numeric default 1 + .5", "1 + .5")]
    [DataRow("text default a*b", "a * b")]
    [DataRow("text default a / b", "a / b")]
    public void TokensAreSpacedOneWay(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>A comment inside a default is not part of it; text that only looks like one, in a literal, is.</summary>
    [TestMethod]
    [DataRow("text default 'a' || -- c\n'b'", "'a' || 'b'")]
    [DataRow("text default 'a' || /* c */ 'b'", "'a' || 'b'")]
    [DataRow("text default 'a' || /* x /* y */ z */ 'b'", "'a' || 'b'")]
    [DataRow("text default 'a' || /* a/b*c */ 'b'", "'a' || 'b'")]
    [DataRow("text default 'a' ||/* c */ 'b'", "'a' || 'b'")]
    [DataRow("integer default 1 +-- c\n 1", "1 + 1")]
    [DataRow("integer default 1 +/* c */ 1", "1 + 1")]
    public void CommentsAreNotPartOfTheComparisonForm(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>
    /// String literals and quoted names are read with PostgreSQL's quoting rules (a doubled quote, a backslash only in an <c>E</c> string, a dollar tag) and kept
    /// exactly, so the spacing around them is folded and what is inside them never is.
    /// </summary>
    [TestMethod]
    [DataRow("text default 'it''s'", "'it''s'")]
    [DataRow("text default 'a\\'  ||  'b'", "'a\\' || 'b'")]
    [DataRow("text default \"a\\\"  ||  'b'", "\"a\\\" || 'b'")]
    [DataRow("text default E'a\\'b'  ||  'c'", "E'a\\'b' || 'c'")]
    [DataRow("text default e'a\\'b'  ||  'c'", "e'a\\'b' || 'c'")]
    [DataRow("text default 'x' || E'a\\'b'", "'x' || E'a\\'b'")]
    [DataRow("text default N'a\\'  ||  'b'", "N'a\\' || 'b'")]
    [DataRow("text default $$a$$", "$$a$$")]
    [DataRow("text default $$a$$  ||  'b'", "$$a$$ || 'b'")]
    [DataRow("text default $t$a$t$", "$t$a$t$")]
    [DataRow("text default a||$$x$$", "a || $$x$$")]
    [DataRow("text default X$y  ||  'b'", "x$y || 'b'")]
    public void LiteralsAndQuotedNamesAreKeptExactly(string column, string expected)
    {
        Assert.AreEqual(expected, Comparable(column), column);
    }

    /// <summary>
    /// The text the canonicalizer is given is SQL a parser or the server produced, but it reads anything without throwing: unbalanced or unterminated text, an
    /// operator at the end, or a comment and nothing else is kept token by token, so it can only compare equal to the same text.
    /// </summary>
    [TestMethod]
    [DataRow("/* only a comment */", "text", "")]
    [DataRow("public.", "text", "public.")]
    [DataRow("x.", "text", "x.")]
    [DataRow("((a)", "text", "((a)")]
    [DataRow("a -", "text", "a -")]
    [DataRow("a ||", "text", "a ||")]
    [DataRow("a +-", "integer", "a +-")]
    [DataRow("a +- 1", "integer", "a +- 1")]
    [DataRow("a +/", "integer", "a +/")]
    [DataRow("a +/ 1", "integer", "a +/ 1")]
    [DataRow("a ||- b", "text", "a ||- b")]
    [DataRow("a ||* b", "text", "a ||* b")]
    [DataRow("x:", "text", "x :")]
    [DataRow("'a'::", "text", "'a'::")]
    [DataRow("null::", "text", "null::")]
    [DataRow("'a'::x.", "text", "'a'::x.")]
    [DataRow("'1'::numeric(10", "numeric", "'1'::numeric(10")]
    [DataRow("nextval(", "bigint", "nextval(")]
    [DataRow("nextval('public.s", "bigint", "nextval('public.s")]
    [DataRow("'abc", "text", "'abc")]
    [DataRow("E'a\\", "text", "E'a\\")]
    [DataRow("a -- c", "text", "a")]
    [DataRow("a /* c", "text", "a")]
    [DataRow("a /* c /", "text", "a")]
    [DataRow("a /* c *", "text", "a")]
    [DataRow("$abc", "text", "$ abc")]
    [DataRow("$abc + 1", "text", "$ abc + 1")]
    [DataRow("$1$x$1$", "text", "$ 1 $x$1$")]
    [DataRow("$$abc", "text", "$$abc")]
    [DataRow("()", "text", "()")]
    [DataRow("'a'::text[", "text", "'a'::text[")]
    [DataRow("a /", "text", "a /")]
    [DataRow("a[1] + 1", "text", "a[1] + 1")]
    [DataRow("'a'::\"my\"\"t\"", "my\"t", "'a'")]
    [DataRow("'a'::\"my\"\"t\"", "myt", "'a'::\"my\"\"t\"")]
    public void TextNoFoldRecognizesIsKeptTokenByToken(string raw, string columnType, string expected)
    {
        Assert.AreEqual(expected, DefaultExpressionCanonicalizer.Canonicalize(raw, columnType, 0), raw);
    }

    private static string? Comparable(string column)
        => Build($"create table public.t (c {column});").Tables["public.t"].Columns.Single().GetComparableDefaultExpression();

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}
