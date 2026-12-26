using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-476 against a real server. A serial's or an identity's sequence is named as PostgreSQL names it: <c>&lt;table&gt;_&lt;column&gt;_seq</c>, clipped to 63 bytes,
/// then <c>..._seq1</c> while a relation in the schema has the name. A sequence already called <c>t_a_seq</c> was taken as the serial's, so the model had no
/// sequence for the serial and its default named the other one. Now the project publishes, the server's names are the model's, it re-diffs empty, a second
/// publish changes nothing, and it round-trips through <c>init</c>.
/// </summary>
[TestClass]
public sealed class SerialSequenceNameEndToEndTests
{
    private const string LongTable = "abcdefghijabcdefghijabcdefghijabcdefghij";
    private const string LongColumn = "klmnopqrstklmnopqrstklmnopqrst";

    private const string Schema = $"""
        CREATE SEQUENCE public.t_a_seq INCREMENT BY 5;
        CREATE TABLE public.t (a serial, b text);
        CREATE SEQUENCE public.u_a_seq;
        CREATE TABLE public.u (a int GENERATED ALWAYS AS IDENTITY, b text);
        CREATE TABLE public.v_a_seq (x int);
        CREATE TABLE public.v (a bigserial);
        CREATE TABLE public.{LongTable} ({LongColumn} serial);
        CREATE TABLE public.{LongTable}2 ({LongColumn} serial);
        """;

    [TestMethod]
    public async Task ASerialOrIdentityWhoseSequenceNameIsTakenGetsTheNextNameAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g476");
        var projectDirectory = CreateProjectDirectory("g476");
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), "hkmast-g476-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual(
                $"public.t_a_seq1|public.u_a_seq1|public.v_a_seq1|public.abcdefghijabcdefghijabcdefghi_klmnopqrstklmnopqrstklmnopqrs_seq|public.abcdefghijabcdefghijabcdefghi_klmnopqrstklmnopqrstklmnopqr_seq1",
                await ScalarTextAsync(connectionString,
                    $"SELECT concat_ws('|', pg_get_serial_sequence('public.t', 'a'), pg_get_serial_sequence('public.u', 'a'), pg_get_serial_sequence('public.v', 'a'), "
                    + $"pg_get_serial_sequence('public.{LongTable}', '{LongColumn}'), pg_get_serial_sequence('public.{LongTable}2', '{LongColumn}'));"));
            Assert.AreEqual("5|", await ScalarTextAsync(connectionString,
                "SELECT s.seqincrement || '|' || coalesce((SELECT d.refobjid::regclass::text FROM pg_depend d WHERE d.objid = 'public.t_a_seq'::regclass AND d.refclassid = 'pg_class'::regclass AND d.deptype IN ('a', 'i')), '') "
                + "FROM pg_sequence s WHERE s.seqrelid = 'public.t_a_seq'::regclass;"), "the project's own t_a_seq is left as it was, owned by nothing");
            await ExecuteAsync(connectionString, "INSERT INTO public.t (b) VALUES ('x'), ('y');");
            Assert.AreEqual("1,2", await ScalarTextAsync(connectionString, "SELECT string_agg(a::text, ',' ORDER BY a) FROM public.t;"), "the serial counts with its own sequence, not t_a_seq's step of 5");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, "SELECT max(a)::text FROM public.t;"), "the second publish kept the rows");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var scaffoldProject = Path.Combine(scaffoldDirectory, "hkmast.json");
            var scaffolded = await RunAsync("init", "--project", scaffoldProject, "--source-connection", connectionString);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }
}
