using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class NoticeRecipientAcknowledgementTests
{
    [TestMethod]
    public async Task RealPrivacyChangeDurablyRevokesApprovalEvenIfOldProfileFieldsAreRestored()
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var batch = await PublicNoticeTestPlan.CreateAsync(fixture, items: 1, secondRecipient: false);
        var person = (await fixture.Store.ReadAsync<Person>("first"))!;
        var approval = new NoticeRecipientAcknowledgement
        {
            Id = NoticeRecipientAcknowledgementBinding.Id(batch, person.Id),
            BatchId = batch.Id,
            Revision = batch.Revision,
            PersonId = person.Id,
            CapturedAt = batch.NoticesStartedAt!.Value,
            NoticeDays = batch.NoticeDays,
            PreferenceFingerprint = NoticeTokens.Preferences(person),
            PrivacyEpoch = person.LibraryAccessInvalidatedAt,
            IdentityEpoch = person.SystemIdentityInvalidatedAt,
            ApprovedAt = DateTimeOffset.UtcNow,
            ScopeHash = new string('a', 64),
            Actor = "admin"
        };
        await fixture.Store.WriteAsync(approval);
        await fixture.Store.WriteAsync(person with { LibraryAccessInvalidatedAt = DateTimeOffset.UtcNow.AddSeconds(1) });
        var revoked = await fixture.Store.ReadAsync<NoticeRecipientAcknowledgementRevocation>(approval.Id);
        Assert.IsNotNull(revoked);
        await fixture.Store.WriteAsync(person);
        Assert.IsNotNull(await fixture.Store.ReadAsync<NoticeRecipientAcknowledgementRevocation>(approval.Id));
        Assert.AreEqual(ModelJson.Change(approval).Json, ModelJson.Change((await fixture.Store.ReadAsync<NoticeRecipientAcknowledgement>(approval.Id))!).Json);
    }

    [TestMethod]
    public void ExplicitBindingCannotCrossPersonRevisionScopeOrPrivacyEpochAndNeverFallsBackForOldGrants()
    {
        var now = DateTimeOffset.UtcNow;
        var person = new Person
        {
            Id = "recipient",
            Email = "Person@Example.test",
            ReportEnabled = true,
            LibraryAccessConfirmed = true,
            AllowedLibraryIds = ["server:library"],
            LibraryAccessInvalidatedAt = now.AddMinutes(-1)
        };
        var batch = new CleanupBatch
        {
            Id = "plan",
            Revision = 2,
            Status = BatchStatus.Notices,
            NoticesStartedAt = now.AddHours(-1),
            NoticeRecipientIds = [person.Id],
            Targets = [new CleanupTarget { ItemKey = "movie", SourceItemIds = ["source"], LibraryIds = ["server:library"], AssetKeys = ["private-asset"] }]
        };
        var scope = NoticeRecipientAcknowledgementBinding.Scope(batch, [["server:library"]]);
        var acknowledgement = new NoticeRecipientAcknowledgement
        {
            Id = NoticeRecipientAcknowledgementBinding.Id(batch, person.Id),
            BatchId = batch.Id,
            PersonId = person.Id,
            Revision = batch.Revision,
            CapturedAt = batch.NoticesStartedAt.Value,
            NoticeDays = batch.NoticeDays,
            PreferenceFingerprint = NoticeTokens.Preferences(person),
            PrivacyEpoch = person.LibraryAccessInvalidatedAt,
            ScopeHash = scope,
            SelectionHash = NoticeRecipientAcknowledgementBinding.Scope(batch, []),
            ApprovedAt = now,
            Actor = "admin"
        };
        Assert.IsTrue(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, false, batch, person, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(null, false, batch, person, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, true, batch, person, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement with { PersonId = "other" }, false, batch, person, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement with { Revision = 3 }, false, batch, person, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement with { PrivacyEpoch = now }, false, batch, person, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, false, batch, person, new string('0', 64), now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, false, batch, person with { MergedIntoId = "other" }, scope, now));
        Assert.IsFalse(NoticeRecipientAcknowledgementBinding.Valid(acknowledgement, false, batch with { Status = BatchStatus.Cancelled }, person, scope, now));
        Assert.IsTrue(NoticeTokens.Equal(acknowledgement.PreferenceFingerprint, NoticeTokens.Preferences(person)), "Exact epoch equality is required independently of an otherwise matching fingerprint.");
        Assert.IsTrue(scope != NoticeRecipientAcknowledgementBinding.Scope(batch with { Targets = [batch.Targets[0] with { AssetKeys = ["different-private-asset"] }] }, [["server:library"]]));
    }
}
