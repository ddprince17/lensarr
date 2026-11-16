using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal static class NoticeRequestFixture
{
    internal static async Task SeedAsync(TestFixture fixture, int requested = 8, int total = 15)
    {
        await fixture.Store.WriteAsync(fixture.Connection("seerr", ProviderKind.Seerr));
        await fixture.Store.WriteManyAsync(new[] { "first", "second" }.Select(person => new ExternalUser
        {
            Id = "notice-request-account-" + person,
            ConnectionId = "seerr",
            ExternalId = person,
            PersonId = person,
            Name = person == "second" ? "Other private requester" : "Recipient"
        }));
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, total).Select(index => new MediaRequest
        {
            Id = "notice-request-" + index,
            ConnectionId = "seerr",
            ExternalUserId = index < requested ? "first" : "second",
            RequesterName = index < requested ? "Recipient" : "Other private requester",
            Kind = MediaKind.Movie,
            TmdbId = (1000 + index).ToString(System.Globalization.CultureInfo.InvariantCulture)
        }));
    }
}
