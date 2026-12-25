using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace DavidHome.Lensarr.Tests;

[TestClass]
public sealed class CleanupPlanOwnershipTests
{
    [DataTestMethod]
    [DataRow(BatchStatus.Draft, true)]
    [DataRow(BatchStatus.Notices, true)]
    [DataRow(BatchStatus.Waiting, true)]
    [DataRow(BatchStatus.Ready, true)]
    [DataRow(BatchStatus.Queued, true)]
    [DataRow(BatchStatus.Executing, true)]
    [DataRow(BatchStatus.Completed, false)]
    [DataRow(BatchStatus.Cancelled, false)]
    public async Task CanonicalLifecycleWritesMaintainAllActiveOwners(BatchStatus status, bool owns)
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var batch = Batch("first", scopes, status);
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        var conflicts = await store.CheckAsync(scopes, default);
        Assert.AreEqual(owns ? 1 : 0, conflicts.Length);
        if (owns)
        {
            Assert.AreEqual("first", conflicts.Single().OwningPlanId);
            Assert.AreEqual(1, conflicts.Single().OwnerCount);
        }
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision });
        Assert.AreEqual(status == BatchStatus.Executing ? 1 : 0, (await store.CheckAsync(scopes, default)).Length);
        batch.Status = BatchStatus.Cancelled;
        await fixture.Store.WriteAsync(batch);
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
    }

    [TestMethod]
    public async Task ExistingDuplicatesRemainVisibleAndAtomicCreationRejectsTheEntireSelection()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteAsync(Batch("first", [scopes[0]]));
        await fixture.Store.WriteAsync(Batch("second", [scopes[0]]));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        var conflicts = await store.CheckAsync(scopes, default);
        Assert.AreEqual(1, conflicts.Length);
        Assert.AreEqual(2, conflicts[0].OwnerCount);
        Assert.AreEqual("first", conflicts[0].OwningPlanId);
        var rejected = Batch("new", scopes);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => store.CreateAsync(rejected, scopes, "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(2, error.CleanupPlans!.Single().OwnerCount);
        Assert.IsNull(await fixture.Store.ReadAsync<CleanupBatch>("new"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        await store.CreateAsync(Batch("disjoint", [scopes[1]]), [scopes[1]], "admin", default);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(audit => audit.Action == "batch.created"));
    }

    [TestMethod]
    public async Task AliasAndPhysicalReferencesCannotBypassOwnershipButDisjointCopiesDoNotConflict()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteAsync(Batch("first", [scopes[0]]));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync([scopes[1]], default)).Length);
        var alias = scopes[1] with { Aliases = [scopes[0].Key] };
        Assert.AreEqual(1, (await store.CheckAsync([alias], default)).Length);
        var shared = scopes[1] with { FileReferenceKeys = scopes[0].FileReferenceKeys };
        Assert.AreEqual(1, (await store.CheckAsync([shared], default)).Length);
    }

    [TestMethod]
    public async Task InitialCatchUpIsBoundedResumableAndCreationFailsClosedUntilComplete()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 7).Select(index => Batch($"old-{index}", [scopes[0]])));
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cleanup_plan_scopes; DELETE FROM cleanup_plan_resources; UPDATE cleanup_plan_index SET after_id='',high_id='old-6',ready=0 WHERE id=1";
        await command.ExecuteNonQueryAsync();
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.IsFalse((await store.CheckAsync([scopes[1]], default)).Single().IndexReady);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => store.CreateAsync(Batch("new", [scopes[1]]), [scopes[1]], "admin", default));
        Assert.IsFalse(await store.CatchUpAsync(3, default));
        command.CommandText = "SELECT count(DISTINCT batch) FROM cleanup_plan_scopes";
        Assert.AreEqual(3L, await command.ExecuteScalarAsync());
        var old = (await fixture.Store.ReadAsync<CleanupBatch>("old-1"))!;
        old.Status = BatchStatus.Cancelled;
        await fixture.Store.WriteAsync(old);
        await fixture.Store.WriteAsync(Batch("new-after-highwater", [scopes[0]]));
        Assert.IsFalse(await new SqliteCleanupPlanOwnership(fixture.DatabasePath).CatchUpAsync(3, default));
        Assert.IsTrue(await store.CatchUpAsync(3, default));
        Assert.AreEqual(7, (await store.CheckAsync([scopes[0]], default)).Single().OwnerCount);
        Assert.AreEqual(0, (await store.CheckAsync([scopes[1]], default)).Length);
        Assert.IsTrue(await store.CatchUpAsync(3, default));
    }

    [TestMethod]
    public async Task IndependentWritersHaveOneWinnerAndFailedAuditRollsBackAllClaims()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        async Task<bool> CreateAsync(string id)
        {
            try
            {
                await new SqliteCleanupPlanOwnership(fixture.DatabasePath).CreateAsync(Batch(id, [scopes[0]]), [scopes[0]], "admin", default);
                return true;
            }
            catch (ReportingException exception) when (exception.StatusCode == 409)
            {
                return false;
            }
        }
        using var barrier = new Barrier(2);
        Task<bool> Start(string id) => Task.Run(async () =>
        {
            Assert.IsTrue(barrier.SignalAndWait(TimeSpan.FromSeconds(5)));
            return await CreateAsync(id);
        });
        var results = await Task.WhenAll(Start("first"), Start("second"));
        Assert.AreEqual(1, results.Count(created => created));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "CREATE TRIGGER abort_new_audit BEFORE INSERT ON documents WHEN NEW.type='AuditEntry' BEGIN SELECT RAISE(ABORT,'synthetic rollback'); END";
        await command.ExecuteNonQueryAsync();
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        await Assert.ThrowsExceptionAsync<SqliteException>(() => store.CreateAsync(Batch("rollback", [scopes[1]]), [scopes[1]], "admin", default));
        Assert.IsNull(await fixture.Store.ReadAsync<CleanupBatch>("rollback"));
        Assert.AreEqual(0, (await store.CheckAsync([scopes[1]], default)).Length);
    }

    [TestMethod]
    public async Task RealTvScopesPreserveWholeSeasonEpisodeAndDisjointSiblingParity()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var root = catalog.Titles.Single();
        var members = root.Leaves.OrderBy(leaf => leaf.SeasonNumber).ThenBy(leaf => leaf.EpisodeNumber).ToArray();
        var first = CleanupScopes.Resolve(catalog, CleanupScopes.Key(root.Key, members[0].SeasonNumber!.Value, members[0].EpisodeNumber));
        var second = CleanupScopes.Resolve(catalog, CleanupScopes.Key(root.Key, members[1].SeasonNumber!.Value, members[1].EpisodeNumber));
        var season = CleanupScopes.Resolve(catalog, CleanupScopes.Key(root.Key, members[0].SeasonNumber!.Value));
        await fixture.Store.WriteAsync(Batch("episode", [first]));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync([second], default)).Length);
        Assert.AreEqual(1, (await store.CheckAsync([season], default)).Length);
        Assert.AreEqual(1, (await store.CheckAsync([CleanupScopes.Resolve(catalog, root.Key)], default)).Length);
        var metadata = await ReportingCleanupOwnershipForTestAsync(fixture, [first.Key, second.Key, season.Key, root.Key]);
        Assert.IsTrue(metadata.ContainsKey(first.Key));
        Assert.IsFalse(metadata.ContainsKey(second.Key));
        Assert.IsTrue(metadata.ContainsKey(season.Key));
        Assert.IsTrue(metadata.ContainsKey(root.Key));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExistingLibraryQualifiedSelectionMatchesCandidatesCreationAndPhysicalClaims(bool sharedPhysical)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        var firstSource = fixture.Movie("plex", "first") with
        {
            LibraryId = "first",
            Files = [new MediaFile("/movies/first.mkv", 1000)]
        };
        await fixture.SeedAsync(firstSource);
        var root = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single().Key;
        var firstPolicy = new CleanupPolicy { IncludeNeverPlayed = true, LibraryIds = ["plex:first"] };
        var existing = await fixture.Cleanup.CreateAsync("First library", firstPolicy, [root], "admin", default);
        CollectionAssert.AreEqual(new[] { firstSource.Id }, existing.Targets.Single().SourceItemIds);
        var secondSource = fixture.Movie("plex", "second") with
        {
            LibraryId = "second",
            Files = [new MediaFile(sharedPhysical ? "/movies/first.mkv" : "/movies/second.mkv", 1000)]
        };
        await fixture.SeedAsync(firstSource, secondSource);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true, LibraryIds = ["plex:second"] };
        var candidate = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [root], default)).Single();
        Assert.AreEqual(!sharedPhysical, candidate.Eligible);
        var metadata = await ReportingCleanupOwnershipForTestAsync(fixture, [root], policy.LibraryIds);
        Assert.AreEqual(sharedPhysical, metadata.ContainsKey(root));
        var legacyPreview = await fixture.Queries.CleanupAsync(policy, new() { PageSize = 25, ShowBlocked = true }, default);
        Assert.AreEqual(sharedPhysical, legacyPreview.Items.Single().ActivePlan is not null);
        var discovery = new SqliteTvDiscoveryQueries(fixture.DatabasePath);
        var visible = await discovery.ReadAsync("movies", new() { PageSize = 25 }, policy, default);
        Assert.AreEqual(sharedPhysical ? 0L : 1L, visible.TotalCount);
        var allShown = await discovery.ReadAsync("movies", new() { PageSize = 25, ShowBlocked = true }, policy, default);
        Assert.AreEqual(1L, allShown.TotalCount);
        Assert.AreEqual(sharedPhysical, allShown.Items.Single().PreparedSelection!.Candidate.ActivePlan is not null);
        if (sharedPhysical)
        {
            Assert.AreEqual(existing.Id, candidate.ActivePlan!.OwningPlanId);
            var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Shared copy", policy, [root], "admin", default));
            Assert.AreEqual(409, error.StatusCode);
            Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
        }
        else
        {
            var created = await fixture.Cleanup.CreateAsync("Second library", policy, [root], "admin", default);
            CollectionAssert.AreEqual(new[] { secondSource.Id }, created.Targets.Single().SourceItemIds);
            CollectionAssert.AreEqual(new[] { "plex:second" }, created.Targets.Single().LibraryIds);
            var owners = await fixture.Ownership.OwnersAsync(root, new() { PageSize = 25 }, default, policy.LibraryIds);
            Assert.AreEqual(created.Id, owners.Items.Single().PlanId);
            var noneEligible = await discovery.ReadAsync("movies", new() { PageSize = 25 }, policy, default);
            Assert.AreEqual(0L, noneEligible.TotalCount);
            Assert.AreEqual(0, noneEligible.Items.Length);
            Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
            var allCopies = (await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [root], default)).Single();
            Assert.AreEqual(2, allCopies.ActivePlan!.OwnerCount);
        }
    }

    [TestMethod]
    public async Task RealDisjointEpisodeDraftsCoexistWhileWholeAndSeasonCandidatesRemainOwned()
    {
        await using var fixture = new TestFixture();
        await TvBrowseFixture.SeedAsync(fixture, 1, 3, unknown: false);
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        var root = catalog.Titles.Single();
        var members = root.Leaves.OrderBy(leaf => leaf.SeasonNumber).ThenBy(leaf => leaf.EpisodeNumber).Take(2).ToArray();
        var keys = members.Select(member => CleanupScopes.Key(root.Key, member.SeasonNumber!.Value, member.EpisodeNumber)).ToArray();
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        await fixture.Cleanup.CreateAsync("Episode one", policy, [keys[0]], "admin", default);
        Assert.IsTrue((await fixture.Cleanup.PreviewSelectionsAsync(policy, [keys[1]], default)).Single().Eligible);
        await fixture.Cleanup.CreateAsync("Episode two", policy, [keys[1]], "admin", default);
        var whole = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [root.Key], default)).Single();
        Assert.IsFalse(whole.Eligible);
        Assert.AreEqual(2, whole.ActivePlan!.OwnerCount);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Whole", policy, [root.Key], "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(2, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
    }

    [TestMethod]
    public async Task RetainedCanonicalAliasBlocksNewDraftAfterProviderMembershipAndPhysicalReferencesChange()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var plan = await fixture.Cleanup.CreateAsync("Original", policy, [scopes[0].Key], "admin", default);
        var original = (await fixture.Store.ReadAllAsync<ContentIdentity>()).Single();
        var oldSource = (await fixture.Store.ReadAllAsync<SourceItem>()).Single();
        var replacement = fixture.Movie("plex", "replacement", "replacement") with { Files = [new MediaFile("/movies/replacement.mkv", 1000)] };
        var identity = new ContentIdentity { Id = "reviewed-alias", Kind = MediaKind.Movie, SourceItemIds = [replacement.Id], Aliases = [original.Id], CreatedAt = fixture.Now };
        await fixture.Store.CommitAsync([
            new StoredChange(nameof(ContentIdentity), original.Id, null), new StoredChange(nameof(SourceItem), oldSource.Id, null),
            ModelJson.Change(replacement), ModelJson.Change(identity)]);
        var current = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [identity.Id], default)).Single();
        Assert.IsFalse(current.Eligible);
        Assert.AreEqual(plan.Id, current.ActivePlan!.OwningPlanId);
        var metadata = await ReportingCleanupOwnershipForTestAsync(fixture, [identity.Id]);
        Assert.AreEqual(plan.Id, metadata[identity.Id].OwningPlanId);
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Alias", policy, [identity.Id], "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
    }

    [DataTestMethod]
    [DataRow("inventory")]
    [DataRow("protection")]
    [DataRow("connection")]
    public async Task AtomicCreationRechecksSelectedFrozenProofAndCurrentSafeguards(string change)
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath, fixture.Clock);
        if (change == "inventory")
        {
            var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single();
            await fixture.Store.WriteAsync(source with { Files = [new MediaFile("/movies/changed.mkv", 2000)] });
        }
        else if (change == "protection")
        {
            await fixture.Store.WriteAsync(new Protection { ItemKey = scopes[0].Key, Name = "Retain" });
        }
        else
        {
            var connection = (await fixture.Store.ReadAsync<Connection>("plex"))!;
            await fixture.Store.WriteAsync(connection with { DeletionEnabled = false });
        }
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => store.CreateAsync(Batch("stale", scopes), scopes, "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.IsNull(await fixture.Store.ReadAsync<CleanupBatch>("stale"));
        Assert.AreEqual(0, (await fixture.Store.ReadAllAsync<AuditEntry>()).Length);
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
    }

    [TestMethod]
    public async Task TerminalUncertainOutcomeRemainsAnIndependentVetoAfterActiveOwnershipReleases()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var historical = Batch("uncertain", scopes, BatchStatus.Completed);
        historical.Targets.Single().Status = TargetStatus.Uncertain;
        await fixture.Store.WriteAsync(historical);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
        var candidate = (await fixture.Cleanup.PreviewSelectionsAsync(new() { IncludeNeverPlayed = true }, [scopes[0].Key], default)).Single();
        Assert.IsFalse(candidate.Eligible);
        Assert.IsNull(candidate.ActivePlan);
        Assert.IsTrue(candidate.Reasons.Any(reason => reason.Contains("uncertain", StringComparison.OrdinalIgnoreCase)));
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Retry", new() { IncludeNeverPlayed = true }, [scopes[0].Key], "admin", default));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
    }

    [TestMethod]
    public async Task RevisionClaimsReplaceAtomicallyAndOldCancellationCannotRemoveNewRevisionOwnership()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 2);
        await fixture.Store.WriteAsync(Batch("revision", [scopes[0]]));
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = "revision", Revision = 1 });
        var revised = Batch("revision", [scopes[1]]) with { Revision = 2 };
        await fixture.Store.WriteAsync(revised);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync([scopes[0]], default)).Length);
        Assert.AreEqual(1, (await store.CheckAsync([scopes[1]], default)).Length);
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = "revision", Revision = 1, RequestedAt = fixture.Now });
        Assert.AreEqual(1, (await store.CheckAsync([scopes[1]], default)).Length);
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = "revision", Revision = 2 });
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
    }

    [TestMethod]
    public async Task TwentyFiveExplicitTitlesCommitOneDraftAndAuditWithCompleteOwnership()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture, 25);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath, fixture.Clock);
        await store.CreateAsync(Batch("selected-25", scopes), scopes, "admin", default);
        var saved = (await fixture.Store.ReadAsync<CleanupBatch>("selected-25"))!;
        Assert.AreEqual(25, saved.Targets.Count);
        var claims = await store.CheckAsync(scopes, default);
        Assert.AreEqual(25, claims.Length);
        Assert.IsTrue(claims.All(claim => claim.OwningPlanId == saved.Id && claim.OwnerCount == 1));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<AuditEntry>()).Count(audit => audit.Action == "batch.created"));
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task IndexActivationDefersClaimsRejectsOldConfirmationAndInvalidatesSnapshotsExactlyOnce()
    {
        await using var fixture = new TestFixture();
        var (reviews, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        Assert.IsTrue(await reviews.CompleteAsync(job, evidence, review, fixture.Now, default));
        Assert.IsTrue((await reviews.StatusAsync(job.BatchId, fixture.Now, default)).CanConfirm);
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE cleanup_plan_index SET ready=0,after_id='',high_id=$id WHERE id=1";
        command.Parameters.AddWithValue("$id", job.BatchId);
        await command.ExecuteNonQueryAsync();
        Assert.IsFalse((await reviews.StatusAsync(job.BatchId, fixture.Now, default)).CanConfirm);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => reviews.ConsumeAsync(job.BatchId, review.Id, "admin", fixture.Now, default));
        await reviews.RequestAsync(job.BatchId, job.Revision, job.Generation, true, fixture.Now, default);
        Assert.IsNull(await reviews.TryClaimAsync("waiting-index", fixture.Now, fixture.Now.AddMinutes(2), default));
        command.CommandText = "SELECT generation FROM cleanup_review_evidence WHERE id=1";
        var before = Convert.ToInt64(await command.ExecuteScalarAsync());
        var owners = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.IsTrue(await owners.CatchUpAsync(25, default));
        Assert.AreEqual(before + 1, Convert.ToInt64(await command.ExecuteScalarAsync()));
        Assert.IsTrue(await owners.CatchUpAsync(25, default));
        Assert.AreEqual(before + 1, Convert.ToInt64(await command.ExecuteScalarAsync()));
        var next = (await reviews.TryClaimAsync("current-index", fixture.Now, fixture.Now.AddMinutes(2), default))!;
        var current = (await reviews.CaptureAsync(next, fixture.Now, default))!;
        var fresh = CleanupReviewResultsTests.BuildReview(current);
        Assert.IsTrue(await reviews.CompleteAsync(next, current, fresh, fixture.Now, default));
        Assert.IsTrue((await reviews.StatusAsync(job.BatchId, fixture.Now, default)).CanConfirm);
        Assert.AreEqual(BatchStatus.Ready, (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!.Status);
        Assert.AreEqual(0, fixture.Plex.Deletes);
    }

    [TestMethod]
    public async Task ConsumedReviewCannotExecuteThroughAnotherActiveOwnerAndNeverStartsProviderReads()
    {
        await using var fixture = new TestFixture();
        var (reviews, job, evidence, review) = await CleanupReviewResultsTests.PrepareAsync(fixture);
        Assert.IsTrue(await reviews.CompleteAsync(job, evidence, review, fixture.Now, default));
        await reviews.ConsumeAsync(job.BatchId, review.Id, "admin", fixture.Now, default);
        var scopes = evidence.Candidates.Select(candidate => candidate.Metrics.Item).ToArray();
        await fixture.Store.WriteAsync(Batch("legacy-other", scopes));
        fixture.Plex.Read = _ => throw new InvalidOperationException("Ownership rejection must precede provider reads.");
        fixture.Plex.Probe = (_, _) => throw new InvalidOperationException("Ownership rejection must precede provider probes.");
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.ExecuteAsync(job.BatchId, "admin", default));
        Assert.AreEqual(409, error.StatusCode);
        Assert.AreEqual("legacy-other", error.CleanupPlans!.Single().OwningPlanId);
        var released = (await fixture.Store.ReadAsync<CleanupBatch>(job.BatchId))!;
        Assert.AreEqual(BatchStatus.Ready, released.Status);
        Assert.IsNull(released.ExecutionReviewId);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => reviews.ConsumeAsync(job.BatchId, review.Id, "admin", fixture.Now, default));
        Assert.AreEqual(0, fixture.Plex.Deletes);
        Assert.AreEqual(0, fixture.Plex.Unmonitors);
    }

    [TestMethod]
    public async Task FrozenPrivateReferencesSurviveSourceInventoryChangesAndUnchangedHeaderWrites()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var plan = Batch("frozen", scopes);
        plan.Targets.Single().AssetKeys = ["opaque-frozen-asset"];
        await fixture.Store.WriteAsync(plan);
        var probe = scopes[0] with { Key = "independent-root", Aliases = [], Sources = [], Leaves = [], AssetKeys = [] };
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(1, (await store.CheckAsync([probe], default)).Length);
        var source = (await fixture.Store.ReadAllAsync<SourceItem>()).Single();
        await fixture.Store.WriteAsync(source with { Files = [new MediaFile("/movies/replaced.mkv", 1000)] });
        plan.Name = "Changed header";
        await fixture.Store.WriteAsync(plan);
        Assert.AreEqual(1, (await store.CheckAsync([probe], default)).Length);
        plan.Status = BatchStatus.Cancelled;
        await fixture.Store.WriteAsync(plan);
        Assert.AreEqual(0, (await store.CheckAsync([probe], default)).Length);
    }

    [TestMethod]
    public async Task GenericCancellationRemovalAndBatchDeletionMaintainCanonicalOwnershipWithoutRevivingTerminalPlans()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var batch = Batch("canonical", scopes, BatchStatus.Ready);
        await fixture.Store.WriteAsync(batch);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision });
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
        await fixture.Store.DeleteAsync<CleanupCancellation>(batch.Id);
        Assert.AreEqual(1, (await store.CheckAsync(scopes, default)).Length);
        batch.Status = BatchStatus.Cancelled;
        await fixture.Store.WriteAsync(batch);
        await fixture.Store.WriteAsync(new CleanupCancellation { Id = batch.Id, Revision = batch.Revision });
        await fixture.Store.DeleteAsync<CleanupCancellation>(batch.Id);
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
        await fixture.Store.WriteAsync(Batch("other", scopes));
        await fixture.Store.DeleteAsync<CleanupBatch>("other");
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default)).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SourceQualifiedPhysicalReferenceSurvivesMappingChangeAndUnavailableOriginalSource(bool legacyCatchUp)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var connection = fixture.Connection("plex") with { SharedMediaGroupId = "asserted-group" };
        await fixture.Store.WriteAsync(connection);
        var source = fixture.Movie("plex", "original", "original");
        await fixture.SeedAsync(source);
        var root = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single().Key;
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var plan = await fixture.Cleanup.CreateAsync("Original physical file", policy, [root], "admin", default);
        if (legacyCatchUp)
        {
            await using var database = new SqliteConnection("Data Source=" + fixture.DatabasePath);
            await database.OpenAsync();
            await using var reset = database.CreateCommand();
            reset.CommandText = "DELETE FROM cleanup_plan_resources WHERE batch=$id AND kind='file' AND key LIKE 'source:%'; " +
                "UPDATE cleanup_plan_index SET ready=0,after_id='',high_id=$id WHERE id=1";
            reset.Parameters.AddWithValue("$id", plan.Id);
            await reset.ExecuteNonQueryAsync();
        }
        var replacement = fixture.Movie("plex", "replacement", "replacement");
        await fixture.Store.CommitAsync([
            ModelJson.Change(source with { Available = false }),
            ModelJson.Change(connection with { StorageRoots = [new("/movies", "new-assertion")] }),
            ModelJson.Change(replacement)]);
        await fixture.Catalog.ReconcileAsync(default);
        if (legacyCatchUp)
        {
            Assert.IsTrue(await fixture.Ownership.CatchUpAsync(25, default));
        }
        var currentRoot = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single().Key;
        var candidate = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [currentRoot], default)).Single();
        Assert.IsFalse(candidate.Eligible);
        Assert.AreEqual(plan.Id, candidate.ActivePlan!.OwningPlanId);
        var metadata = await ReportingCleanupOwnershipForTestAsync(fixture, [currentRoot]);
        Assert.AreEqual(plan.Id, metadata[currentRoot].OwningPlanId);
        var discovery = await new SqliteTvDiscoveryQueries(fixture.DatabasePath).ReadAsync("movies", new() { PageSize = 25 }, policy, default);
        Assert.AreEqual(0L, discovery.TotalCount);
        await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Same physical path", policy, [currentRoot], "admin", default));
        Assert.AreEqual(1, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IdenticalPathsOnUnrelatedServersOnlyConflictWithReviewedSharedStorage(bool sharedStorage)
    {
        await using var fixture = new TestFixture();
        await fixture.InitializeAsync();
        var first = fixture.Connection("first") with
        {
            ServerIdentity = "server-first",
            StorageRoots = sharedStorage ? [new("/movies", "reviewed-shared-storage")] : []
        };
        await fixture.Store.WriteAsync(first);
        var original = fixture.Movie(first.Id, "original", "original");
        await fixture.SeedAsync(original);
        var root = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single().Key;
        var policy = new CleanupPolicy { IncludeNeverPlayed = true };
        var owner = await fixture.Cleanup.CreateAsync("First server", policy, [root], "admin", default);
        var second = fixture.Connection("second") with
        {
            ServerIdentity = "server-second",
            StorageRoots = sharedStorage ? [new("/movies", "reviewed-shared-storage")] : []
        };
        await fixture.Store.WriteAsync(second);
        var independent = fixture.Movie(second.Id, "other", "other");
        await fixture.SeedAsync(original, independent);
        var key = (await fixture.Catalog.ReadCatalogAsync()).Titles.Single(title => title.Sources.Any(source => source.Id == independent.Id)).Key;
        var candidate = (await fixture.Cleanup.PreviewSelectionsAsync(policy, [key], default)).Single();
        var metadata = await ReportingCleanupOwnershipForTestAsync(fixture, [key]);
        Assert.AreEqual(!sharedStorage, candidate.Eligible);
        Assert.AreEqual(sharedStorage, metadata.ContainsKey(key));
        if (sharedStorage)
        {
            Assert.AreEqual(owner.Id, candidate.ActivePlan!.OwningPlanId);
            await Assert.ThrowsExceptionAsync<ReportingException>(() => fixture.Cleanup.CreateAsync("Shared storage", policy, [key], "admin", default));
        }
        else
        {
            Assert.IsNull(candidate.ActivePlan);
            await fixture.Cleanup.CreateAsync("Independent server", policy, [key], "admin", default);
        }
        Assert.AreEqual(sharedStorage ? 1 : 2, (await fixture.Store.ReadAllAsync<CleanupBatch>()).Length);
    }

    [TestMethod]
    public async Task CurrentPlanContextExcludesOnlyVerifiedSelfAndStillReportsOtherOwners()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        var first = Batch("first", scopes, BatchStatus.Ready);
        await fixture.Store.WriteAsync(first);
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        Assert.AreEqual(0, (await store.CheckAsync(scopes, default, first)).Length);
        var wrongRevision = first with { Revision = first.Revision + 1 };
        Assert.AreEqual(1, (await store.CheckAsync(scopes, default, wrongRevision)).Length);
        var wrongFrozen = first with { Targets = [first.Targets[0] with { Fingerprint = "changed" }] };
        Assert.AreEqual(1, (await store.CheckAsync(scopes, default, wrongFrozen)).Length);
        await fixture.Store.WriteAsync(Batch("other", scopes));
        var conflicts = await store.CheckAsync(scopes, default, first);
        Assert.AreEqual("other", conflicts.Single().OwningPlanId);
        Assert.AreEqual(1, conflicts.Single().OwnerCount);
    }

    [TestMethod]
    public async Task OwnerDetailsUseBoundedPagesAndRejectStaleContinuation()
    {
        await using var fixture = new TestFixture();
        var scopes = await ScopesAsync(fixture);
        await fixture.Store.WriteManyAsync(Enumerable.Range(0, 30).Select(index => Batch($"plan-{index:D2}", scopes)));
        var store = new SqliteCleanupPlanOwnership(fixture.DatabasePath);
        var first = await store.OwnersAsync(scopes[0].Key, new() { PageSize = 25 }, default);
        Assert.AreEqual(25, first.Items.Length);
        Assert.IsTrue(first.HasMore);
        var next = await store.OwnersAsync(scopes[0].Key, new() { PageSize = 25, Cursor = first.NextCursor }, default);
        Assert.AreEqual(5, next.Items.Length);
        Assert.IsFalse(next.HasMore);
        await fixture.Store.WriteAsync(Batch("plan-00", scopes, BatchStatus.Cancelled));
        var error = await Assert.ThrowsExceptionAsync<ReportingException>(() => store.OwnersAsync(scopes[0].Key, new() { Cursor = first.NextCursor }, default));
        Assert.AreEqual(409, error.StatusCode);
    }

    private static async Task<Dictionary<string, CleanupPlanConflict>> ReportingCleanupOwnershipForTestAsync(TestFixture fixture, string[] keys, string[]? libraryIds = null)
    {
        await using var connection = new SqliteConnection("Data Source=" + fixture.DatabasePath);
        await connection.OpenAsync();
        await ReportingDb.ConfigureAsync(connection, default);
        await using var transaction = connection.BeginTransaction(deferred: true);
        return await ReportingCleanupOwnership.ReadAsync(connection, transaction, keys, default, libraryIds);
    }

    internal static CleanupBatch Batch(string id, CatalogTitle[] scopes, BatchStatus status = BatchStatus.Draft) => new()
    {
        Id = id,
        Name = id,
        Revision = 1,
        Status = status,
        CreatedAt = DateTimeOffset.UtcNow,
        Policy = new() { IncludeNeverPlayed = true },
        Targets = [.. scopes.Select(scope => new CleanupTarget
        {
            ItemKey = scope.Key, Title = scope.Title, Fingerprint = scope.Fingerprint, ScopeKind = scope.ScopeKind,
            SeasonNumber = scope.SeasonNumber, EpisodeNumber = scope.EpisodeNumber,
            LibraryIds = scope.LibraryIds, SourceItemIds = scope.Sources.Select(source => source.Id).ToArray(),
            EpisodeSourceItemIds = scope.Leaves.Where(source => source.Kind == MediaKind.Episode).Select(source => source.Id).ToArray(),
            AssetKeys = scope.AssetKeys
        })]
    };

    internal static async Task<CatalogTitle[]> ScopesAsync(TestFixture fixture, int count = 1)
    {
        await fixture.InitializeAsync();
        await fixture.Store.WriteAsync(fixture.Connection("plex"));
        await fixture.SeedAsync(Enumerable.Range(0, count).Select(index => fixture.Movie("plex", index.ToString(), index.ToString()) with
        {
            Files = [new MediaFile($"/movies/{index}/movie-{index}.mkv", 1000)]
        }).ToArray());
        var catalog = await fixture.Catalog.ReadCatalogAsync();
        return catalog.Titles.OrderBy(title => title.Key).Select(title => CleanupScopes.Resolve(catalog, title.Key)).ToArray();
    }
}
