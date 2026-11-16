using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class LibraryAccessRulesTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-16T12:00:00Z");

    [TestMethod]
    public void IndependentGrantsUnionWithoutDisabledIdentityVetoOrCrossConnectionCollapse()
    {
        var person = Resolve(new() { Id = "person", LibraryAccess = new() },
            [Access("first", "plex", "movies"), Access("other", "plex", "tv"), Access("jf", "jellyfin", "movies"),
                Access("disabled", "plex") with { Status = LibraryAccessStatus.Denied, Reason = LibraryAccessReason.AccountDisabled }]);
        CollectionAssert.AreEquivalent(new[] { "plex:movies", "plex:tv", "jellyfin:movies" }, person.AllowedLibraryIds);
        Assert.IsTrue(LibraryAccessRules.Allows(person, "plex:movies", Now));
        Assert.IsTrue(LibraryAccessRules.Allows(person, "jellyfin:movies", Now));
    }

    [TestMethod]
    public void ExpiryAndTransientUnknownDoNotInvalidateButSameScopeReverificationRestores()
    {
        var original = Resolve(new() { Id = "person", LibraryAccess = new() }, [Access("first", "plex", "movies")]);
        var fingerprint = NoticeTokens.Preferences(original);
        Assert.IsFalse(LibraryAccessRules.Allows(original, "plex:movies", Now.AddHours(25)));
        var transient = Resolve(original, [Access("first", "plex", "movies") with
        {
            Status = LibraryAccessStatus.Unknown, Reason = LibraryAccessReason.Unavailable, LastVerifiedStatus = LibraryAccessStatus.Verified,
            LastVerifiedReason = LibraryAccessReason.None
        }], Now.AddHours(25));
        Assert.AreEqual(fingerprint, NoticeTokens.Preferences(transient));
        Assert.IsNull(transient.LibraryAccessInvalidatedAt);
        var restored = Resolve(transient, [Access("first", "plex", "movies") with { VerifiedAt = Now.AddHours(26) }], Now.AddHours(26));
        Assert.IsTrue(LibraryAccessRules.Allows(restored, "plex:movies", Now.AddHours(26)));
        Assert.AreEqual(fingerprint, NoticeTokens.Preferences(restored));
    }

    [TestMethod]
    public void RealWithdrawalRemainsInvalidAfterLaterGrantRestoration()
    {
        var original = Resolve(new() { Id = "person", LibraryAccess = new() }, [Access("first", "plex", "movies")]);
        var denied = Resolve(original, [Access("first", "plex") with { Status = LibraryAccessStatus.Denied }], Now.AddHours(1));
        Assert.AreEqual(Now.AddHours(1), denied.LibraryAccessInvalidatedAt);
        var restored = Resolve(denied, [Access("first", "plex", "movies")], Now.AddHours(2));
        Assert.IsTrue(restored.LibraryAccessInvalidatedAt >= denied.LibraryAccessInvalidatedAt, "A genuine grant restoration may advance the privacy epoch but cannot restore an older capability.");
        Assert.AreNotEqual(NoticeTokens.Preferences(original), NoticeTokens.Preferences(restored));
    }

    [TestMethod]
    public void ManualEmptyAndLegacyDisableRemainDeniedWhileConfirmedEmptyBecomesAutomatic()
    {
        var evidence = new[] { Access("first", "plex", "movies") };
        var manual = Resolve(new() { Id = "person", LibraryAccess = new() { Mode = LibraryAccessMode.Manual } }, evidence);
        Assert.AreEqual(0, manual.AllowedLibraryIds.Length);
        Assert.IsFalse(manual.ReportEnabled);
        var legacy = Resolve(new() { Id = "person", AllowedLibraryIds = ["plex:movies"], LibraryAccessConfirmed = false }, evidence);
        Assert.AreEqual(0, legacy.AllowedLibraryIds.Length);
        var automatic = Resolve(new() { Id = "person", LibraryAccessConfirmed = true }, evidence);
        CollectionAssert.AreEqual(new[] { "plex:movies" }, automatic.AllowedLibraryIds);
        Assert.AreEqual(LibraryAccessMode.Automatic, automatic.LibraryAccess!.Mode);
    }

    [TestMethod]
    public void ManualCannotBypassKnownDenialOrRestrictionButIndependentGrantStillWorks()
    {
        var person = new Person { Id = "person", LibraryAccess = new() { Mode = LibraryAccessMode.Manual, LibraryIds = ["plex:movies"] } };
        var restricted = Access("first", "plex") with { Status = LibraryAccessStatus.Unknown, Reason = LibraryAccessReason.ContentRestricted };
        Assert.AreEqual(0, Resolve(person, [restricted]).AllowedLibraryIds.Length);
        Assert.AreEqual(1, Resolve(person, [restricted, Access("second", "plex", "movies")]).AllowedLibraryIds.Length);
        var temporary = restricted with { Reason = LibraryAccessReason.Unavailable, LastVerifiedReason = LibraryAccessReason.ContentRestricted };
        Assert.AreEqual(0, Resolve(person, [temporary]).AllowedLibraryIds.Length);
        var unknown = restricted with { Reason = LibraryAccessReason.IncompletePolicy, VerifiedAt = null };
        Assert.AreEqual(1, Resolve(person, [unknown]).AllowedLibraryIds.Length);
    }

    [TestMethod]
    public void LegacyWildcardKeepsFingerprintUntilKnownProviderLimitsActuallyRestrictItsScopes()
    {
        var original = new Person { Id = "person", LibraryAccessConfirmed = true, AllowedLibraryIds = ["*"] };
        var unchanged = Resolve(original, [Access("first", "plex", "movies", "tv")]);
        CollectionAssert.AreEqual(new[] { "*" }, unchanged.AllowedLibraryIds);
        Assert.IsTrue(unchanged.LibraryAccess!.LegacyAllLibraries);
        Assert.IsNull(unchanged.LibraryAccessInvalidatedAt);
        Assert.AreEqual(NoticeTokens.Preferences(original), NoticeTokens.Preferences(unchanged));
        var restricted = Resolve(original, [Access("first", "plex", "movies")]);
        Assert.AreEqual(Now, restricted.LibraryAccessInvalidatedAt);
        Assert.AreNotEqual(NoticeTokens.Preferences(original), NoticeTokens.Preferences(restricted));
    }

    private static AccountLibraryAccess Access(string id, string connection, params string[] libraries) => new()
    {
        Id = id,
        ConnectionId = connection,
        ExternalId = id,
        ServerIdentity = connection,
        LibraryIds = libraries,
        Status = LibraryAccessStatus.Verified,
        Reason = LibraryAccessReason.None,
        VerifiedAt = Now
    };

    private static Person Resolve(Person person, AccountLibraryAccess[] evidence, DateTimeOffset? now = null)
    {
        var connections = new[] { "plex", "jellyfin" }.ToDictionary(id => id, id => new Connection
        {
            Id = id,
            Kind = id == "plex" ? ProviderKind.Plex : ProviderKind.Jellyfin,
            ServerIdentity = id,
            Enabled = true
        });
        var accounts = evidence.Select(access => new ExternalUser { Id = access.Id, ConnectionId = access.ConnectionId, ExternalId = access.ExternalId, PersonId = person.Id }).ToArray();
        var catalogs = connections.Keys.Select(id => new LibraryCatalog { Id = id, ServerIdentity = id, Libraries = [new("movies", "Movies", "movie"), new("tv", "TV", "show")] });
        return LibraryAccessRules.Reconcile(person, accounts, evidence.ToDictionary(access => access.Id), connections, catalogs, now ?? Now, TimeSpan.FromHours(24));
    }
}
