using SchedularrTV.Core.Media;
using SchedularrTV.Core.Query;
using Xunit;

namespace SchedularrTV.Core.Tests;

public sealed class PreparedQueryTests
{
    [Theory]
    [InlineData("show IN ['Example', 'Other'] AND NOT (season == 0)")]
    [InlineData("title:pilot OR tag:comedy")]
    [InlineData("show_id == 'alias'")]
    [InlineData("show_id == 'missing' OR show_id IN ['ALIAS', 'other'] OR show_id:example")]
    [InlineData("show_id == 'absent' OR (show_id:example AND season == 0) OR series_id == 'series'")]
    [InlineData("show_id != 'ALIAS' AND series_id != 'absent'")]
    [InlineData("season IN ['bad', '1.00001'] OR episode != 'bad'")]
    [InlineData("season != 'bad'")]
    [InlineData("rating:'TV-Y' OR title:ilo")]
    [InlineData("rating:'TV-Y'")]
    [InlineData("attr.custom CONTAINS 'alu'")]
    [InlineData("tag MATCHES 'omed' OR overview MATCHES 'Story'")]
    [InlineData("show != 'Example' AND path != 'absent'")]
    [InlineData("kind IN ['Episode', 'Movie'] AND duration > 30")]
    [InlineData("attr.custom == 'value'")]
    [InlineData("title MATCHES 'p.*t' OR overview CONTAINS 'story'")]
    [InlineData("collection IN ['Classics'] OR version == 'HD'")]
    public void Prepared_filter_matches_interpreter_including_nulls_aliases_and_sets(string query)
    {
        MediaItem[] items = [new()
        {
            Id = "first", Title = "Pilot", SeriesName = "Example", SeriesId = "series", Kind = MediaKind.Episode,
            SeasonNumber = 1, EpisodeNumber = 7, Duration = TimeSpan.FromMinutes(22), Tags = ["Comedy"],
            Collections = ["Classics"], Attributes = new Dictionary<string, string> { ["show_id"] = "alias", ["custom"] = "value" }
        }, new() { Id = "second", Title = "Other", Kind = MediaKind.Movie, VersionName = "HD", Overview = "A story" },
        new() { Id = "third", Title = "", SeriesName = "Example", SeasonNumber = 0,
            Attributes = new Dictionary<string, string> { ["rating"] = "TV-Y" } }];
        var expression = QueryParser.Parse(query);
        Assert.Equal(items.Where(item => QueryEvaluator.Matches(item, expression)), QueryEvaluator.Filter(items, expression));
    }
}
