using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace PgProj.Parser.Tests;

/// <summary>G-446: two renderings that differ only in how <c>AND</c>s nest in an <c>AND</c>, or <c>OR</c>s in an <c>OR</c>, are the same; nothing else is folded.</summary>
[TestClass]
public sealed class ServerRenderingTests
{
    [TestMethod]
    [DataRow("((a > 0) AND ((b >= 1) AND (b <= 8)) AND (a < 9))", "((a > 0) AND (b >= 1) AND (b <= 8) AND (a < 9))", ServerRenderingKind.Expression)]
    [DataRow("(a OR (b OR (c OR d)))", "(a OR b OR c OR d)", ServerRenderingKind.Expression)]
    [DataRow("CASE WHEN (a AND (b AND c)) THEN 1 ELSE 2 END", "CASE WHEN (a AND b AND c) THEN 1 ELSE 2 END", ServerRenderingKind.Expression)]
    [DataRow("SELECT x FROM t WHERE a AND (b AND c);", "SELECT x FROM t WHERE a AND b AND c;", ServerRenderingKind.Statement)]
    [DataRow("RETURN (a AND (b AND c))", "RETURN (a AND b AND c)", ServerRenderingKind.RoutineBody)]
    [DataRow("BEGIN ATOMIC SELECT (a OR (b OR c)); END", "BEGIN ATOMIC SELECT (a OR b OR c); END", ServerRenderingKind.RoutineBody)]
    [DataRow("LIST (((a AND (b AND c))))", "LIST (((a AND b AND c)))", ServerRenderingKind.PartitionKey)]
    public void NestingAloneIsTheSame(string one, string other, ServerRenderingKind kind)
    {
        Assert.IsTrue(ServerRendering.Same(one, one, kind));
        Assert.IsTrue(ServerRendering.Same(one, other, kind));
        Assert.IsTrue(ServerRendering.Same(other, one, kind));
        Assert.AreEqual(one, ServerRendering.Align(one, other, kind));
    }

    [TestMethod]
    [DataRow("(a AND (b AND c))", "(a AND c AND b)", DisplayName = "the order of the operands")]
    [DataRow("(a AND (b AND c))", "(a AND b)", DisplayName = "an operand left out")]
    [DataRow("(a AND (b AND (c > 1)))", "(a AND b AND (c > 2))", DisplayName = "a constant")]
    [DataRow("(a AND b AND (c OR d OR e))", "((a AND b AND c) OR d OR e)", DisplayName = "an OR moved across an AND")]
    [DataRow("(a AND (b OR c) AND d)", "(a AND b OR c AND d)", DisplayName = "parentheses that matter")]
    [DataRow("(a AND (NOT (b AND c)))", "(a AND (NOT b) AND c)", DisplayName = "a NOT")]
    [DataRow("(x = 'a AND (b AND c)')", "(x = 'a AND b AND c')", DisplayName = "inside a string")]
    [DataRow("(a AND (b AND (c = 'X')))", "(a AND b AND (c = 'x'))", DisplayName = "the case of a string")]
    [DataRow("(a AND (b AND", "(a AND b AND", DisplayName = "text that does not parse")]
    public void AnythingElseIsDifferent(string one, string other)
    {
        Assert.IsFalse(ServerRendering.Same(one, other));
        Assert.IsFalse(ServerRendering.Same(other, one));
        Assert.AreEqual(other, ServerRendering.Align(one, other));
    }

    [TestMethod]
    public void NullIsOnlyTheSameAsNull()
    {
        Assert.IsTrue(ServerRendering.Same(null, null));
        Assert.IsFalse(ServerRendering.Same(null, "(a AND (b AND c))"));
        Assert.IsFalse(ServerRendering.Same("(a AND (b AND c))", null));
    }

    [TestMethod]
    public void AlignToAnyPrefersTheSameText()
    {
        const string nested = "(a AND (b AND c))";
        const string flat = "(a AND b AND c)";
        Assert.AreEqual(flat, ServerRendering.AlignToAny([nested, flat], flat));
        Assert.AreEqual(nested, ServerRendering.AlignToAny(["(a AND b AND d)", nested], flat));
        Assert.AreEqual(flat, ServerRendering.AlignToAny(["(a AND b AND d)"], flat));
    }
}
