using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using SchedularrTV.Core.Media;

namespace SchedularrTV.Core.Query;

/// <summary>
/// Evaluates a <see cref="QueryExpression"/> against an in-memory <see cref="MediaItem"/>.
/// Kept separate from the provider so remote providers can push down what they can and
/// post-filter the remainder with the exact same semantics.
/// </summary>
public static class QueryEvaluator
{
    private const int MaxRegexCacheSize = 512;

    private static readonly ConcurrentDictionary<string, Regex> RegexCache = new(StringComparer.Ordinal);

    private static readonly HashSet<string> SetFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "tag", "tags", "collection", "collections", "genre", "genres"
    };

    private static readonly HashSet<string> TextFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "title", "name", "plot", "overview", "description"
    };

    public static IReadOnlyList<MediaItem> Filter(IEnumerable<MediaItem> items, QueryExpression expression) =>
        expression switch
        {
            AllExpression => items.ToList(),
            NoneExpression => [],
            _ => items.Where(Prepare(expression)).ToList()
        };

    private static Func<MediaItem, bool> Prepare(QueryExpression expression)
    {
        switch (expression)
        {
            case AllExpression:
                return _ => true;
            case NoneExpression:
                return _ => false;
            case AndExpression and:
                var required = and.Operands.Select(Prepare).ToArray();
                return item =>
                {
                    foreach (var predicate in required) if (!predicate(item)) return false;
                    return true;
                };
            case OrExpression or:
                var alternatives = CombineShowChoices(or.Operands).Select(Prepare).ToArray();
                return item =>
                {
                    foreach (var predicate in alternatives) if (predicate(item)) return true;
                    return false;
                };
            case NotExpression not:
                var excluded = Prepare(not.Operand);
                return item => !excluded(item);
            case FieldExpression field:
                string name = Normalize(field.Field);
                if (name is "season" or "episode" or "year" or "duration")
                    return PrepareNumeric(name, field);
                bool equals = field.Operator is ComparisonOperator.Equals or ComparisonOperator.NotEquals or ComparisonOperator.In
                    || field.Operator == ComparisonOperator.Match && !TextFields.Contains(name);
                bool negate = field.Operator == ComparisonOperator.NotEquals;
                Func<MediaItem, string?>? scalar = name switch
                {
                    "id" => item => item.Id,
                    "title" or "name" => item => item.Title,
                    "plot" or "overview" or "description" => item => item.Overview,
                    "show" or "series" or "series_name" => item => item.SeriesName,
                    "kind" or "type" => item => Enum.GetName(item.Kind) ?? item.Kind.ToString(),
                    "path" => item => item.Path,
                    "version" => item => item.VersionName,
                    "rating" or "content_rating" or "official_rating" => item =>
                        item.Rating is { Length: > 0 } rating ? rating : item.Attributes.GetValueOrDefault(name),
                    "tag" or "tags" or "collection" or "collections" or "genre" or "genres"
                        or "network" or "networks" or "studio" or "show_id" or "series_id" => null,
                    _ => item => item.Attributes.GetValueOrDefault(name)
                };
                if (!equals)
                {
                    if (scalar is not null && field.Operator is ComparisonOperator.Match or ComparisonOperator.Contains)
                        return item => scalar(item)?.Contains(field.Value, StringComparison.OrdinalIgnoreCase) == true;
                    if (field.Operator == ComparisonOperator.Matches)
                    {
                        Regex regex = GetRegex(field.Value);
                        return scalar is null
                            ? item => AnyRegex(GetValues(item, name), regex)
                            : item => scalar(item) is { } value && IsMatch(regex, value);
                    }

                    return item => MatchesField(item, field);
                }

                var expected = new HashSet<string>(field.Values, StringComparer.OrdinalIgnoreCase);
                if (scalar is not null)
                    return item => (scalar(item) is { } value && expected.Contains(value)) != negate;
                if (name is "show_id" or "series_id")
                    return item => ((item.SeriesId is { } id && expected.Contains(id))
                        || (item.Attributes.TryGetValue("show_id", out string? alias) && expected.Contains(alias))
                        || (item.SeriesName is { } show && expected.Contains(show))) != negate;
                return item =>
                {
                    IReadOnlyList<string> values = GetValues(item, name);
                    for (int i = 0; i < values.Count; i++)
                        if (expected.Contains(values[i])) return !negate;
                    return negate;
                };
            default:
                return _ => false;
        }
    }

    // Explicit collections compile to one OR arm per show. Probe one set per field instead
    // of scanning every selected show for every episode. Keep season-restricted arms intact.
    private static IEnumerable<QueryExpression> CombineShowChoices(IReadOnlyList<QueryExpression> operands)
    {
        static bool IsChoice(FieldExpression expression) => expression is
        {
            Field: "show_id" or "show" or "series_id" or "series",
            Operator: ComparisonOperator.Equals or ComparisonOperator.In or ComparisonOperator.Match
        };

        for (int i = 0; i < operands.Count; i++)
        {
            if (operands[i] is not FieldExpression first || !IsChoice(first))
            {
                yield return operands[i];
                continue;
            }

            List<string>? values = null;
            while (i + 1 < operands.Count && operands[i + 1] is FieldExpression next
                && next.Field == first.Field && IsChoice(next))
            {
                (values ??= [.. first.Values]).AddRange(next.Values);
                i++;
            }

            yield return values is null ? first : new FieldExpression(first.Field, ComparisonOperator.In, values);
        }
    }

    private static Func<MediaItem, bool> PrepareNumeric(string name, FieldExpression field)
    {
        if (field.Operator == ComparisonOperator.In)
        {
            List<double> numbers = [];
            foreach (string value in field.Values)
            {
                if (TryParseNumber(value, out double number)) numbers.Add(number);
            }

            return item =>
            {
                TryGetNumeric(item, name, out double? actual);
                if (actual is null) return false;
                foreach (double number in numbers)
                    if (Math.Abs(number - actual.Value) < 0.0001) return true;
                return false;
            };
        }

        bool valid = TryParseNumber(field.Value, out double expected);
        return item =>
        {
            TryGetNumeric(item, name, out double? actual);
            return actual is null ? field.Operator == ComparisonOperator.NotEquals
                : valid && Compare(actual.Value, field.Operator, expected);
        };
    }

    public static bool Matches(MediaItem item, QueryExpression expression) => expression switch
    {
        AllExpression => true,
        NoneExpression => false,
        AndExpression and => and.Operands.All(o => Matches(item, o)),
        OrExpression or => or.Operands.Any(o => Matches(item, o)),
        NotExpression not => !Matches(item, not.Operand),
        FieldExpression field => MatchesField(item, field),
        _ => false
    };

    private static bool MatchesField(MediaItem item, FieldExpression expression)
    {
        string field = Normalize(expression.Field);

        if (TryGetNumeric(item, field, out double? numeric))
        {
            return MatchesNumeric(numeric, expression);
        }

        IReadOnlyList<string> candidates = GetValues(item, field);

        return expression.Operator switch
        {
            ComparisonOperator.Match when SetFields.Contains(field) => AnyEquals(candidates, expression.Values),
            ComparisonOperator.Match when TextFields.Contains(field) => AnyContains(candidates, expression.Value),
            ComparisonOperator.Match => AnyEquals(candidates, expression.Values),
            ComparisonOperator.Equals => AnyEquals(candidates, expression.Values),
            ComparisonOperator.NotEquals => !AnyEquals(candidates, expression.Values),
            ComparisonOperator.In => AnyEquals(candidates, expression.Values),
            ComparisonOperator.Contains => AnyContains(candidates, expression.Value),
            ComparisonOperator.Matches => AnyRegex(candidates, GetRegex(expression.Value)),
            _ => false
        };
    }

    private static bool MatchesNumeric(double? actual, FieldExpression expression)
    {
        if (actual is null)
        {
            return expression.Operator == ComparisonOperator.NotEquals;
        }

        if (expression.Operator == ComparisonOperator.In)
        {
            return expression.Values.Any(v => TryParseNumber(v, out double n) && Math.Abs(n - actual.Value) < 0.0001);
        }

        if (!TryParseNumber(expression.Value, out double expected))
        {
            return false;
        }

        return Compare(actual.Value, expression.Operator, expected);
    }

    private static bool Compare(double actual, ComparisonOperator op, double expected) =>
        op switch
        {
            ComparisonOperator.Match or ComparisonOperator.Equals => Math.Abs(actual - expected) < 0.0001,
            ComparisonOperator.NotEquals => Math.Abs(actual - expected) >= 0.0001,
            ComparisonOperator.GreaterThan => actual > expected,
            ComparisonOperator.GreaterThanOrEqual => actual >= expected,
            ComparisonOperator.LessThan => actual < expected,
            ComparisonOperator.LessThanOrEqual => actual <= expected,
            _ => false
        };

    private static bool TryGetNumeric(MediaItem item, string field, out double? value)
    {
        switch (field)
        {
            case "season":
                value = item.SeasonNumber;
                return true;
            case "episode":
                value = item.EpisodeNumber;
                return true;
            case "year":
                value = item.PremiereDate?.Year;
                return true;
            case "duration":
                value = item.Duration.TotalSeconds;
                return true;
            default:
                value = null;
                return false;
        }
    }

    private static IReadOnlyList<string> GetValues(MediaItem item, string field) => field switch
    {
        "id" => [item.Id],
        "title" or "name" => [item.Title],
        "plot" or "overview" or "description" => item.Overview is null ? [] : [item.Overview],
        "tag" or "tags" => item.Tags,
        "collection" or "collections" => item.Collections,
        "genre" or "genres" => item.Genres,
        "network" or "networks" or "studio" => item.Networks,
        "show" or "series" or "series_name" => item.SeriesName is null ? [] : [item.SeriesName],
        "show_id" or "series_id" => ResolveShowId(item),
        "kind" or "type" => [item.Kind.ToString()],
        "path" => item.Path is null ? [] : [item.Path],
        "version" => item.VersionName is null ? [] : [item.VersionName],

        // A rating:… tag (as an attribute) still answers for an item Jellyfin has no rating for.
        "rating" or "content_rating" or "official_rating" when item.Rating is { Length: > 0 } rating => [rating],
        _ => item.Attributes.TryGetValue(field, out string? attribute) ? [attribute] : []
    };

    // Promo targeting matches on show_id, but Jellyfin series ids are opaque GUIDs; allow either
    // the real id or an author-friendly alias supplied via attributes/series name.
    private static IReadOnlyList<string> ResolveShowId(MediaItem item)
    {
        List<string> values = [];
        if (item.SeriesId is not null)
        {
            values.Add(item.SeriesId);
        }

        if (item.Attributes.TryGetValue("show_id", out string? alias))
        {
            values.Add(alias);
        }

        if (item.SeriesName is not null)
        {
            values.Add(item.SeriesName);
        }

        return values;
    }

    private static string Normalize(string field)
    {
        const string attributePrefix = "attr.";
        return field.StartsWith(attributePrefix, StringComparison.OrdinalIgnoreCase)
            ? field[attributePrefix.Length..]
            : field;
    }

    private static bool AnyEquals(IReadOnlyList<string> candidates, IReadOnlyList<string> values)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            for (int j = 0; j < values.Count; j++)
            {
                if (string.Equals(candidates[i], values[j], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool AnyContains(IReadOnlyList<string> candidates, string value)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Contains(value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsMatch(Regex regex, string value)
    {
        try
        {
            return regex.IsMatch(value);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static bool AnyRegex(IReadOnlyList<string> candidates, Regex regex)
    {
        for (int i = 0; i < candidates.Count; i++)
        {
            try
            {
                if (regex.IsMatch(candidates[i]))
                {
                    return true;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        return false;
    }

    private static Regex GetRegex(string pattern)
    {
        if (RegexCache.TryGetValue(pattern, out Regex? cached))
        {
            return cached;
        }

        Regex regex;
        try
        {
            // Config-supplied patterns are untrusted input; NonBacktracking removes catastrophic
            // backtracking entirely, and the timeout covers patterns it cannot compile.
            regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
        }
        catch (NotSupportedException)
        {
            regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
        }
        catch (ArgumentException)
        {
            regex = new Regex(Regex.Escape(pattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        if (RegexCache.Count < MaxRegexCacheSize)
        {
            RegexCache.TryAdd(pattern, regex);
        }

        return regex;
    }

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
