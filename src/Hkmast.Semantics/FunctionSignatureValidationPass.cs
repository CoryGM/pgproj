namespace Hkmast.Semantics;

internal sealed class FunctionSignatureValidationPass
{
    // Any language is accepted (G-211): PostgreSQL rejects one it does not have when the routine is created. hkmast reads the body of a routine in
    // one of these for what it uses; internal and c name compiled code, which uses no object of the project's.
    private static readonly HashSet<string> LanguagesReadForDependencies = new(StringComparer.OrdinalIgnoreCase)
    {
        "sql",
        "plpgsql",
        "internal",
        "c",
    };

    private IList<SemanticDiagnostic>? _diagnostics;

    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        _diagnostics = diagnostics;

        foreach (var function in model.Functions.Values)
        {
            ValidateLanguage("Function", function.Key, function.Language, function.IsSqlStandardBody, function.Location);
            WarnOfUnreadBody("Function", function.Key, function.Language, function.Location);
        }

        foreach (var procedure in model.Procedures.Values)
        {
            ValidateLanguage("Procedure", procedure.Key, procedure.Language, procedure.IsSqlStandardBody, procedure.Location);
            WarnOfUnreadBody("Procedure", procedure.Key, procedure.Language, procedure.Location);
        }
    }

    /// <summary>
    /// A routine in a language hkmast does not read (PL/Perl, PL/Python, PL/Tcl, PL/v8, ...) is deployed and compared as written, but what its body uses is
    /// not known, so those objects are not ordered before it (G-211). Said once per routine.
    /// </summary>
    private void WarnOfUnreadBody(string kind, string key, string? language, SemanticLocation? location)
    {
        if (string.IsNullOrWhiteSpace(language) || LanguagesReadForDependencies.Contains(language.Trim()))
        {
            return;
        }

        _diagnostics?.Add(SemanticDiagnostics.Warning(
            $"{kind} '{key}' is written in LANGUAGE {language.Trim()}, whose body hkmast does not read: it is deployed and compared as written, but the objects it uses are not ordered before it.",
            location,
            nameof(FunctionSignatureValidationPass)));
    }

    /// <summary>
    /// A routine with a quoted body (<c>AS '...'</c>) and no <c>LANGUAGE</c>, which PostgreSQL refuses ("no language specified"). A SQL-standard body (<c>RETURN</c>,
    /// <c>BEGIN ATOMIC</c>) is <c>LANGUAGE sql</c> when none is written, so the parser has given it one (G-478). Said once per routine, for a procedure too (a procedure
    /// was deployed as <c>LANGUAGE sql</c>). A SQL-standard body in another language is refused too, as PostgreSQL refuses it ("inline SQL function body only valid
    /// for language SQL").
    /// </summary>
    private void ValidateLanguage(string kind, string key, string? language, bool isSqlStandardBody, SemanticLocation? location)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            _diagnostics?.Add(SemanticDiagnostics.Error(
                $"{kind} '{key}' does not declare a LANGUAGE attribute.",
                location,
                nameof(FunctionSignatureValidationPass)));
        }
        else if (isSqlStandardBody && !string.Equals(language.Trim(), "sql", StringComparison.OrdinalIgnoreCase))
        {
            _diagnostics?.Add(SemanticDiagnostics.Error(
                $"{kind} '{key}' is written in LANGUAGE {language.Trim()} with a SQL-standard body (RETURN or BEGIN ATOMIC), which only LANGUAGE sql may have.",
                location,
                nameof(FunctionSignatureValidationPass)));
        }
    }
}
