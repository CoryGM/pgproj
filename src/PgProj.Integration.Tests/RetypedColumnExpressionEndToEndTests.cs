using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-442 against a real server: PostgreSQL carries a <c>CHECK</c>, a predicate, or an expression key over a change of type with casts to the old type, which
/// <c>diff</c> then reported, or refuses the change when its expression does not fit the new type. Each is dropped first and created again from the project.
/// </summary>
[TestClass]
public sealed class RetypedColumnExpressionEndToEndTests
{
    private const string Schema = """
        CREATE TABLE public.t (id int, v TYPE, CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CHECK (v < id + 100),
            CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (v > 2));
        CREATE INDEX t_where ON public.t (id) WHERE v > 0;
        CREATE INDEX t_expr ON public.t ((v + 1));
        CREATE INDEX t_plain ON public.t (v);
        CREATE STATISTICS public.t_st ON (v * 2) FROM public.t;
        CREATE TABLE public.k (CONSTRAINT t_ck CHECK (v >= 0 AND v IN (1, 2, 3)), CONSTRAINT k_ck CHECK (v > 0)) INHERITS (public.t);
        CREATE TABLE public.p (id int NOT NULL, v TYPE, CONSTRAINT p_ck CHECK (v >= 0)) PARTITION BY LIST (id);
        CREATE INDEX p_where ON public.p (id) WHERE v > 0;
        CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);
        CREATE INDEX c_own ON public.c (id, v) WHERE v > 5;
        """;

    [TestMethod]
    [DataRow("numeric(12,2)", "bigint")]
    [DataRow("int", "bigint")]
    [DataRow("bigint", "numeric")]
    public Task WhatHasAnExpressionOnTheColumnConverges(string oldType, string newType)
        => PublishOverAsync(Schema.Replace("TYPE", oldType, StringComparison.Ordinal), Schema.Replace("TYPE", newType, StringComparison.Ordinal),
            "INSERT INTO public.t VALUES (1, 2); INSERT INTO public.k VALUES (2, 3); INSERT INTO public.p VALUES (1, 2);");

    [TestMethod]
    public Task ACheckThatDoesNotFitTheNewTypeIsReplaced()
        => PublishOverAsync(
            "CREATE TABLE public.t (d date, CONSTRAINT d_ck CHECK (d > DATE '2020-01-01'), v varchar(10), CONSTRAINT v_ck CHECK (v LIKE '1%'));",
            "CREATE TABLE public.t (d timestamp, CONSTRAINT d_ck CHECK (d > '2020-01-01'), v int, CONSTRAINT v_ck CHECK (v > 0));",
            "INSERT INTO public.t VALUES ('2021-01-01', '12');");

    private static async Task PublishOverAsync(string before, string after, string rows)
    {
        var database = await CreateDatabaseAsync("g442");
        var directory = CreateProjectDirectory("g442");
        try
        {
            var (projectFile, connection) = (ProjectFile(directory), ConnectionStringFor(database));
            WriteSchema(directory, before);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreEqual(0, first.ExitCode, "the first publish failed.\n" + first.Output);
            await ExecuteAsync(connection, rows);

            WriteSchema(directory, after);
            var second = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive");
            Assert.AreEqual(0, second.ExitCode, "the second publish failed.\n" + second.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
        }
        finally
        {
            await DropDatabaseAsync(database);
            TryDeleteDirectory(directory);
        }
    }
}
