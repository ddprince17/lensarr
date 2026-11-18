using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

internal static class PublicNoticeTestPlan
{
    internal static async Task<CleanupBatch> CreateAsync(TestFixture fixture, int items = 15, int days = 2, bool secondRecipient = true, int? recipientCount = null,
        Func<Person, Person>? configureRecipient = null)
    {
        await fixture.Store.WriteAsync(new AppSettings { NoticeDays = days, Smtp = new SmtpSettings { Host = "smtp.example.test" } });
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync([.. Enumerable.Range(0, items).Select(index => fixture.Movie("plex", index.ToString(), (1000 + index).ToString()) with
        {
            Title = $"Feature {index:D3}",
            Files = [new($"/movies/feature-{index}.mkv", 1000)]
        })]);
        var ids = recipientCount is { } count
            ? Enumerable.Range(0, count).Select(index => index == 0 ? "first" : index == 1 ? "second" : "recipient-" + index)
            : new[] { "first", "second" }.Take(secondRecipient ? 2 : 1);
        var people = ids.Select(id => new Person
        {
            Id = id,
            Name = id,
            Email = id + "@example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["plex:movies"]
        });
        if (configureRecipient is not null)
        {
            people = people.Select(configureRecipient);
        }
        await fixture.Store.WriteManyAsync(people);
        var catalog = await fixture.Catalog.ReadAsync();
        var batch = await fixture.Cleanup.CreateAsync("Private reviewed plan", new CleanupPolicy { IncludeNeverPlayed = true },
            catalog.Titles.Select(title => title.Key).ToArray(), "admin", default);
        return await fixture.Workflow.StartNoticesAsync(batch.Id, "admin", default, days);
    }

    internal static string Token(TestFixture fixture, ReportDelivery delivery) =>
        fixture.NoticeProtection.ReadMail(delivery.NoticeContentCiphertext).Token ?? throw new AssertFailedException("The fixture expected an overflow notice.");
}
