using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FuzzySharp;

namespace SchedularrTV.Core.Scheduling;

/// <summary>
/// Matches a typed show title or block name against the real one, forgiving how people write them: case,
/// punctuation, accents, "&amp;" / "+" / "n" for "and", "The" left out, and small typos.
/// </summary>
public static partial class ShowTitleMatcher
{
    /// <summary>Lowest fuzzy score (0-100) accepted for a typo, and how far ahead of the runner-up it must be.</summary>
    private const int MinimumScore = 85;
    private const int Margin = 5;
    /// <summary>Shorter names (letters and digits only) must match exactly once normalized; a typo there is too likely another show.</summary>
    private const int MinimumFuzzyLength = 6;

    /// <summary>
    /// The candidate whose title best matches <paramref name="name"/>: an exact (case-insensitive) title first, then
    /// one equal once normalized, then a close fuzzy match that isn't a near-tie. Null when nothing is close enough.
    /// </summary>
    public static T? Find<T>(string? name, IEnumerable<T> candidates, Func<T, string?> titleOf) where T : class
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        string wanted = name.Trim();
        List<(T Item, string Title)> list = [];
        foreach (T item in candidates)
        {
            string? title = titleOf(item)?.Trim();
            if (string.IsNullOrEmpty(title)) continue;
            if (string.Equals(title, wanted, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
            list.Add((item, title));
        }
        if (list.Count == 0) return null;

        string words = Words(wanted);
        string key = words.Replace(" ", string.Empty, StringComparison.Ordinal);
        if (key.Length == 0)
        {
            return null;
        }

        // Normalize only as far as needed, keeping the words for the fuzzy pass.
        for (int i = 0; i < list.Count; i++)
        {
            (T item, string title) = list[i];
            string candidateWords = Words(title);
            if (candidateWords.Replace(" ", string.Empty, StringComparison.Ordinal) == key)
            {
                return item;
            }
            list[i] = (item, candidateWords);
        }

        if (key.Length < MinimumFuzzyLength)
        {
            return null;
        }

        // Numbers must agree, so "Ben 10" never stands in for "Ben 100" or a sequel.
        string numbers = Numbers(words);
        T? best = null;
        int highest = 0, runnerUp = 0;
        foreach ((T item, string candidateWords) in list)
        {
            if (candidateWords.Length == 0 || Numbers(candidateWords) != numbers) continue;
            int score = Math.Max(Fuzz.Ratio(words, candidateWords), Fuzz.TokenSortRatio(words, candidateWords));
            if (score > highest)
            {
                runnerUp = highest;
                highest = score;
                best = item;
            }
            else
            {
                runnerUp = Math.Max(runnerUp, score);
            }
        }
        return highest >= MinimumScore && highest - runnerUp >= Margin ? best : null;
    }

    /// <summary>
    /// A title as lower-case words without accents or punctuation, with "&amp;", "+" and "n" read as "and", every
    /// "the" dropped, and a leading "a" / "an" dropped: "The Ed, Edd n Eddy" → "ed edd and eddy".
    /// </summary>
    public static string Words(string? title)
    {
        string decomposed = (title ?? string.Empty).Normalize(NormalizationForm.FormD);
        var plain = new StringBuilder(decomposed.Length);
        foreach (char c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                plain.Append(c);
            }
        }

        string spaced = plain.ToString().ToLowerInvariant().Replace("&", " and ", StringComparison.Ordinal).Replace("+", " and ", StringComparison.Ordinal);
        List<string> words = [.. NotWord().Split(spaced).Where(word => word.Length > 0).Select(word => word == "n" ? "and" : word)];
        if (words.Count > 1 && words[0] is "a" or "an")
        {
            words.RemoveAt(0);
        }

        if (words.Count(word => word != "the") > 0)
        {
            words.RemoveAll(word => word == "the");
        }

        return string.Join(' ', words);
    }

    private static string Numbers(string words) => !Digits().IsMatch(words) ? string.Empty
        : string.Join(",", Digits().Matches(words).Select(match => match.Value.TrimStart('0')));

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWord();

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();
}
