# Application API

These are HTTP resources. The [user guide](user-guide.md) maps the actual sidebar pages and Settings tabs.

Base path: `/api/v1`. JSON uses camelCase properties and string enums. JSON API responses are non-cacheable. Successful authenticated artwork responses are the exception: they use a private one-day browser cache and support ETag/Last-Modified revalidation. Application error bodies have an `error` string and, for an unexpected failure, a `traceId`. A missing API route or unsupported URL version returns 404 JSON from the application's API fallback. The frontend also understands ASP.NET Core problem details (`type`, `title`, `status`, `detail`).

## Versioning and routing

The host uses [`Asp.Versioning.Mvc`](https://github.com/dotnet/aspnet-api-versioning) with MVC integration and a URL-segment version reader. Controllers declare `[ApiVersion("1.0")]` and an explicit resource prefix, such as `[Route("api/v{version:apiVersion}/library")]`; action routes are relative, such as `[HttpGet]` and `[HttpGet("{key}/watchers")]`. Explicit resource names keep public URLs stable when controller classes are renamed. Data API controllers inherit `[ApiController]` and `ControllerBase` through the shared authenticated controller base. The explicitly anonymous health and startup controllers use plain `ControllerBase` so routing can safely short-circuit cookie validation.

Version `1.0` can be requested as `/api/v1` or `/api/v1.0`. Responses advertise `api-supported-versions: 1.0`. The version must be present in the URL; query strings and headers do not select another version, and legacy `/api/...` URLs are not aliases. Unsupported URL versions return 404 and do not execute the requested action. The API fallback preserves the application's `{ error }` response shape for these unmatched requests. The frontend uses one URL helper for requests and HTML/CSV download links.

The API contract version is independent of the application's GitVersion release version. `/health` is version-neutral and returns the application's release version. Resource IDs remain strings because imported identities and demo/account IDs are not uniformly integers or GUIDs; the URL version uses the library's `apiVersion` route constraint. Reporting filters and export formats remain query parameters.

All table paths below are relative to `/api/v1`, except `/health` and `/ready`.

## Startup availability

HTTP listening does not await long database/index preparation or recovery. An owned, cancellable hosted job runs Identity schema/roles, reporting storage (including schema, reporting indexes, person lookups and TV indexes), optional demo preparation, then sync-history, cleanup, report-delivery and readiness-notification recovery in that order. It does not dispatch provider operations or send mail. The normal operation worker and its queue remain closed until every step commits successfully; initial provider sync is not a readiness prerequisite.

Public `GET /startup` always returns 200 with `{status,phase,message,identityReady,ready,completedSteps,totalSteps,elapsedMilliseconds,phaseElapsedMilliseconds,errorCode}`. Status is `pending`, `running`, `ready`, `failed` or `cancelled`. Phase identifiers and messages are fixed application labels. Step counts describe preparation steps, never catalog size or a predicted percentage. No paths, SQL, user/connection names, raw errors or credentials are returned. Responses are `no-store`.

`GET /health` remains a database-free liveness/version response. `GET /ready` returns the startup snapshot with 200 only when `ready=true`; pending, failed and cancelled states return 503 with `Retry-After`. Shell/static, health, readiness and startup endpoints bypass cookie validation even when a request includes an existing session cookie. Other endpoints default to full readiness and return bounded 503 JSON `{error,code,startup}` before authentication, controller activation, body effects or CSRF processing. Codes are `initializing`, `initialization_failed` or `initialization_cancelled`. Once admitted, normal authentication, rate limits, authorization and antiforgery remain unchanged. GET/HEAD data routes are not exemptions.

Only the explicit Identity-only auth endpoints open after `identityReady=true`. During reporting preparation, `/auth/session` returns `personLinkPending:true` and `personId:null`, meaning enrichment has not run rather than the account being unlinked. Refresh the session after full readiness to obtain canonical person aliases. Sign-in/setup/logout do not grant access to reporting or operations early.

Failure/cancellation keeps the listener and public progress available, closes dependent work and never replays interrupted deletion/monitoring or uncertain sends. There is no preparation-retry endpoint. Client Check again only rereads status. Phase start/completion/elapsed logs identify the slow stage; unexpected failures use sanitized exception snapshots. Shutdown cancels the owned work, including long native SQLite initialization statements. Existing TV marker/revision reuse is unchanged.

## Authentication

Call `GET /auth/session` to obtain `setupRequired`, authentication/role information and `csrf`. The endpoint sets the antiforgery cookie. Every POST, PUT and DELETE sends `X-CSRF-TOKEN: <csrf>` with the same cookie jar. Fetch a fresh token after setup/login because the authenticated identity changes. Session cookies are HttpOnly and SameSite Strict.

First-run setup accepts the chosen username and password and signs in the new administrator. Account creation is serialized; once any local account exists, further setup requests return 409. The first visitor to complete setup becomes the administrator, so finish setup before sharing the installation. No separate setup credential is required.

| Method and route | Access | Purpose |
| --- | --- | --- |
| GET `/health` (outside API versioning) | Public | Runtime liveness, status and application release version |
| GET `/ready` (outside API versioning) | Public | Operational readiness; 503 until preparation/recovery commit |
| GET `/startup` | Public | Database-free preparation status, phase and safe failure code |
| GET `/auth/session` | Public | Session/setup state and antiforgery token |
| POST `/auth/setup` | Public during first run, rate limited | `{username,password}`; create and sign in the first admin |
| POST `/auth/login` | Public, rate limited | `{username,password}` |
| POST `/auth/logout` | Signed in | End session |

## Reporting

| Method and route | Access | Purpose |
| --- | --- | --- |
| GET `/dashboard?days=30` | Signed in | Period totals, activity timeline, top titles; named community stats for admins; own profile for viewers |
| GET `/library` | Signed in | Bounded title metrics; `search`, `kind`, `sort`, `days`, `cursor`, `pageSize` |
| GET / HEAD `/artwork/{key}?v={hash}` | Signed in, with image access | Locally cached poster/avatar; private browser cache, ETag and Last-Modified; unavailable or unauthorized images are not cached |
| GET `/library/{key}/watchers?days=30` | Admin | Bounded named per-person title metrics, with native records/counters separate |
| GET `/library/{key}/sources/{connectionId}/files` | Admin | Bounded file inventory, loaded only when requested |
| GET `/people?days=30` | Signed in | Bounded authorized profiles; same controls as `/people/browse` |
| GET `/people/browse` | Signed in | Search and filter authorized people before paging; controls described below |
| GET `/people/choices` | Admin | Bounded searchable profile labels for account linking; no playback aggregation |
| GET `/people/duplicates` | Admin | Cursor-paged email or username profile pairs from indexed metadata; accepts `search`, `cursor`, `pageSize`; includes `email` or `username: {first,second,exact}` as review evidence |
| GET `/people/{id}/activity` | Admin or linked person | Period summary, paged selected watches, reconciled media-server contributions and retained request counts |
| GET `/status` | Signed in | Operation and connection status; detailed errors restricted to admins |
| POST `/sync` | Admin | Queue a full catalog/incremental history refresh; 202 accepted |
| GET `/sync` | Admin | Latest import per connection and cursor-paged history; `connectionId`, `status`, `cursor`, `pageSize` |
| GET `/sync/runs/{id}` | Admin | One retained attempt, counts, title/people previews, coverage notes and remediation |
| POST `/sync/{id}` | Admin | Queue one enabled connection; optional `fullHistory=true` requests every retained Plex history page; 202 accepted |

Omit `days` for all recorded history. `recordedPlays` combines qualified measured sessions (`plays`) with selected nonoverlapping native records (`nativeHistoryPlays`). Unknown duration remains null; provider counters stay separate. Popularity sorts recorded plays followed by applicable all-time provider counters. Other sort values: `least`, `lastPlayed`, `size`, `added`, `title`. `LastPlayedAt` is conservative all-time activity for cleanup even when count metrics are period-filtered. The default browser reporting period of 30 days does not restrict the import archive.

Listings return `{items,hasMore,nextCursor,pageSize}` without exact totals. Page size defaults to 24 and must be 1–100; the UI offers 12, 24, 48 and 96. Pass `nextCursor` with the same search, filters, sort and page size for the next page. Start without a cursor when changing those controls. Cursors expire after seven days; malformed, expired or mismatched cursors return 400. Responses contain at most the requested number of items, selected through indexed SQLite queries. See [listing architecture and practical limits](scalable-listings.md).

Dashboard `topPeople` ranks all visible people by requested-period watch hours, including enabled estimates, before selecting five. Recorded plays break equal-hour ties, followed by applicable provider counters. Unknown duration sorts after known hours, with the same play-count fallback among people whose duration is unknown. Estimate provenance and the ≈ indicator are unchanged.

Title `uniqueViewers` and `GET /library/{key}/watchers` count only canonical people with positive recorded plays (qualified measured/observed sessions or native history records) in the selected period. The watchers query applies this condition before cursor paging; old activity dates, provider counters and sub-threshold sessions alone cannot create zero-play viewer rows. Native records remain visible when watch duration is unknown. Counters, historical dates and measured duration remain available to their separate metrics.

Dashboard responses include `cleanupSummary: {eligibleTitles, estimatedBytes}` for administrators and `null` for viewers. The summary applies the default cleanup policy independently of the reporting period and includes pending keep requests and uncertain deletion outcomes. It avoids a second full cleanup-preview request from Overview; the cleanup screen still uses its own detailed preview.

People responses omit unidentified, unused account stubs while retaining their documents. Unresolved historical profiles with viewing evidence remain visible with an identifier fallback. Accounts include `identityResolved` and `isManaged`; a null email can be expected for managed or removed profiles. Provider directory enrichment repairs earlier blank profiles without replacing administrator edits. Saving a profile marks its name and email as administrator overrides, including an intentionally cleared email.

`GET /people/browse` accepts `search` (up to 300 characters), `platform` (a provider kind), `activity` (`all`, `active`, `inactive`), `sort` (`hours`, `plays`, `name`, `recent`), `days`, `cursor` and `pageSize`. Watch-hour ordering is the default. Search matches reviewed names/emails and linked-account names/emails without regard to case. Platform filtering selects people linked to that platform; each result still includes all their linked platforms' combined metrics. Activity filters use retained plays, title activity or positive watch hours in the reporting period. Ordering is stable and applies before paging. The response adds authorized `platforms` choices to the shared cursor envelope. Both `/people` and `/people/choices` are bounded; administrator selection controls never preload the complete directory.

`GET /people/{id}/activity` accepts `days`, `titleKey`, `sourceItemId`, `mediaServerId`, `cursor` and `pageSize`. It returns `{person,activity:{items,hasMore,nextCursor,pageSize},sources,requestCounts}`. Omitting `days` includes all retained history; the person dialog defaults to this independently of the directory's reporting period. Watch history contains selected native/measured/observed records with original session-start or native viewed-at dates, safe movie/episode labels and duration provenance. Optional canonical `titleKey` and `mediaServerId` filters restrict history rows before paging; the person summary and source totals still describe all titles for the reporting period. Cursors are bound to the person, filters and page size.

`titleKey` identifies a canonical movie or root series. For one exact episode/provider copy, add `sourceItemId`: it resolves an indexed source identity to its exact media server and external item before paging, intersecting every other filter. Missing or mismatched source scope returns an empty page, never broader history. Season/episode numbers are display metadata, not source identities; this endpoint does not promise complete season history or offer a season-number filter. Historical rows without a resolvable current source remain available in broader history without asserting exact current-episode membership.

Shared server-side detail queries can use `IPlaybackScopeQueries.ActivityForSourcesAsync` with an authorized canonical person, required `ListingRequest.TitleKey` and a validated nonempty set of at most 200 exact source IDs. Every source must resolve to that title and optional server scope; invalid membership is rejected. Source IDs are sorted and bound into the cursor, and all source/person/title/server/period constraints apply before paging. Complete season membership, authorization and the hierarchy endpoint belong to the caller; this query never derives a season from display numbering or from records on the current page.

Each activity row includes nullable `titleKey`, `sourceItemId`, `seasonNumber`, `episodeNumber` and `progressPercent`, plus `mediaServerConnectionId`. `sourceItemId` identifies an exact available source; unavailable or missing sources return null even when historical metadata still supplies display labels and numbering. Season zero means Specials; missing numbering stays null. No episode is inferred from series totals or provider counters. `progressPercent` is captured event evidence, not current resume position or a runtime estimate; `qualified` only indicates the measured-duration threshold and does not establish completion. Repeat plays remain distinct rows after cross-provider overlap selection. Native Plex records remain available when no richer overlapping record exists, even within Tautulli's queried coverage window.

Records below the qualified-play threshold can appear in history without increasing recorded plays. Mutable counters and server-wide totals never create individual watch rows. Sources group contributions by media server; Tautulli enriches its associated Plex source after overlap selection. Separately reported Plex totals remain explicitly all-time/all-library references. Seerr request counts cover all retained requests per linked connection. Viewer access is restricted to the local account's canonical person, configured connection names are redacted, and other person identifiers return 404.

## Administration

| Method and route | Purpose |
| --- | --- |
| GET/PUT `/settings` | Reporting, AI and SMTP preferences; blank key/password updates preserve saved secrets |
| GET `/connections` | Redacted connection DTOs |
| PUT `/connections/{id}` | Configure/probe a connection, libraries, shared-media membership, advanced roots, optional history coverage and deletion controls |
| POST `/connections/{id}/probe` | Identity/version and available libraries |
| DELETE `/connections/{id}` | Disable connection and deletion; retain provenance |
| POST `/connections/plex/setup` | `{connectionId}`; start Plex-hosted authorization and return `{id,authorizationUrl,expiresAt}` |
| POST `/connections/plex/setup/{id}/status` | Poll the administrator's attempt; `waiting` or `ready` and owned server/address choices |
| POST `/connections/plex/setup/{id}/server` | `{serverId}`; find a reachable advertised address, verify server identity and return libraries |
| DELETE `/connections/plex/setup/{id}` | Discard temporary authorization credentials; idempotent |
| PUT `/people/{id}` | Name/email/report preferences and explicitly confirmed library access |
| POST `/people/{id}/merge` | `{targetPersonId,matchingEmail?,matchingUsername?:{first,second,exact}}`; atomic reviewed merge; rechecks supplied email or username evidence before combining |
| POST `/people/duplicates/{id}/keep-separate` | `{targetPersonId,email}` or `{targetPersonId,username:{first,second,exact}}`; rechecks the displayed evidence and dismisses that profile pair across future imports |
| PUT `/external-users/{id}/person` | `{personId}`; reviewed external account link |
| GET `/external-users` | Cursor-paged searchable external account choices with canonical profile destinations |
| GET `/accounts` | Cursor-paged redacted local accounts |
| PUT `/accounts/{id}` | Username/password/role/person/disabled; protect the last enabled admin |
| GET `/audit` | Cursor-paged searchable audit records |

These routes require admin authorization. Library entitlements use `connectionId:libraryId`; an explicitly configured `*` grants report access to all libraries.

Connection saves accept `sharedMediaConnectionIds`, the other Plex/Jellyfin connections reviewed as sharing these assets. An empty array removes the current membership; omission preserves it. Saving updates affected peers and the audit atomically. Responses expose `sharedMediaGroupId` for deriving the members of the shared set. Invalid, self or non-media-server choices return 400 without changing peers. Sharing uses filename/extension within the same movie or numbered episode, with size/ambiguity checks; it does not associate people or alter playback evidence. Group changes refresh the metadata indexes and change file fingerprints used by approved cleanup batches.

Duplicate suggestions compare valid normalized emails and exact or conservatively similar usernames on profiles and canonical linked accounts. Username matching ignores case, spaces, dots, underscores and hyphens, permits one typo from five characters or two from ten, and never automatically combines profiles. A match is a review suggestion, not proof of identity across independent services. The merge destination retains its personal settings, consent and entitlements. Account links and retained aliases update in the same transaction as the audit record. Merged profiles or changed matching emails or usernames produce 409; refresh suggestions before reviewing again. Dismissals apply to the profile pair and survive imports, including emails arriving later. Explicit account adjustments also survive imports. Moving a person's final account through the link route retains the empty source as a merge alias.

In the frontend, these actions are under **People → Possible duplicate profiles**, visible to administrators when suggestions exist or the check needs attention. `/api/v1/people/duplicates` is a JSON endpoint, not a separate sidebar page. Media-file sharing is configured under **Settings → Connections → Configure → Shared media connections**.

Connection `name` is optional and nullable. Blank names receive the first available platform name (`Plex`, `Plex 2`, …), reserving names case-insensitively even for disabled connections. Updates exclude their own connection ID; custom names are trimmed and preserved.

After Plex authorization, save a connection with `plexSetupId` and `plexServerId` in place of `secret`. The attempt is tied to the local administrator and connection ID, expires within ten minutes, and is consumed only after a successful save. Requests cannot combine a setup credential with a manual secret. Only owned servers are offered; the final URL must identify the selected server. The browser never receives an account token or resource token. A manually entered reachable Base URL may be used with the selected credential when address discovery fails. Expired, replaced or foreign attempts return 410.

Sync records distinguish `queued`, `running`, `succeeded`, `failed`, `interrupted` and `cancelled`. Stages are `queued`, `reading`, `preparing`, `saving` and `completed`. Counts describe upserted source records, not newly added plays or viewers. Summaries omit preview arrays; the detail route returns up to 100 titles and 100 people without explicit email, credential or file-path fields. Queries enforce `Reporting__SyncHistoryRetentionDays` (default 30); expired details return 404. Retention deletes only `SyncRun` diagnostics.

New failures include an administrator-only `technicalDetails` transcript (at most 16,384 characters): exception messages and causes, HTTP/socket codes and method stack traces. Credentials, URL query strings and fragments are redacted before storage and logging; request/response bodies and headers are not collected. Application warning logs include the same transcript and import ID for correlation. History and connection summaries omit the transcript; `GET /sync/runs/{id}` returns it on demand. Older failures have `technicalDetails: null` because their exceptions were not retained. This field expires with its sync record under the existing retention policy. See [sync failure details](sync-diagnostics.md).

Plex runs include `historyScope` (`all-retained` or `incremental`) and an optional `historySince` floor. Initial imports and `POST /sync/{id}?fullHistory=true` omit the floor; subsequent imports overlap the last successful sync by two days. Full rescans use the `full-history` trigger, upsert stable event keys and preserve the earlier cursor on failure. The full-history option is restricted to Plex; invalid flags or unsupported providers return 400. Historical diagnostic records without these fields have unknown scope.

`GET /status` includes `syncRunning`, `syncQueued`, `activeConnection`, `syncFailureCount` and `lastSuccessfulSync`. Connection names and detailed failures in these additions are restricted to administrators. They let clients show queued work immediately and distinguish imports from other background jobs.

## Preservation and cleanup

| Method and route | Purpose |
| --- | --- |
| GET `/exceptions` | Cursor-paged stored title and metadata exceptions |
| PUT/DELETE `/exceptions/{id}` | Save/remove a reviewed exception |
| GET `/exceptions/vocabulary` | Imported genres, tags, collections, ratings and library IDs |
| POST `/exceptions/preview` | `{rule}`; validate and list current matches |
| POST `/exceptions/ai-draft` | `{prompt}`; validated proposal, explanation, unresolved terms and current matches; no persistence |
| POST `/cleanup/preview` | `CleanupPolicy` body and listing query parameters; cursor-paged eligibility and blocking reasons. `includeSeriesParents=true` also retains ineligible series parents for child discovery before paging; it leaves their eligibility and captured policy unchanged and does not reveal other blocked rows unless `showBlocked=true`. |
| POST `/cleanup/selections/preview` | `{policy,itemKeys}` returns the selected scopes with eligibility, reasons, warnings, ownership and fingerprints |
| GET `/cleanup/ownership/plans` | List active owners for `itemKey` and optional `libraryIds`, with cursor paging |
| GET/POST `/cleanup/batches` | List plans (`activity=active/history/ready/cancelled/completed/issues`, optional `summaries=true`) or create `{name,policy,itemKeys,scopeFingerprints}`. Finite TV selections require fingerprints keyed by item key. |
| GET `/cleanup/batches/{id}/targets` | Page through targets for the specified `revision` and optional `version` |
| GET `/cleanup/summary` | Exact server totals across all pages/searches, notice defaults and SMTP availability |
| POST `/cleanup/batches/{id}/prepare-notices` | `{expectedRevision,noticeDays:0..365,requireNotices:true/false,notifyByEmail:true/false,readyEmail:""}` captures notice consent and validates the current requirement. A readiness email requires a recipient and SMTP. |
| POST `/cleanup/batches/{id}/notices` | `{confirmation:"NOTICES SENT"}`; explicit external delivery confirmation starts the captured wait |
| POST `/cleanup/batches/{id}/review` | `{expectedRevision,lastSeenGeneration?,refresh}` returns HTTP 202 and the preparation status. Use `refresh:false` to open and `true` to request fresh checks. |
| GET `/cleanup/batches/{id}/review/status` | Poll the status URL from `Location` for progress, current revision, generation, expiration, `canConfirm` and the one-use `reviewId` |
| GET `/cleanup/batches/{id}/review/items` | Review selected titles and eligibility for the completed generation |
| GET `/cleanup/batches/{id}/review/items/{itemPosition}/episodes` | Page through the captured episode labels for this title |
| GET `/cleanup/batches/{id}/review/items/{itemPosition}/actions` | Page through proposed provider operations |
| GET `/cleanup/batches/{id}/review/items/{itemPosition}/actions/{actionPosition}/files` | Page through the exact files for an operation |
| POST `/cleanup/batches/{id}/execute` | `{reviewId,confirmation:"DELETE MEDIA"}` consumes a current review once. HTTP 202 acknowledges the queue request. Track the outcome in the plan and its targets. |
| POST `/cleanup/batches/{id}/cancel` | Durably cancel pre-execution plans or request stopping remaining work; an in-flight operation may finish |
| POST `/cleanup/batches/{id}/ready-email/retry` | `{confirmation:"RESEND EMAIL"}`; explicit retry after checking a failed/uncertain readiness email |
| POST `/cleanup/batches/{id}/targets/{key}/resolve` | `{confirmation:"VERIFIED OUTCOME",filesDeleted:true/false}`; independent verification of a file outcome |
| POST `/cleanup/batches/{id}/targets/{key}/actions/{index}/resolve` | Same body; record whether one uncertain monitoring/deletion operation was applied, without replay |

With `summaries=true`, `targets` stays empty. Single-title headers include `singleTargetTitle`. Completed single-title plans expose `singleTargetIssue` for a skipped, failed or uncertain result. The fields are null for multi-title plans. Load `/targets` for full records, provider actions and verification details.

Use `revision=batchRevision` and `generation=completedGeneration` from status for **every** review page. Provide optional `cursor` and `pageSize` (default 25). Only confirm when `canConfirm` is true and after reviewing the full scope. A previous generation may remain readable during refresh. Stale, provisional, expired and consumed reviews cannot authorize deletion. Reviews expire after at most 15 minutes. When a new review is required, discard old cursors and confirmation text.

Preparation reads local evidence for the selected titles and checks the affected servers. Execution verifies each target against the provider before submitting its operations. Neither step starts a full sync. Keep ordinary media imports current.

All of these are admin routes. Policies include `inactiveDays`, `minimumAgeDays`, `includeNeverPlayed`, `neverPlayedAgeDays`, nullable `maximumPlays`/`minimumSizeBytes`, `libraryIds` and `kinds` (`movie`, `series`). Confirmed history, protections and current provider checks always apply. The app never accepts arbitrary file paths for deletion.

## Notices and keep requests

| Method and route | Access | Purpose |
| --- | --- | --- |
| GET `/reports` | Signed in | Personalized notices for active Notices/Waiting/Ready plans, entitlement-filtered |
| GET `/reports/{batchId}/{personId}/export?format=html/csv` | Admin or same person | Download report; viewers require an active published plan |
| GET `/reports/{id}/preview` | Admin | Personalized previews, including drafts |
| POST `/reports/{id}/send` | Admin | Queue the notice-stage plan’s captured personalized notices; SMTP configured; disabled in demo |
| POST `/reports/deliveries/{id}/retry` | Admin | `{confirmation:"RESEND NOTICE"}`; explicit failed/verified-uncertain retry, never an accepted notice |
| GET `/reports/deliveries` | Admin | Redacted queued/accepted/uncertain delivery statuses |
| GET `/keep-requests` | Signed in | All requests for admins, own requests for viewers |
| POST `/keep-requests` | Signed in, person linked | `{batchId,itemKey,reason}` for an item in an active published plan the person can access |
| POST `/keep-requests/{id}/decision` | Admin | `{decision:"accepted"/"declined"}`; accepting creates an exception |

The report has two arrays, `requested` and `other`, and warnings when request links or access are incomplete. Pending keep requests block deletion. Preparing notices and queuing email do not authorize media operations; execution requires a separate final confirmation.

Cleanup notice completion and readiness are independent of deletion authorization. The selected wait begins only after actual notice completion; expiry never queues media operations. Cancelled plans are removed from active listings immediately through their durable stop request, even while the shared operation gate is busy. Readiness emails have a distinct purpose/outbox and cannot satisfy removal-notice obligations.

TV hierarchy uses canonical root keys and opaque finite scope keys. GET `/tv/{key}/seasons` and GET `/tv/{key}/seasons/{season}/episodes` support the standard bounded listing query; `season=unknown` is separate from Specials `0`. Admin POST variants ending `/preview` accept `CleanupPolicy` and return leaf-based eligibility, complete membership (when certifiable), episode/source identities and inventory digests. No child/page load changes selection. A finite draft supplies `scopeFingerprints` alongside `itemKeys`; missing or changed observed inventory is rejected. Whole-title, season and child overlaps are rejected, and at most 200 finite episodes are accepted. The original complete-membership hierarchy and source-array history APIs additionally accept at most 200 exact source items, including server copies; the lightweight indexed browse/history routes below do not inherit that read limit.

Unified discovery uses GET `/tv/discover` or admin POST `/tv/discover/preview` with a captured `CleanupPolicy` body. `view=grouped|movies|series|seasons|episodes` accepts the standard listing query. `season=N|unknown` is an explicit scope filter; omission includes all seasons, `0` is Specials, and `unknown` means missing numbering. It intersects parsed search seasons, root/server/source/library constraints and applies before counts/paging; conflicting explicit and parsed seasons return no matches. `kind=movie|series` filters root kind independently of the direct hit kind: Grouped TV searches still return matching seasons and episodes. Empty Grouped returns movie/series roots; text searches return direct matches plus at most two small parent contexts per hit. `totalCount` counts direct matches, not context rows. Defaults are 12 hits under `titleKey`, 24 globally, maximum 100. No 200-member cap applies to discovery or read aggregates.

Search normalizes case, punctuation, accents and `&`/`and`; show tokens can appear in any order. `season 1`, `S1`, `S01E03`, `s1e3`, `rick and morty season2`, `season1rickandmorty`, global `Season1`, and episode titles resolve indexed scopes before paging. Prefix and bounded single-edit dictionary alternatives aid discovery only; they never create identity links. Queries accept at most 300 characters/24 terms, expand at most 192 dictionary prefixes and 16 typo alternatives per term, and retain every resulting catalog match for cursor paging. Title sorting follows the series-prefixed display name and natural season/episode coordinates; recent/most/least order by retained all-time activity, while displayed activity honors `days`.

Discovery hits contain `key`, `kind`, `rootKey`, nullable numbering, short `title`, series-prefixed `displayTitle`, `root` (navigation only), `item` (actual scoped metrics), `path`, `artwork`, `eligibility`, `canReview`, `canReviewReason`, `episodeCount`, and `sourceCount`. Cursors bind revision, query, explicit season, view, root kind, source/server, period, order, page size, policy and Show ineligible. Ancestor paths do not certify selections or imply all matching children are selected.

`eligibility` separates `policyEligible: true|false|null` and `ownReasons` from `ancestorPolicyEligible` and `ancestorReasons`. Reasons have stable `code`, `message`, `scopeKey`, `kind`, and `title`. Policy-free library reads leave these decisions unknown. With captured policy, known own/ancestor failures are excluded before page/count when `showBlocked=false`; otherwise they remain read-only. Unevaluated/missing facts and inventory/numbering/action-limit failures are distinct from known policy failure. The same pure policy predicates govern direct certification and fresh draft/notice/review/queue/execution checks. A new ancestor policy failure blocks descendants even when their finite file fingerprint has not changed. Unknown or over-200 broad operation proof does not by itself block independently verified children.

GET `/tv/{rootKey}/scopes/{scopeKey}/overview` returns `{scope,item,parents,artwork,capabilities}`. Root keys work for movies and series; season/episode keys resolve exact indexed membership or return 404, never root metric fallback. `item.key` equals the requested scope. Overview aggregates all imported members, including seasons larger than 200, deduplicates physical assets, and intersects optional server/source controls. Parent counters and durations are never allocated to children. Child preserve/keep capabilities are false.

Lazy admin GET siblings `/viewers`, `/files`, and `/requesters` return bounded cursor pages; files additionally accept `connectionId` and `sourceItemId` intersections. A file item contains `sourceItemId`, `connectionId`, `libraryId`, nullable numbering, opaque `assetIdentity`, and `file` (the existing private file DTO). Viewer names/files/requesters remain admin-only; overview redacts sources and capabilities for viewers, and scoped history retains self-only authorization. `/requesters` preserves the existing `MediaRequesterReport` envelope and root provenance, filtering explicit retained season membership before paging. An episode receives related season-request context, never episode attribution; unknown/unrelated requests remain at the parent.

Artwork candidates contain only authorized local proxy `url`, opaque `key`/`assetIdentity`, `originScopeKey`, `kind`, and `isInherited`, with `hasDistinctOwn` separately stated. At most six candidates follow episode → season → series or season → series precedence. Grouped seasons use only proven distinct own assets; missing/inherited season art stays blank. Private `SourceItem.seasonExternalId` and `seasonPoster` retain provider container provenance alongside `poster`. Plex parent metadata and Jellyfin season metadata supply references without image downloads. GET of an authorized image lazily populates the existing validated cache with bounded concurrency; HEAD does not fetch remote images. Initialization and browse never download them. The metadata-only derived index is prepared in the supervised reporting/tv-index phase before FullReady and reused with one warm readiness read and unchanged revision.

Whole-root selection uses admin POST `/cleanup/selections/preview` with `{policy,itemKeys}` and returns `{items:[{item,eligible,reasons,warnings,eligibility,fingerprint}]}`. It preserves existing whole-movie/series action semantics; the 1–200 submitted-key bound is not a whole-series episode cap. Finite child selection still uses the revision-bound scope preview below.

For lightweight grouped expansion and global flat views, GET `/tv/browse` accepts `view=seasons|episodes`, optional canonical `titleKey`, optional `season` (nonnegative integer or `unknown`), `search`, `sort`, `days`, `pageSize` and `cursor`. An omitted season includes all seasons; `0` remains Specials and `unknown` means missing numbering. Defaults are 12 rows with a root filter and 24 globally, with supported page sizes 1–100. Browsing and history may continue beyond 200 items. `sort=title` orders by root title and numeric coordinates; `recent` means latest retained activity, and `most`/`least` mean all-time recorded plays. Visible activity facts still honor `days`. Search uses indexed current TV metadata, including episode names within season searches.

The response is `{items,totalCount,hasMore,nextCursor,pageSize,revision}`. Each row contains `key`, `kind` (`season` or `episode`), `rootKey`, `rootTitle`, nullable `rootYear`, canonical `rootItem`, nullable season/episode numbering, `episodeCount`, `sourceCount`, `numberingKnown`, `canReview`, nullable `canReviewReason`, `reviewRequired:true`, `eligible:null` (or false for a known policy exclusion in preview), structured `eligibility` and a scoped `item` summary. Counts describe current matching metadata after captured-policy visibility filters, not deletion authorization. Rows contain no descendant identities, inventory digests or asset lists; scoped `item.sources` is empty. Administrator `rootItem.sources` retains basic root descriptors for deferred details with empty file inventories, while viewers retain normal source redaction. `canReviewReason` is `numbering-unavailable` or `selection-limit`; a reviewable row is not already eligible.

Admin POST `/tv/browse/preview` uses the same query and a `CleanupPolicy` body to scope cleanup/library discovery without eager certification. Cleanup remains all-history. Cursors bind the view, root, season, search, sort, period, page size, policy and opaque reporting revision. Relevant catalog, evidence or policy changes invalidate them with 409 and a reload message. The transactionally maintained derived catalog is initialized once and reused across unchanged startup without rereading raw history or changing its revision. A display refresh never changes a frozen selection.

Only an explicit selection requests admin POST `/tv/{rootKey}/scopes/{scopeKey}/preview?revision=...` with the captured `CleanupPolicy`. It returns the existing complete hierarchy-node shape plus `revision`, with actual eligibility, finite source membership and inventory digests. Revision validation and certification share one read transaction. Changed revisions, unknown numbering or oversized finite scopes are rejected; a valid but ineligible scope returns its actual reasons. This read authorizes no provider effects and does not replace fresh draft validation or final operation review.

GET `/tv/{rootKey}/scopes/{scopeKey}/sources` returns a standard cursor page of deferred source-copy choices: `sourceItemId`, `connectionId`, `connectionName`, `provider`, `libraryId`, `libraryName`, `title` and nullable numbering. Viewers see a provider label in place of the configured connection name. It returns no files, hashes or certification. GET `/tv/{rootKey}/scopes/{scopeKey}/history/{personId}` returns a standard activity cursor page, accepting `days`, `mediaServerId`, optional exact `sourceItemId`, `pageSize` and `cursor`. It intersects current indexed scope membership, canonical root, selected server/copy and authorized person before paging. Known exact source evidence remains accessible for unknown-numbered episodes; other-person requests remain forbidden for viewers. These read pages have no 200-item membership cap and do not call selection preview. Unavailable or unidentified historical records remain accessible through broader root/person history.

The original grouped routes remain supported. GET `/tv/{key}/seasons/{season}/history/{personId}?episode=N` resolves the complete actual source membership and intersects authorized person/root/server/source/window filters before cursor paging. Invalid, unresolved or over-200 source scopes are rejected. A changed membership invalidates the cursor. Historical records without known season/episode mapping remain in root series history rather than being invented into a child scope.

Final operation stamps include exact episode IDs/files/version grouping, source libraries/server destinations and selective Sonarr episode/file mapping. Fresh Plex row/container section evidence and Jellyfin actual library descendant membership must be verified before any remote effect. Only confirmed affected leaves are retired; parent/siblings and retained viewing history survive partial work. The existing notice/wait/ready/final-confirmation/cancellation/uncertain-outcome contracts apply to every scope.
