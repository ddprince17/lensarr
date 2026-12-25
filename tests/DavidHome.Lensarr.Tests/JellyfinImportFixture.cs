using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DavidHome.Lensarr.Integrations;
using DavidHome.Lensarr.Integrations.Jellyfin;
using DavidHome.Lensarr.Models;
using Microsoft.AspNetCore.WebUtilities;

namespace DavidHome.Lensarr.Tests;

internal sealed class JellyfinImportFixture : IDisposable
{
    private int _active;
    private int _peak;
    public int Movies { get; init; } = 2;
    public int Series { get; init; } = 1;
    public int Episodes { get; init; } = 2;
    public int Users { get; init; } = 6;
    public int CounterOnlyItems { get; init; }
    public int? RootPosterLimit { get; init; }
    public bool DistributeEpisodes { get; init; }
    public bool ChangeFirstCounter { get; set; }
    public int ServerPageLimit { get; init; } = int.MaxValue;
    public bool OmitTotals { get; init; }
    public bool IncludeOtherLibrary { get; init; }
    public string? CollectionType { get; init; } = "";
    public bool ResetCounters { get; set; }
    public string HistoryTime { get; init; } = "8:00 AM";
    public string[] HistoryDates { get; } = ["2020-01-02", DateTimeOffset.UtcNow.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)];
    public ConcurrentQueue<Uri> Requests { get; } = new();
    public Func<HttpRequestMessage, CancellationToken, Task>? BeforeResponseAsync { get; set; }
    public Func<HttpRequestMessage, HttpResponseMessage?>? OverrideResponse { get; set; }
    public int ActiveRequests => Volatile.Read(ref _active);
    public int PeakRequests => Volatile.Read(ref _peak);
    public HttpClient Client { get; }
    public JellyfinConnector Connector { get; }
    public Connection Connection { get; } = new()
    {
        Id = "jellyfin",
        Name = "Jellyfin",
        Kind = ProviderKind.Jellyfin,
        BaseUrl = "https://jellyfin.test/jellyfin",
        SecretCiphertext = "api-key",
        ImportPlaybackReporting = true,
        HistoryImportDays = 3650
    };

    public JellyfinImportFixture(IProgress<ProviderReadProgress>? progress = null)
    {
        Client = new HttpClient(new TestHttpHandler(async (request, ct) =>
        {
            Requests.Enqueue(request.RequestUri!);
            var active = Interlocked.Increment(ref _active);
            int previous;
            do
            {
                previous = Volatile.Read(ref _peak);
            }
            while (active > previous && Interlocked.CompareExchange(ref _peak, active, previous) != previous);
            try
            {
                Assert.AreEqual("MediaBrowser Token=\"api-key\"", request.Headers.Authorization?.ToString());
                Assert.IsTrue(request.RequestUri!.AbsolutePath.StartsWith("/jellyfin/"));
                if (BeforeResponseAsync is not null)
                {
                    await BeforeResponseAsync(request, ct);
                }

                ct.ThrowIfCancellationRequested();
                return OverrideResponse?.Invoke(request) ?? Respond(request);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }));
        Connector = new JellyfinConnector(new PlatformHttp(Client, new PlainSecrets()), NullLogger<JellyfinConnector>.Instance, FakeExceptionDiagnostics.Instance, progress);
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath["/jellyfin/".Length..];
        var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
        object body;
        switch (path)
        {
            case "System/Info":
                body = new
                {
                    Id = "server",
                    Version = "12.0.0"
                };
                break;
            case "Library/VirtualFolders":
                var libraries = new[] { new { ItemId = "library", Name = "All media", CollectionType, Locations = new[] { "/media" } } };
                body = IncludeOtherLibrary ? [.. libraries, new { ItemId = "excluded", Name = "Excluded library", CollectionType = (string?)"movies", Locations = new[] { "/other" } }] : libraries;
                break;
            case "Users":
                body = Enumerable.Range(0, Users).Select(index => new { Id = "user" + index, Name = "Person " + index, PrimaryImageTag = "avatar-" + index }).ToArray();
                break;
            case "System/ActivityLog/Entries":
                body = new
                {
                    Items = Array.Empty<object>(),
                    TotalRecordCount = 0
                };
                break;
            case "Items":
                if (query.TryGetValue("ids", out var exactIds))
                {
                    var requested = exactIds.ToString().Split(',').ToHashSet(StringComparer.Ordinal);
                    var exact = Enumerable.Range(0, Movies + Series + Episodes).Select(index => Item(index, ""))
                        .Where(item => requested.Contains(JsonSerializer.SerializeToElement(item).GetProperty("Id").GetString()!)).ToArray();
                    body = new { Items = exact, TotalRecordCount = exact.Length };
                    break;
                }
                var userId = query.GetValueOrDefault("userId").ToString();
                var parent = query["parentId"].ToString();
                var include = query["includeItemTypes"].ToString().Split(',');
                var indices = Enumerable.Range(0, Movies + Series + Episodes + (userId.Length > 0 ? CounterOnlyItems : 0))
                    .Where(index => parent == "library" || parent == "series0" && Kind(index) == "Episode")
                    .Where(index => include.Contains(Kind(index))).ToArray();
                var offset = int.Parse(query["startIndex"].ToString(), CultureInfo.InvariantCulture);
                var size = Math.Min(ServerPageLimit, int.Parse(query["limit"].ToString(), CultureInfo.InvariantCulture));
                var items = indices.Skip(offset).Take(size).Select(index => Item(index, userId)).ToArray();
                var page = new Dictionary<string, object> { ["Items"] = items };
                if (!OmitTotals)
                {
                    page["TotalRecordCount"] = indices.Length;
                }

                body = page;
                break;
            case "user_usage_stats/PlayActivity":
                if (!query.GetValueOrDefault("filter").ToString().Split(',').Any(type => type is "Movie" or "Episode"))
                {
                    body = new[] { new { user_id = "labels_user", user_usage = new Dictionary<string, int>() } };
                    break;
                }
                var days = int.Parse(query["days"].ToString(), CultureInfo.InvariantCulture);
                var dates = HistoryDates.Where(date => DateTimeOffset.Parse(date, CultureInfo.InvariantCulture) >= DateTimeOffset.UtcNow.AddDays(-days).Date).ToArray();
                body = Enumerable.Range(0, Users).Select(index => new
                {
                    user_id = "user" + index,
                    user_usage = dates.ToDictionary(date => date, _ => 1)
                        .Append(new KeyValuePair<string, int>("2000-01-01", 0)).ToDictionary(pair => pair.Key, pair => pair.Value)
                }).Append(new
                {
                    user_id = "labels_user",
                    user_usage = new Dictionary<string, int>()
                }).ToArray();
                break;
            default:
                if (path.StartsWith("user_usage_stats/") && path.EndsWith("/GetItems"))
                {
                    var segments = path.Split('/');
                    var types = query.GetValueOrDefault("filter").ToString().Split(',');
                    body = types.Any(type => type is "Movie" or "Episode")
                        ? new[] { new { RowId = segments[1] + ":" + segments[2], Id = types.Contains("Movie") ? "movie0" : "episode0", Name = "Playback item", Time = HistoryTime, Duration = "3600" } }
                        : Array.Empty<object>();
                }
                else if (path == "Items/series0")
                {
                    body = Item(Movies, "");
                }
                else
                {
                    throw new InvalidOperationException("Unexpected Jellyfin fixture endpoint: " + path);
                }
                break;
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(body) };
    }

    private string Kind(int index) => index < Movies ? "Movie" : index < Movies + Series ? "Series" : "Episode";

    private object Item(int index, string userId)
    {
        var kind = Kind(index);
        var number = kind == "Movie" ? index : kind == "Series" ? index - Movies : index - Movies - Series;
        var id = kind.ToLowerInvariant() + number;
        var item = new Dictionary<string, object?> { ["Id"] = id, ["Type"] = kind, ["Name"] = kind + " " + number };
        if (userId.Length > 0)
        {
            item["UserData"] = new
            {
                Key = "user-data-" + id,
                PlayCount = ChangeFirstCounter && id == "movie0" && userId == "user0" ? 1 : ResetCounters ? 0 : number % 5,
                LastPlayedDate = ChangeFirstCounter && id == "movie0" && userId == "user0" ? DateTimeOffset.Parse("2026-11-14T23:00:00Z", CultureInfo.InvariantCulture) :
                    ResetCounters || number % 5 == 0 ? (DateTimeOffset?)null : DateTimeOffset.Parse("2026-10-01T10:00:00Z", CultureInfo.InvariantCulture),
                PlaybackPositionTicks = ResetCounters ? 0L : number % 3 == 0 ? 10000000L : 0
            };
        }
        else
        {
            item["DateCreated"] = "2019-02-03T10:00:00Z";
            item["ProductionYear"] = 2018;
            item["Genres"] = new[] { "Animation", "Family" };
            item["Tags"] = new[] { "Preserve" };
            item["OfficialRating"] = "PG";
            item["ProviderIds"] = new
            {
                Tmdb = number.ToString(CultureInfo.InvariantCulture)
            };
            item["RunTimeTicks"] = 36000000000L;
            item["ImageTags"] = RootPosterLimit is null || index < RootPosterLimit || kind == "Episode" ? new
            {
                Primary = "poster-" + id
            } : null;
            item["Path"] = "/media/" + id + ".mkv";
            item["MediaSources"] = new[] { new { Path = "/media/" + id + ".mkv", Size = 123456789L, Name = "HD" } };
            if (kind == "Episode")
            {
                item["SeriesId"] = "series" + (DistributeEpisodes ? number % Series : 0);
                item["SeriesName"] = "Series 0";
                item["ParentIndexNumber"] = 1;
                item["IndexNumber"] = (DistributeEpisodes ? number / Series : number) + 1;
            }
        }
        return item;
    }

    public void Dispose() => Client.Dispose();
}
