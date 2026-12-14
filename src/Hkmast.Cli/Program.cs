using System.CommandLine;
using Hkmast.Cli;

args = args
    .Select(static argument => string.Equals(argument, "-h", StringComparison.Ordinal)
        ? "--help"
        : argument)
    .ToArray();

args = CommandLineAliases.Normalize(args);

var cliContext = new CliContext();
var rootCommand = new RootCommand("hkmast")
{
    Description =
        """
        Hidden Key Model and Schema Tool: a PostgreSQL database project compiler.

        Parses the SQL files referenced by an hkmast.json project, builds a semantic model of the database schema, and can compare or publish that model against a live PostgreSQL database.

        Examples:
          hkmast init --source-connection "Host=localhost;Database=app"
          hkmast build
          hkmast diff --target-connection "Host=localhost;Database=app"
          hkmast publish --target-connection "Host=localhost;Database=app" --execute
          hkmast document --format html,markdown,json
          hkmast about
        """,
};

rootCommand.Subcommands.Add(InitCommand.Create(cliContext));
rootCommand.Subcommands.Add(BuildCommand.Create(cliContext));
rootCommand.Subcommands.Add(DiffCommand.Create(cliContext));
rootCommand.Subcommands.Add(PublishCommand.Create(cliContext));
rootCommand.Subcommands.Add(DocumentCommand.Create(cliContext));
rootCommand.Subcommands.Add(AboutCommand.Create(cliContext));
HelpLayout.Install(rootCommand);

return await rootCommand.Parse(args).InvokeAsync();