using System.Globalization;
using System.Text.Json;

namespace DavidHome.MediaLibrary.Reporting.Tests;

internal static class PlexImportPayloads
{
    internal static string Read(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        return path switch
        {
            "/identity" => """{"MediaContainer":{"machineIdentifier":"pms","version":"latest"}}""",
            "/library/sections" => """{"MediaContainer":{"Directory":[{"key":"movies","title":"Movies","type":"movie"}]}}""",
            "/library/sections/movies/all" => """{"MediaContainer":{"size":1,"totalSize":1,"Metadata":[{"ratingKey":"7","type":"movie","title":"An old film","addedAt":1500000000}]}}""",
            "/accounts" => """{"MediaContainer":{"Account":[{"id":1,"name":""},{"id":42,"name":"Old friend"},{"id":43,"name":" "},{"id":99,"name":""},{"id":88,"name":""}]}}""",
            "/status/sessions/history/all" => History(request),
            "/statistics/media" => """{"MediaContainer":{"size":0,"StatisticsMedia":[]}}""",
            "/api/v2/user" => """{"id":100,"username":"owner","title":"Owner","email":"owner@example.test"}""",
            "/api/v2/resources" => """[{"name":"PMS","clientIdentifier":"pms","owned":true,"provides":"server","connections":[]}]""",
            "/api/users" => """<MediaContainer><User id="42" username="friend" title="Friend" email="friend@example.test"/><User id="55" username="new" email="new@example.test"/><User id="77" username="unrelated" email="unrelated@example.test"/></MediaContainer>""",
            "/api/home/users" => """<MediaContainer><User id="100" title="Owner"/><User id="43" title="Kids" restricted="1"/></MediaContainer>""",
            "/api/servers/pms/shared_servers" => """<MediaContainer><SharedServer userID="42"/><SharedServer userID="43"/><SharedServer userID="55" accessToken="never-store-this-token"/></MediaContainer>""",
            _ => throw new InvalidOperationException("Unexpected fixture path: " + path)
        };
    }

    private static string History(HttpRequestMessage request)
    {
        var start = int.Parse(request.Headers.GetValues("X-Plex-Container-Start").Single(), CultureInfo.InvariantCulture);
        return JsonSerializer.Serialize(new
        {
            MediaContainer = new
            {
                totalSize = 205,
                Metadata = Enumerable.Range(start, Math.Max(0, Math.Min(200, 205 - start))).Select(index => new
                {
                    historyKey = "/status/sessions/history/" + index,
                    ratingKey = "7",
                    type = "movie",
                    title = "An old film",
                    duration = 5400000,
                    accountID = index == 204 ? 88 : index == 203 ? 43 : index == 202 ? 1 : 42,
                    viewedAt = 1500000000 + index * 1000
                })
            }
        });
    }
}
