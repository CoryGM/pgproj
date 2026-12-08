using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-446 against a real server, on every version: PostgreSQL keeps how <c>AND</c>s nest in an <c>AND</c> (and <c>OR</c>s in an <c>OR</c>), which never changes what the
/// condition means, so it is no difference in anything compared by PostgreSQL's renderings. A changed operand still is, and so is an <c>OR</c> moved across an <c>AND</c>.
/// </summary>
[TestClass]
public sealed class BooleanNestingEndToEndTests
{
    private const string Nested = "(a > 0 AND b BETWEEN 1 AND 8 AND a < 9 AND (a = 1 OR (b = 2 OR b = 3)))";
    private const string Flat = "(a > 0 AND b >= 1 AND b <= 8 AND a < 9 AND (a = 1 OR b = 2 OR b = 3))";
    private const string ChangedOperand = "(a > 0 AND b >= 1 AND b <= 7 AND a < 9 AND (a = 1 OR b = 2 OR b = 3))";
    private const string MovedOr = "(a > 0 AND b >= 1 AND b <= 8 AND (a < 9 AND a = 1 OR b = 2 OR b = 3))";

    /// <summary>Each object whose definition holds the condition is named <c>n_...</c>.</summary>
    private static string Schema(string condition)
    {
        // A domain's CHECK and a parameter's or column's DEFAULT have no columns to name.
        var ofValue = condition.Replace("a ", "VALUE ", StringComparison.Ordinal).Replace("b ", "VALUE ", StringComparison.Ordinal);
        var ofConstants = condition.Replace("a ", "length(current_user) ", StringComparison.Ordinal).Replace("b ", "length(current_user) ", StringComparison.Ordinal);
        var ofRows = condition.Replace("a ", "NEW.a ", StringComparison.Ordinal).Replace("b ", "NEW.b ", StringComparison.Ordinal);
        return $"""
            CREATE DOMAIN public.n_domain AS integer CONSTRAINT n_domain_c CHECK {ofValue};
            CREATE TABLE public.t (a integer NOT NULL, b integer NOT NULL, CONSTRAINT n_check CHECK {condition}, CONSTRAINT n_excl EXCLUDE USING btree (a WITH =) WHERE {condition}, CONSTRAINT n_exclkey EXCLUDE USING btree (({condition}) WITH =));
            CREATE TABLE public.c (a integer NOT NULL, b integer NOT NULL, n_generated boolean GENERATED ALWAYS AS {condition} STORED, n_default boolean DEFAULT {ofConstants});
            CREATE TABLE public.n_parted (a integer NOT NULL, b integer NOT NULL) PARTITION BY LIST (({condition}));
            CREATE INDEX n_index ON public.t (a) WHERE {condition};
            CREATE INDEX n_indexkey ON public.t (({condition}));
            CREATE STATISTICS public.n_statistics ON ({condition}), a FROM public.t;
            CREATE POLICY n_policy ON public.t USING {condition};
            CREATE POLICY n_policycheck ON public.t FOR INSERT WITH CHECK {condition};
            CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER n_trigger BEFORE UPDATE ON public.t FOR EACH ROW WHEN {ofRows} EXECUTE FUNCTION public.tf();
            CREATE RULE n_rule AS ON UPDATE TO public.c WHERE {ofRows} DO INSTEAD NOTHING;
            CREATE VIEW public.n_view AS SELECT a, b FROM public.t WHERE {condition};
            CREATE FUNCTION public.n_parameter(p boolean DEFAULT {ofConstants}) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
            CREATE FUNCTION public.n_atomic(a integer, b integer) RETURNS boolean LANGUAGE sql BEGIN ATOMIC SELECT {condition}; END;
            CREATE FUNCTION public.n_return(a integer, b integer) RETURNS boolean LANGUAGE sql RETURN {condition};
            CREATE PROCEDURE public.n_procedure(a integer, b integer) LANGUAGE sql BEGIN ATOMIC SELECT {condition}; END;

            """;
    }

    private static readonly string[] Objects =
    [
        "n_domain", "n_check", "n_excl", "n_exclkey", "n_generated", "n_default", "n_parted", "n_index", "n_indexkey", "n_statistics", "n_policy", "n_policycheck",
        "n_trigger", "n_rule", "n_view", "n_parameter", "n_atomic", "n_return", "n_procedure",
    ];

    [TestMethod]
    public Task NestingAloneIsNoDifference() => CheckAsync("g446", Schema, Objects);

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public Task NestingAloneIsNoDifferenceInAPublicationFilter()
        => CheckAsync(
            "g446pub",
            static condition => $"CREATE TABLE public.t (a integer, b integer, PRIMARY KEY (a, b));\nCREATE PUBLICATION n_publication FOR TABLE public.t WHERE {condition};\n",
            ["n_publication"]);

    private static async Task CheckAsync(string name, Func<string, string> schema, string[] objects)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, schema(Nested));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, schema(Flat));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            foreach (var changed in new[] { ChangedOperand, MovedOr })
            {
                WriteSchema(projectDirectory, schema(changed));
                var diff = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
                Assert.AreEqual(0, diff.ExitCode, diff.Output);
                var missed = objects.Where(item => !System.Text.RegularExpressions.Regex.IsMatch(diff.Output, $@"\b{item}\b")).ToArray();
                Assert.IsEmpty(missed, $"Not reported: {string.Join(", ", missed)}\n{diff.Output}");
            }
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>What a dump and restore does to a row comparison, and what <c>init</c> writes for a <c>BETWEEN</c> between other conditions.</summary>
    [TestMethod]
    public async Task ARestoredTriggerAndAnInitProjectAreNoDifference()
    {
        var databaseName = await CreateDatabaseAsync("g446r");
        var projectDirectory = CreateProjectDirectory("g446r");
        var scaffoldDirectory = Directory.CreateTempSubdirectory("g446init").FullName;
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE TABLE public.t (a integer, b integer, d integer, CONSTRAINT t_c CHECK (a > 0 AND b BETWEEN 1 AND 8 AND a < 9));
                CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
                CREATE TRIGGER t_trg BEFORE UPDATE ON public.t FOR EACH ROW
                    WHEN ((OLD.a, OLD.b, OLD.d) IS DISTINCT FROM (NEW.a, NEW.b, NEW.d)) EXECUTE FUNCTION public.tf();

                """);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            var scaffold = Path.Combine(scaffoldDirectory, "pgproj.json");
            var initialized = await RunAsync("init", "--source-connection", connectionString, "--project", scaffold, "--output", "sql");
            Assert.AreEqual(0, initialized.ExitCode, initialized.Output);
            await AssertDiffIsEmptyAsync(scaffold, connectionString);

            var trigger = await ScalarTextAsync(connectionString, "SELECT pg_get_triggerdef(oid) FROM pg_catalog.pg_trigger WHERE tgname = 't_trg'");
            await ExecuteAsync(connectionString, $"DROP TRIGGER t_trg ON public.t; {trigger};");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }
}
