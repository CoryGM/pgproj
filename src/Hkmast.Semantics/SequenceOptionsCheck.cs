using System.Globalization;

namespace Hkmast.Semantics;

/// <summary>
/// The options <c>CREATE SEQUENCE</c> refuses (G-485), reported by <c>build</c> with PostgreSQL's own words rather than when <c>publish</c> runs: an increment of
/// zero, a type other than <c>smallint</c>, <c>integer</c>, or <c>bigint</c>, a bound outside the type, a minimum not below the maximum, a start outside them, and
/// a cache below one. The defaults are PostgreSQL's (<see cref="SequenceOptions.Resolve"/>). An identity column's sequence is checked the same way, except its type,
/// which is the column's. A value that is not a plain integer is left to the server.
/// </summary>
internal static class SequenceOptionsCheck
{
    public static IEnumerable<SemanticDiagnostic> Check(DatabaseModel model)
    {
        foreach (var sequence in model.Sequences.Values)
        {
            foreach (var problem in Problems(sequence))
            {
                yield return SemanticDiagnostics.Error($"Sequence '{sequence.Key}': {problem}, so PostgreSQL would refuse it.", sequence.Location, nameof(SequenceOptionsCheck));
            }
        }
    }

    internal static IEnumerable<string> Problems(SequenceDefinition sequence)
    {
        if (!sequence.IsIdentityOwned
            && !string.IsNullOrWhiteSpace(sequence.DataType)
            && ColumnTypeNormalizer.NormalizeBaseType(sequence.DataType) is not ("int2" or "int4" or "int8"))
        {
            yield return "sequence type must be smallint, integer, or bigint";
            yield break;
        }

        var increment = Parse(sequence.IncrementBy);
        if (increment == 0)
        {
            yield return "INCREMENT must not be zero";
            yield break;
        }

        if ((sequence.MinValue is not null && Parse(sequence.MinValue) is null)
            || (sequence.MaxValue is not null && Parse(sequence.MaxValue) is null)
            || (sequence.StartValue is not null && Parse(sequence.StartValue) is null)
            || (sequence.CacheSize is not null && Parse(sequence.CacheSize) is null)
            || (sequence.IncrementBy is not null && increment is null))
        {
            // Not a plain integer: the server decides.
            yield break;
        }

        var options = SequenceOptions.Resolve(sequence);
        var type = options.DataType;
        var (typeMin, typeMax) = type switch
        {
            "int2" => ((long)short.MinValue, (long)short.MaxValue),
            "int4" => (int.MinValue, int.MaxValue),
            _ => (long.MinValue, long.MaxValue),
        };
        var typeName = type switch { "int2" => "smallint", "int4" => "integer", _ => "bigint" };
        var min = long.Parse(options.MinValue, CultureInfo.InvariantCulture);
        var max = long.Parse(options.MaxValue, CultureInfo.InvariantCulture);
        var start = long.Parse(options.StartValue, CultureInfo.InvariantCulture);
        var cache = long.Parse(options.CacheSize, CultureInfo.InvariantCulture);

        // In PostgreSQL's order (init_params in sequence.c): the bounds against the type, against each other, the start against them, then the cache.
        if (max < typeMin || max > typeMax)
        {
            yield return $"MAXVALUE ({max}) is out of range for sequence data type {typeName}";
            yield break;
        }

        if (min < typeMin || min > typeMax)
        {
            yield return $"MINVALUE ({min}) is out of range for sequence data type {typeName}";
            yield break;
        }

        if (min >= max)
        {
            yield return $"MINVALUE ({min}) must be less than MAXVALUE ({max})";
            yield break;
        }

        if (start < min)
        {
            yield return $"START value ({start}) cannot be less than MINVALUE ({min})";
            yield break;
        }

        if (start > max)
        {
            yield return $"START value ({start}) cannot be greater than MAXVALUE ({max})";
            yield break;
        }

        if (cache < 1)
        {
            yield return $"CACHE ({cache}) must be greater than zero";
        }
    }

    private static long? Parse(string? value)
        => long.TryParse(value?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
}
