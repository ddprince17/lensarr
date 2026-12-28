using DavidHome.Lensarr.Contracts;
using DavidHome.Lensarr.Core;
using DavidHome.Lensarr.Models;
using DavidHome.Lensarr.Integrations.Plex;
using DavidHome.Lensarr.PlexSetup;
using DavidHome.Lensarr.Security;
using DavidHome.Lensarr.Storage.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;

namespace DavidHome.Lensarr.Tests;

internal sealed class TestFixture : IAsyncDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), "library-tests-" + Guid.NewGuid().ToString("N"));
    internal string DatabasePath => Path.Combine(path, "tests.db");
    public SqliteDocumentListing Listings { get; }
    public SqliteReportingQueries Queries { get; }
    public SqlitePublicNoticeQueries NoticeQueries { get; }
    public INoticeProtection NoticeProtection { get; }
    public PublicNoticeService PublicNotices { get; }
    public IKeepRequestStore KeepRequests => new SqliteKeepRequestStore(DatabasePath, Clock, NoticeChanges);
    public KeepDecisionService KeepDecisions => new(Store, KeepRequests, Gate, Coordinator);
    public PublicNoticeKeepService PublicKeeps => new(Store, NoticeQueries, Gate, Coordinator, Clock, KeepRequests);
    public NoticeChangeSignal NoticeChanges { get; } = new();
    public SqlitePersonDuplicateQueries DuplicateQueries { get; }
    public PersonDuplicateService Duplicates { get; }
    public SqliteReportingStore Store { get; }
    public OperationGate Gate { get; } = new();
    public CleanupCoordinator Coordinator { get; } = new();
    public TimeProvider Clock { get; }
    public ICleanupPlanOwnership Ownership => new SqliteCleanupPlanOwnership(DatabasePath, Clock);
    public SqliteCleanupReviewStore CleanupReviews => new(DatabasePath, Clock, NoticeChanges);
    public CleanupReviewPreparationService ReviewPreparation => new(CleanupReviews, Sync, Cleanup, Clock);
    public CleanupWorkflowService Workflow { get; }
    public CleanupLifecycleService Lifecycle { get; }
    private IdentityFixture? identity;
    public IdentityFixture Authentication => identity ??= new(Path.Combine(path, "identity.db"), Store);
    public LibraryAccessService LibraryAccess => new(Store, new SqliteLibraryAccessQueries(DatabasePath), Clock, new(false), Gate);
    public CurrentPersonService CurrentPerson => new(Store, Authentication.Users);
    public CatalogService Catalog { get; }
    public AnalyticsService Analytics { get; } = new();
    public FakeConnector Plex { get; } = new(ProviderKind.Plex);
    public FakeConnector Jellyfin { get; } = new(ProviderKind.Jellyfin);
    public FakeConnector Sonarr { get; } = new(ProviderKind.Sonarr);
    public FakeConnector Radarr { get; } = new(ProviderKind.Radarr);
    public FakeConnector Tautulli { get; } = new(ProviderKind.Tautulli);
    public SyncService Sync { get; }
    public SyncStatus SyncStatus { get; } = new();
    public SqliteSyncHistoryStore HistoryStore { get; }
    public SyncHistoryService History { get; }
    public ExceptionDiagnostics Diagnostics { get; }
    internal RecordingLogger<ExceptionDiagnostics> DiagnosticsLogger { get; } = new();
    internal RecordingLogger<SyncService> SamplingLogger { get; } = new();
    internal RecordingLogger<ReportService> ReportLogger { get; } = new();
    internal RecordingLogger<CleanupService> CleanupLogger { get; } = new();
    internal RecordingLogger<SyncHistoryService> SyncLogger { get; } = new();
    public CleanupService Cleanup { get; }
    public ReportService Reports { get; }
    public PlexSetupService PlexSetup { get; }
    private readonly MemoryCache setupCache = new(new MemoryCacheOptions());
    private readonly HttpClient accountClient = new(new ResponseHandler(_ => "{}")) { BaseAddress = new Uri("https://plex.tv/api/v2/") };
    public FakeSender Sender { get; } = new();
    public FakeReportRenderer Renderer { get; } = new();
    public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;

    public TestFixture(TimeProvider? clock = null, int retentionDays = 30, string? applicationUrl = "https://local.test", int emailItemLimit = 10, INoticeProtection? noticeProtection = null, SmtpDeliveryOptions? smtpDelivery = null)
    {
        Clock = clock ?? TimeProvider.System;
        NoticeProtection = noticeProtection ?? new NoticeProtection(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), NullLogger<NoticeProtection>.Instance);
        Now = Clock.GetUtcNow();
        Listings = new SqliteDocumentListing(Path.Combine(path, "tests.db"));
        Queries = new SqliteReportingQueries(Path.Combine(path, "tests.db"));
        DuplicateQueries = new SqlitePersonDuplicateQueries(Path.Combine(path, "tests.db"));
        Store = new SqliteReportingStore(Path.Combine(path, "tests.db"), noticeChanges: NoticeChanges);
        NoticeQueries = new SqlitePublicNoticeQueries(Path.Combine(path, "tests.db"));
        PublicNotices = new PublicNoticeService(NoticeQueries, NoticeProtection, Clock);
        Catalog = new CatalogService(Store);
        Duplicates = new PersonDuplicateService(Store, Gate);
        var runtime = new ReportingRuntime(false, retentionDays, applicationUrl, emailItemLimit)
        {
            SmtpDelivery = smtpDelivery ?? new() { MinimumIntervalSeconds = 0 }
        };
        HistoryStore = new SqliteSyncHistoryStore(Path.Combine(path, "tests.db"));
        Diagnostics = new ExceptionDiagnostics(Store, new PlainSecrets(), DiagnosticsLogger);
        History = new SyncHistoryService(Store, HistoryStore, runtime, clock ?? TimeProvider.System, SyncLogger, Diagnostics);
        Sync = new SyncService(Store, Catalog, Gate, [Plex, Jellyfin, Tautulli, Sonarr, Radarr], runtime, SyncStatus, History, SamplingLogger, Diagnostics, clock: Clock);
        Cleanup = new CleanupService(Store, Catalog, Analytics, Sync, Gate, runtime, CleanupLogger, Diagnostics, Coordinator, Clock, CleanupReviews, Ownership);
        Workflow = new CleanupWorkflowService(Store, Cleanup, CleanupReviews, Gate, Coordinator, Clock);
        Lifecycle = new CleanupLifecycleService(Store, Gate, Coordinator, Cleanup, Clock,
            new ReadinessDeliveryService(Store, new SqliteReadinessOutbox(DatabasePath), Gate, Coordinator, Sender, runtime, Clock,
                new SmtpDispatchLease(Store, Clock, runtime.SmtpDelivery),
                new SmtpDispatchSession(new SmtpDispatchLease(Store, Clock, runtime.SmtpDelivery), Clock, NullLogger<SmtpDispatchSession>.Instance, Diagnostics),
                NullLogger<ReadinessDeliveryService>.Instance, Diagnostics));
        Reports = new ReportService(Store, Catalog, Gate, Sender, Cleanup, Renderer, runtime, ReportLogger, Diagnostics, Workflow, Coordinator, Clock, Queries, PublicNotices, new SqliteNoticeOutbox(DatabasePath, Clock),
            new SmtpDispatchSession(new SmtpDispatchLease(Store, Clock, runtime.SmtpDelivery), Clock, NullLogger<SmtpDispatchSession>.Instance, Diagnostics));
        PlexSetup = new PlexSetupService(new PlexAccountClient(accountClient), new PlexSetupSessions(setupCache, TimeProvider.System),
            new PlainSecrets(), TimeProvider.System, [Plex], NullLogger<PlexSetupService>.Instance, Diagnostics);
    }

    public async Task<CleanupExecutionReview> PrepareCleanupReviewAsync(string id, CancellationToken ct)
    {
        var batch = await Cleanup.RequiredAsync(id, ct);
        if (batch.Status != BatchStatus.Ready || batch.DeleteAfter is null || batch.DeleteAfter > Clock.GetUtcNow())
        {
            throw new ReportingException("Complete notices and the waiting period before the final review.", 409);
        }
        var status = await CleanupReviews.RequestAsync(id, batch.Revision, null, true, Clock.GetUtcNow(), ct);
        for (var attempt = 0; attempt < 25; attempt++)
        {
            var job = await CleanupReviews.TryClaimAsync(Guid.NewGuid().ToString("N"), Clock.GetUtcNow(), Clock.GetUtcNow().AddMinutes(2), ct);
            if (job is null)
            {
                throw new ReportingException("The synthetic review fixture has no due claim.", 409);
            }
            if (!await ReviewPreparation.ProcessAsync(job, ct))
            {
                throw new ReportingException("The review changed while preparing. Request fresh checks.", 409);
            }
            if (job.BatchId == id)
            {
                status = await CleanupReviews.StatusAsync(id, Clock.GetUtcNow(), ct);
                return await CleanupReviews.ManifestAsync(id, status.ReviewId!, batch.Revision, false, ct);
            }
        }
        throw new InvalidOperationException("Synthetic review fixture exceeded its bounded claim limit.");
    }

    public async Task InitializeAsync()
    {
        await Store.InitializeAsync();
        await Store.WriteAsync(new AppSettings { NoticeDays = 0 });
    }

    public Connection Connection(string id, ProviderKind kind = ProviderKind.Plex) => new()
    {
        Id = id,
        Name = id,
        Kind = kind,
        Enabled = true,
        BaseUrl = "http://local.test",
        DeletionEnabled = true,
        LastSuccessfulSync = Now,
        HistoryReliableSince = Now.AddYears(-5),
        StorageRoots = [new("/movies", "movies"), new("/media/movies", "movies")]
    };

    public SourceItem Movie(string connection, string externalId = "1", string tmdb = "123") => new()
    {
        Id = Identity.For(connection, externalId),
        ConnectionId = connection,
        ExternalId = externalId,
        LibraryId = "movies",
        LibraryName = "Movies",
        Kind = MediaKind.Movie,
        Title = "A film",
        Year = 2020,
        ProviderIds = new()
        {
            ["tmdb"] = tmdb
        },
        Genres = ["Drama"],
        Files = [new("/movies/film/movie.mkv", 1000)],
        SourceAddedAt = Now.AddYears(-3),
        FirstObservedAt = Now.AddYears(-2),
        LastObservedAt = Now
    };

    public async Task SeedAsync(params SourceItem[] sources)
    {
        // Seeding an imported catalog also establishes the server identity. Bare connections
        // used for first-import tests must still start without a previously verified server.
        foreach (var id in sources.Select(source => source.ConnectionId).Distinct())
        {
            if (await Store.ReadAsync<Connection>(id) is { ServerIdentity: null, LastSuccessfulSync: not null, Kind: ProviderKind.Plex or ProviderKind.Jellyfin } connection)
            {
                await Store.WriteAsync(connection with { ServerIdentity = id });
            }
        }
        await Store.WriteManyAsync(sources);
        await Catalog.ReconcileAsync();
    }

    public async Task PrepareExecutionAsync(string id, string actor = "admin", CancellationToken ct = default)
    {
        await Lifecycle.ProcessAsync(ct);
        var review = await PrepareCleanupReviewAsync(id, ct);
        await Workflow.QueueExecutionAsync(id, review.Id, actor, ct);
    }

    public async Task ExecuteReviewedAsync(string id, string actor, CancellationToken ct)
    {
        await PrepareExecutionAsync(id, actor, ct);
        await Cleanup.ExecuteAsync(id, actor, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (identity is not null)
        {
            await identity.DisposeAsync();
        }
        Store.Dispose();
        Gate.Dispose();
        Coordinator.Dispose();
        setupCache.Dispose();
        accountClient.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
        }
        await Task.CompletedTask;
    }
}
