using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Hkmast.Parser.Tests")]
// The CLI's log writer masks secrets with the parser's redactor (G-143).
[assembly: InternalsVisibleTo("pgproj")]
[assembly: InternalsVisibleTo("Hkmast.Engine")]
// Deploy shortens the text it puts in SQL and in messages with TextClipping (G-383).
[assembly: InternalsVisibleTo("Hkmast.Deploy")]
