# Lensarr

A self-hosted C# application for understanding and cleaning Plex and Jellyfin libraries. It brings catalog, playback, requests, and people into one workspace, with provenance and explicit treatment of missing history.

**Initial release seed: 0.1.0.** GitVersion calculates published versions from branch and tag history; local builds use `0.0.0-local`. Builds and automated connector fixtures, API checks, and browser workflows are covered. Real-server compatibility must be verified on your installation before enabling deletion; no credentials or production media were used during development.

## What is included

- Movie and whole-series inventory, popularity, viewers, measured hours and optional labeled Plex runtime/Jellyfin activity estimates, completions, source-reported availability dates, and immutable first-observed dates.
- Plex, Jellyfin, Tautulli, and Seerr connections. Jellyfin's optional Playback Reporting plugin adds historical duration. Optional Radarr/Sonarr connections can unmonitor titles before deletion.
- Reviewed person/account matching and personal favourites.
- Compact People cards with name/email/account search, linked-platform and activity filters, sorting, and shared 12/24/48/96-item pages (24 by default). **View activity** provides paged recent watches, duration sources, separately scoped server references, and linked-account/request details.
- Admin cleanup policies for inactivity, age, total plays, size, type, and library; explicit whole-title and finite-episode selections without a fixed count cap.
- Active cleanup plans reserve their exact canonical scopes and physical files. New drafts reject overlapping selections atomically; existing library filters continue to select their actual qualified copies. Completed/cancelled plans release active ownership, while unresolved deletion outcomes remain protected independently. Existing-plan ownership is indexed in bounded background pages; candidates and creation remain blocked with an explicit indexing status until that initial pass completes. Private file claims retain both reviewed storage identities and exact source-qualified references, including unavailable frozen sources. Matching path text on unrelated servers does not establish shared ownership.
- Manual title exceptions, metadata rules, expiration dates, and optional OpenAI-generated rule proposals with a preview before saving.
- Personalized notices with exactly two sections: **Items you requested** and **Other planned items**. SMTP, HTML/CSV exports, notice periods, and authenticated keep requests.
- ASP.NET Core Identity admin/viewer accounts, encrypted connection secrets, CSRF protection, login throttling, audit events, restart recovery, and an isolated demo.
- Lit + TypeScript + Tailwind CSS interface with responsive layouts and a saved System, Light or Dark theme preference. System is the default and follows OS changes, including on the sign-in screen.
- Per-connection sync progress and retained import results, processed records, people, failure guidance and individual retries. The runtime is .NET 10 with SQLite on a persistent volume.

## Run in Docker

Requires Docker Engine on an AMD64 host. Build locally with Compose until the first successful GitHub Actions publication. After publication, use the image below for a stable release or change the tag to `:beta` for a beta release.

```bash
docker run \
  -p 8080:8080 \
  -v lensarr-data:/data \
  ghcr.io/ddprince17/lensarr:latest
```

The container runs in the foreground. Open `http://localhost:8080` and choose your administrator username and password. You are signed in automatically after creating the account. Complete this first-run setup before sharing access with other users. If you change the published port, use that port in the URL.

Alternatively, build from this checkout using the Compose plugin:

```bash
cp .env.example .env
docker compose up --build -d
```

Setup is available only until the first account is created. There are no default production credentials or setup secrets to retrieve.

[ASP.NET Core Identity](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/identity?view=aspnetcore-10.0) manages passwords, sign-in cookies, lockout, roles and session revocation through Microsoft's EF Core SQLite stores. Identity data lives in `identity.db` (`demo-identity.db` in demo mode), alongside the media database and `keys/` in the existing persistent data directory. Authentication does not wait for media-provider imports. Five failed password attempts cause a 15-minute lockout. Administrative password, role and access changes invalidate existing sessions through Identity security-stamp validation.

The [user guide](docs/user-guide.md) lists the exact sidebar labels, administrator-only pages and Settings tabs. Accounts are managed under **Settings → Access & accounts**; audit records are under **Settings → Activity log**.

The container runs as a non-root user. `/data` stores the databases and encryption key ring. **Back up the whole volume**, including `/data/keys`; a database without its keys cannot decrypt saved credentials or session cookies. Stop the container for a consistent volume backup, or use SQLite's backup API. Keep this volume on a local filesystem with reliable file locking. Run one application container per database.

Listings use indexed SQLite queries and playback summaries, with bounded responses and shared Previous/Next navigation. They do not download the complete result set or calculate an exact page count. Preparation runs as an owned background job: the app opens immediately with a Preparing Lensarr screen, and sign-in becomes available once its local Identity database is ready. Reporting and all queued/provider/email operations wait until database preparation and ordered recovery finish. Existing derived indexes are reused; missing indexes are built without discarding playback history or settings. Later imports update the derived indexes transactionally. See [listing architecture and limits](docs/scalable-listings.md).

`/health` reports HTTP liveness and the application version. `/ready` returns 200 only after preparation and recovery complete, otherwise 503. Public `/api/v1/startup` provides safe phase, step and elapsed-time progress without library records or credentials. A failed preparation keeps the shell and status available while dependent operations remain unavailable; check the server logs before restarting. Check again refreshes status and never retries a job or a queued action.

Native runs store state in `Lensarr` under [`Environment.SpecialFolder.LocalApplicationData`](https://learn.microsoft.com/en-us/dotnet/api/system.environment.specialfolder?view=net-10.0): `%LOCALAPPDATA%\Lensarr` on Windows, or `$XDG_DATA_HOME/Lensarr` on Linux (normally `~/.local/share/Lensarr`). `Reporting__DataPath` overrides this location; containers use `/data`.

No NAS media mount is required. Catalog and deletion operations use the configured media-server APIs. Ensure the container can reach those URLs. `localhost` inside the container refers to the application container; use a reachable hostname or Docker service name.

Use an HTTPS reverse proxy when making the application available to users, and set `LENSARR_SECURE_COOKIES=true` for Compose or add `-e Reporting__SecureCookies=true` before the image name in `docker run`. Proxy it at the root path. Set the public application URL under Reporting & email for keep-request links. The application does not trust arbitrary forwarded headers.

You can manage the public URL through host configuration instead. Use `Reporting__ApplicationUrl=https://library.example.com` for a native run, add `-e Reporting__ApplicationUrl=https://library.example.com` before the image name in `docker run`, or set `LENSARR_APPLICATION_URL=https://library.example.com` in Compose's `.env` file or the GitHub deployment environment. A nonempty override takes precedence over the saved setting and appears read-only under **Reporting & email**. Blank or unset uses the saved URL. Changing the override requires restarting/recreating the application container; removing it restores the previous saved value. HTML exports and newly queued email notices use the same effective URL. Only absolute HTTP(S) URLs without credentials, query parameters or fragments are accepted.

Removal-notice emails show **10 planned items total** across the related-request and other-item sections. Set `Reporting:EmailItemLimit` in `appsettings.json` or `Reporting__EmailItemLimit=20` in the process/container environment to change that total; valid values are **1–100**, and invalid configuration is rejected at startup. Restart after a host-configuration change. The limit applies only to newly rendered email: administrator previews, HTML exports and CSV remain full.

Overflow emails include a private **View all** link to the recipient's complete captured planned-item list, with ten-item pages and one global word-prefix search. A valid configured public application URL is required for overflow mail. Links use that trusted URL, including its path prefix, and never an incoming Host or forwarded-host header. A prefix-routing proxy must forward the notice page and its relative asset/API paths to the application.

New email presentations share that **one total budget fairly across nonempty sections**: an even split, with an odd extra item going to related items, then unused places filled from the other section. With a limit of one, the related item takes the only place; the other section still shows its count and link. Each truncated section has its own **View all** link, opening the same recipient capability with Related or Other selected. A section that fits has no section overflow link. Section hints only select a view; they never grant access beyond the captured recipient notice.

The public list offers **All planned items**, **Related to my requests** and **Other planned items**, with search and exact counts applied before paging. The request column distinguishes a direct movie request, related series/season evidence, no matching request and unknown detail. A series or season request never establishes that an individual episode was explicitly requested. Classification and section membership are frozen with the notice rather than recomputed from later requests; requester names, emails and private file paths are not exposed.

Already queued mail retains its captured body. Queueing the same recipient/revision again does not rewrite it. To obtain newly rendered section links and newly captured relationship details, an administrator must prepare a new notice revision through the existing workflow and explicitly queue it. This update does not send, resend or revise any existing plan automatically. Administrator previews and exports remain full, and current library-access rules continue to apply; filtering does not resolve a confirmed recipient with an empty allowed-library set.

The link needs no sign-in and grants only read access to that recipient's frozen notice. It remains valid in **Notices and Waiting**, then expires at the plan's actual captured waiting deadline. The wait starts only after required notices are accepted or external delivery is confirmed; changing global settings does not extend it. Cancellation, revision changes, other phases, or changes to the recipient's email, merge state, report preference, confirmed access or allowed-library set revoke existing links. Queued mail retains its captured content and recipient address; an explicit resend requires the original captured recipient preferences. A new revision is needed after such revocation; GET requests never issue or refresh a token. Display-name changes and library-set reordering do not revoke access. Open pages clear on deadline/revocation or loss of their status connection, and every page/search request independently checks canonical state. Links never authorize keep requests, sending, deletion or other mutations.

To explore simulated data, set `LENSARR_DEMO_MODE=true` for Compose or add `-e Reporting__DemoMode=true` before the image name in `docker run`. Demo data uses `demo.db` independently of `reporting.db`. Provider connections, AI calls, and SMTP sends should remain disabled in demo use; provider imports/deletions and SMTP are blocked by the application, and deletion results are simulated. Create a local administrator on first launch. Set the flag back to false to return to your production database.

## GitHub Actions releases

GitHub Actions validates changes and publishes AMD64 images to GHCR. `release/*` generates beta versions; `main` and `hotfix/*` generate final releases. Successful publication records Git version tags so later stable builds increment. The calculated version appears in the assemblies, image labels and `/health`.

Set `LENSARR_DEPLOY_ENABLED=true` to enable deployment through self-hosted Docker runners. Beta and production have separate runner labels, volumes and ports. The [deployment guide](docs/deployment.md) covers GitHub environments, variables, permissions and adopting an existing data volume.

## Connect your platforms

1. Add Plex or Jellyfin under **Settings → Connections**. Connection names are optional: a blank Plex name becomes `Plex`, then `Plex 2`, `Plex 3`, and so on; custom names are preserved. For Plex, choose **Sign in with Plex**, sign in on Plex's website using the server owner's account, and select your server. The app finds a reachable address and supplies its credential automatically. Manual URL/token entry remains available; Jellyfin uses its administrator API key. The app verifies server identity before saving an enabled connection.
2. Leave library IDs empty to import all movie and TV libraries. Plex sign-in offers discovered library choices. You can enter specific library IDs to limit scope, then use **Test & save connection** to validate them.
3. Add Tautulli and associate it with the Plex server it monitors. The server identities must match. Use `X-Api-Key` by default; the query-key option is for older installations.
4. For Jellyfin, install Playback Reporting if historical duration matters. Without it, native per-user counters, last-played timestamps, and future sampled sessions remain available. Existing history cannot be reconstructed from file dates.
5. Add Seerr for explicit requests. Associate it with Jellyfin for verified Jellyfin user-ID matching. Review Plex/Seerr account links manually: Plex cloud IDs and PMS account IDs are not interchangeable.
6. Sync and open **Sync status** to inspect progress, imported records and provider warnings. Review person links and confirm each report recipient's email and library access.

Jellyfin API keys use the supported `Authorization: MediaBrowser` header for API requests and artwork; enabling legacy authorization on Jellyfin is unnecessary. If a connection still returns HTTP 401 after updating Lensarr, check the server URL (including any configured base path), confirm the key under Jellyfin's **Dashboard → API Keys**, and ensure your reverse proxy forwards the `Authorization` header.

Jellyfin imports fetch full catalog metadata once per library, then read smaller user-counter pages with up to four independent requests at a time. Every sync refreshes counters, last-played dates and resume positions, including zero/reset values. Playback Reporting keeps the configured history window and incremental checkpoint; independent user/day history requests also run with a limit of four. Posters and avatars use the persistent cache described below. Initial imports can take longer than later syncs because they also fetch historical records and uncached artwork.

Playback Reporting is optional. Jellyfin alone supplies all-time provider counters, last-played dates and resume positions for reporting and cleanup; historical session dates and measured hours require retained plugin records or sessions observed by Lensarr. Provider counters remain separate from recorded sessions and cannot be assigned to arbitrary reporting periods. On updating from an older Lensarr history importer, the next successful plugin import automatically rereads the configured lookback once, repairs timestamps by stable row ID, and then resumes incremental syncs. No connection recreation is needed.

Plex sign-in discovers owned servers. Address checks run from the application host or container, preferring direct local connections before remote or relay addresses. If discovery cannot reach your server, enter a reachable Base URL and test/save with the selected credential. Temporary sign-in sessions expire after ten minutes and are discarded after saving or cancellation; account and server tokens are never returned to the browser. No Plex password is collected by Lensarr.

The saved Plex server and owner credentials are encrypted. The owner credential lets imports refresh names and available email addresses from Plex's account directory. Ownership is verified before mapping Plex's local owner account (`1`) to its cloud ID. Managed profiles and removed accounts may have no email. A directory outage leaves the catalog and watch-history import available and adds a coverage note in Sync status. Existing blank profiles are repaired on the next successful import; administrator-edited names and email addresses are preserved. Importing an email does not enable reports or grant library entitlements.

Current stable platforms are the compatibility target. API schemas and retention can evolve; see [provider capabilities](docs/provider-capabilities.md) for endpoints, assumptions, and primary sources.

## Cached posters and avatars

Sync imports movie/series posters from Plex and Jellyfin, plus account avatars when a connection supplies them. This includes Plex's owner, invited users and managed profiles, Jellyfin users, and avatars supplied by Tautulli or Seerr. A linked person's available account images supply their People thumbnail. Missing or failed images keep the existing initials and title backgrounds.

Images are stored in `artwork/` inside the configured application data directory, so the Docker data volume preserves them across restarts. Page views use authenticated local image URLs and never download directly from a media provider. Provider tokens and source image URLs are not exposed to browsers.

Posters and avatars load near the viewport through a shared limit of two low-priority downloads. Scrolling away or changing an image cancels its pending transfer and releases its displayed image data. Page-data requests have higher priority and pagination does not wait for artwork. Versioned image URLs use a private one-day browser cache and support conditional requests; JSON APIs remain uncached.

An unchanged image-specific API revision, such as a Plex thumbnail timestamp or Jellyfin image tag, reuses the cache without another image request. Otherwise, cached HTTP ETags or Last-Modified dates allow a HEAD check and conditional GET when needed; unchanged content is not downloaded again. If an image has no revision or HTTP validators, its cached copy is retained without future requests while its source URL stays the same. A changed image revision or URL can refresh it. Sync status reports images downloaded, reused and failed; an optional image failure preserves cached artwork and does not fail the library import.

## Sync status and retention

**Sync status** shows each connection's latest import, current stage, requester, timestamps and processed record counts. Open an import for movie/series and people previews, coverage notes, failure details and remediation for known authentication, networking, timeout, endpoint and response-format errors. Retry one connection or sync all enabled connections. A workspace indicator shows queued work, active imports, completion and connections needing attention.

For a failed import, expand **Technical details** to inspect and copy the exception chain, HTTP/socket codes, method stack trace and import ID. New failures write the same credential-redacted details to application logs. Transcripts are loaded only with the administrator detail view and expire with the import record. Older failures cannot recover exception details that were not recorded; retry after updating to capture the cause. See [sync diagnostics](docs/sync-diagnostics.md).

The first Plex import requests **all history retained by the server**, paging through the complete response. Later imports request updates with a two-day overlap and preserve older imported records. Use **Rescan all history** on a Plex connection to re-read every retained page, including backfilled older watches; stable event IDs prevent duplicates. Import details show the requested history scope. A failed rescan preserves the prior successful cursor and history. The dashboard's **Last 30 days** selector filters reports only; select **All recorded history** to view the full imported archive. Diagnostic-log retention does not limit playback history.

Import diagnostics are retained for **30 days** by default. Set `Reporting__SyncHistoryRetentionDays=14` in the container environment to keep two weeks instead; valid values are 1–3650. For Compose, set `LENSARR_SYNC_HISTORY_RETENTION_DAYS=14` in `.env`. GitHub Actions deployment accepts the same `LENSARR_SYNC_HISTORY_RETENTION_DAYS` environment variable. Restart the application after changing it. Expiration runs at startup, before imports and during hourly housekeeping.

Retention removes only import diagnostic records. Library data, playback history, people, requests, audit events and deletion safeguards are preserved. Each diagnostic record stores counts plus at most 100 movie/series and 100 people previews. Processed records include updates to existing data; these counts are separate from deduplicated plays and viewers. Live-session sampling does not create a diagnostic record for every observation.

## Shared media and honest counts

Content identities use provider IDs such as TMDB/TVDB/IMDb, scoped by movie versus series. Under **Settings → Connections → Configure → Shared media connections**, search for another Plex/Jellyfin connection or browse with the dropdown arrow, select it, and choose **Link**. Save the connection to apply the relationship on both sides. Existing shared-media peers are included when joining a group and shown before saving. Each listed connection has **Remove**; saving splits the selected membership while the remaining peers keep sharing with each other. The connection list shows **Shared media with …** on both sides.

Within linked connections, matching filenames and extensions identify the same file for the same movie or numbered episode, ignoring filename case and folder layout. Known file sizes must agree. Multiple distinct paths with the same filename for one movie/episode, missing episode numbers, invalid paths and partial file-set overlaps remain unresolved for cleanup. Storage counts one matched file, and deletion selects one owner for an identical shared file set. Links do not combine accounts or duplicate watch records. Changing links or file paths invalidates previous cleanup fingerprints; existing history is retained.

**Advanced: storage path mappings** remains available for folder-specific sharing. For example, map Plex's `/movies` and Jellyfin's `/media/movies` to the same `nas-movies` storage ID; matching relative paths then identify shared files. Shared-media connection links take precedence; path mappings apply when a connection is not linked. These are administrator assertions based on provider metadata; the application does not mount, hash or inspect NAS files.

Repeated imports upsert stable source/event IDs. For a Plex server, detailed Tautulli records replace overlapping native Plex evidence. Sampled sessions are correlated with imported sessions. Jellyfin's aggregate counters stay separate from session counts. Request counts never contribute to playback. Two independent plays on two different media servers remain two plays. After every sync batch, a connection-independent pass reconciles matching valid account emails, including previously imported profiles. Explicitly unlinked accounts and keep-separate decisions remain separate; ambiguous matches require review.

The headline **Recorded plays** combines qualified measured sessions and nonoverlapping native Plex/Jellyfin playback records, with their evidence counts shown separately. The default qualified-play threshold is **120 seconds of active viewing**. Provider counters are all-time snapshots and are not added to recorded plays. Runtime × play count is never presented as measured hours. Sampled viewing is a conservative lower bound: pauses, seeks, outages, and long sampling gaps do not add artificial duration. Unidentified accounts without activity are hidden from People; historical accounts with watches keep a recognizable identifier rather than a blank card.

Plex imports also request the server's `statistics/media?timespan=0` duration buckets. Open **Overview → Watch time sources** or **People → View activity → Sources & calculations** and expand **Server dashboard total** on the Plex source to inspect its imported all-time totals, movie/TV split and refresh date. These cover all server libraries and retained years, including removed titles; music and other media are excluded. In an unrestricted **All recorded history** view, these totals supply headline hours when no enabled runtime estimate contributes from that server. They then replace session hours from the same Plex server, including associated Tautulli hours, rather than being added to them. Independent servers can still contribute their own viewing. Multiple time resolutions and repeated imports never multiply the totals.

The aggregate endpoint contains no title or library identifiers. Recent-period and per-title hours therefore use measured sessions, with optional runtime estimates described below; an explicitly selected library subset cannot use server-wide totals as its filtered duration. Native play-history records alone do not supply measured watched hours. If the optional statistics endpoint is unavailable or incompatible, the catalog/history import continues, **Sync status** gives remediation guidance, and previously imported totals keep their original refresh date. This community-documented endpoint is capability-checked; fixture tests cannot establish compatibility with every live Plex version. No Plex database or NAS mount is required. See the [media-statistics API contract](https://pkg.go.dev/github.com/trevorstarick/plexgo#Statistics.GetStatistics) and [Plex statistics bucket examples](https://forums.plex.tv/t/plex-database-sqlite-file-has-more-than-doubled-in-10-days/626071).

Under **Settings → Connections → Configure** on a Plex connection, **Estimate watch hours from recorded plays** enables an optional approximation, disabled by default. Each selected native play without measured duration contributes the exact movie or episode's full runtime. For example, two plays of a 90-minute movie contribute **3 estimated hours**. This assumes full viewing; a partial viewing or a resumed play can make the estimate too high. [Plex documents content duration as runtime](https://developer.plex.tv/pms/), which is different from measured time watched.

Estimated totals are marked **≈** in Overview, People, the media library, Library cleanup and title/viewer details, with the known/estimated portions and number of estimated plays shown separately. Reporting periods and reviewed person links apply before estimation. Detailed Tautulli history and observed sessions take precedence over overlapping native records. When an enabled runtime estimate contributes, play-based hours remain primary in **All recorded history** too; Plex's reported totals remain a separate comparison and are never added to that server's estimates. For example, four estimated hours alongside seven Plex-reported hours display as **≈ 4 hrs**, with **7 hrs** in the Plex all-time section. With estimates disabled or unavailable, applicable Plex all-time totals supply the headline instead. Play counters are not expanded into hypothetical sessions, unknown runtimes stay unknown, and a series runtime or another server's copy is never substituted for an episode. Estimates do not change qualified plays, completion counts, history coverage or cleanup eligibility.

The option applies immediately to imported plays with a known catalog runtime. New imports also retain runtime from Plex history rows where available, including for removed items. Use **Sync status → Rescan all history** to enrich older records if their catalog runtime is missing; Plex may no longer provide runtime for removed content. Turning the option off removes the approximation without modifying playback evidence.

Jellyfin connections offer **Estimate watch hours from playback activity**, disabled by default. No Playback Reporting plugin is required. Sync once after upgrading to import native playback activity. The application matches `VideoPlayback` starts to `VideoPlaybackStopped` events for the same account and exact movie/episode, using their actual timestamps. A five-minute play contributes about **five estimated minutes**, even if the item was not marked watched. Elapsed time includes pauses and is capped at the content runtime when known. Missing stops, overlapping starts without an unambiguous match, and gaps over 12 hours remain unknown. Client online/offline time, mutable play counters and the current `Played` flag do not prove how long a historical viewing lasted and are never expanded into full viewings.

Playback Reporting measurements and live observations replace overlapping activity estimates, including measured zero and short plays. Native activity can supplement periods no longer retained by the plugin; a successful plugin query alone does not establish complete coverage. These dated estimates appear with **≈** in every reporting period, daily charts, Overview, People, media/title details and Library cleanup, with separate measured/estimated portions and an activity-interval explanation. Estimates never become qualified plays or completion evidence. Native starts remain separately labeled playback evidence whether estimation is enabled or disabled. Turning the setting off removes estimated hours immediately without changing that evidence.

The initial native import uses **Initial history import (days)**, defaulting to 3,650 days, and imports only activity still retained by the server for the imported movie/episode catalog. Later imports overlap their checkpoint by two days plus the maximum pairing interval, so a stop arriving after an earlier sync updates the same stable start record. Enlarging the history window or changing library selection requests a backfill. An administrator API key with activity-log access is needed; an unavailable optional activity endpoint adds guidance under **Sync status** and preserves previously imported evidence. Incomplete or invalid responses cannot replace a completed import. These are estimates of available evidence, not a reconstruction of missing historical viewing.

“First available” is source-reported and can change after migrations or rescans. “First observed” is when this application first recorded a source item. Neither claims the true original arrival date if upstream history was lost. File modification dates are not used as evidence of viewing.

Title details show a separate loading indicator while viewer activity is fetched. The dialog can be closed immediately, cancelling that request; failed loads offer a local retry.

## People and duplicate profiles

Open **People** in the sidebar. Administrators with unresolved email or username matches see **Possible duplicate profiles** above its search/filter controls. Duplicate review is part of People; there is no separate Duplicates sidebar entry. The [navigation guide](docs/user-guide.md) explains the Settings tabs and other conditional controls.

Under **People → Manage profile**, each linked account has an **Unlink** button. At least one account must remain linked to the profile; **Unlink** is disabled for its only account, and the API enforces the same rule. Use **Find an account to link** below the list to search by name, email, platform, connection or account ID, or open the arrow to browse every available account. Select an account and choose **Link** to confirm; its current profile is shown before it moves. The editor stays open and keeps unsaved profile changes. Unlinking creates a separate profile for that provider account and retains its history. It does not copy library entitlements, notice consent or local sign-in links. Import jobs preserve these adjustments; stale selections are rejected and changes are audited.

Associated Plex and Tautulli accounts automatically share a profile when their valid email addresses match, regardless of import order. Matching trims whitespace and ignores case; it does not infer identity from similar names or collapse email aliases. Successful syncs also repair earlier duplicates when an email becomes available later. Managed accounts, ambiguous matches and explicit link/unlink decisions remain separate. Associate Tautulli with its Plex connection in Settings; independent servers need review.

Tautulli’s reserved account ID `0` represents unidentified playback. Lensarr retains that activity in library totals and cleanup checks, while excluding the placeholder from People, account linking, duplicate suggestions and notice recipients. Existing system-only profiles leave active lists after the next successful sync; mixed profiles keep their real accounts and saved preferences. Positive-ID accounts named Local and other providers’ ID `0` remain real accounts. Affected captured notice revisions require a new reviewed revision or plan; classification never counts a notice as delivered or starts its wait.

Administrators see **Possible duplicate profiles** on People for shared emails and exact or very similar usernames, including Jellyfin and independent connections. Suggestions use the same visible profiles as the People directory. Generated labels such as `Plex account <id>` and `Account <id>` are excluded from username comparisons; accounts and historical activity remain stored. Names are compared across profiles and linked accounts, ignoring case, spaces and common separators. Longer usernames can differ by a small typo; short names require an exact match. Each suggestion shows its reason and the matching values. Username matches never combine profiles automatically.

Open the panel to search and page through matches. **Review profiles** lets you select the profile whose name, email, library permissions and notice preferences should remain, then **Combine profiles** joins the accounts and history. **Dismiss suggestion** keeps the pair separate across refreshes and future imports, even if they later share an email. The editor uses only **Linked accounts**: moving a profile's last account to another person combines the empty profile into the destination. Old profile identifiers remain aliases so existing sign-in links continue to resolve. No playback records are copied or counted again.

## Preservation rules

Choose **Individual titles** to maintain one exception containing multiple movies or whole TV series. **Search all titles** is a searchable dropdown: type a title, year or media type, or use its arrow to browse. Choose a result and select **Add title**, then continue searching. The list loads additional pages, so selections are not restricted to the first 100 titles. Each selected title has a **Remove** button. Existing single-title exceptions open in the same editor, and **Preserve** from a title's details starts a set with that title already selected. The editor supports up to 5,000 titles per rule.

Under that list, **Suggest individual titles with AI** offers **Use another AI** for copy and paste, or **Use connected OpenAI** for your configured model/API key. Both review the entire available movie/series catalog using titles, years, genres, tags, collections and content ratings, without viewing history, people, file paths or provider credentials. Review the proposed titles, their reasons and any limitations, deselect suggestions you do not want, and choose **Add selected suggestions**. Manual selections remain in the set, duplicates are omitted, and saving the reviewed exception is required to apply it. Requests can be cancelled and the dialog can be closed while they run. Connected API calls are disabled in demo mode; copy and paste remains available.

For copy and paste, enter your request and choose **Prepare prompt**, then **Copy prompt**. The complete prompt contains the same instructions, permitted library context and result schema as the connected route, with a request fingerprint and part number for the reply. Paste it into an AI chat or local model capable of returning structured JSON. **View prompt to copy** also lets you inspect and select the text when clipboard access is unavailable. Paste the complete reply into **AI response** and choose **Review response**. Plain JSON and a single JSON Markdown code block are accepted; surrounding commentary, missing fields, unsupported metadata and invented or duplicate title references are rejected locally.

Large title catalogs produce numbered prompts. Send each separately, preferably in a fresh chat, and paste and **Validate reply for this part** for every part. Progress is retained while switching parts; the complete proposal appears only after every reply is validated. Replies must echo the exact request fingerprint and part number. Changed requests, catalog metadata or title identities require preparing new prompts and obtaining new replies. Exporting and importing never contacts an AI provider or saves an exception. AI quality and context limits vary by service.

**AI metadata rule** offers the same two methods using only the available metadata vocabulary. Imported rules enter the existing condition editor with their explanation, unresolved terms and locally calculated matching-title preview. Conditions remain editable, and the reviewed rule can use the same optional expiration and explicit save as any other preservation rule. Changing an unaccepted request does not replace the prompt associated with the currently reviewed rule.

Large catalogs are processed in bounded slices, with at most two requests at once; no catalog entries are silently omitted. Metadata fields are shortened to keep requests bounded. Fixed-count or catalog-wide ranking requests require review when multiple slices are needed. Title recognition may inform suggestions, with uncertainty highlighted; animation alone does not establish suitability for children. Explicit sets preserve only the reviewed titles; new future matches require editing the set or using a metadata rule. Unavailable entries already in a saved set are retained when editing; refresh selected titles to see current availability.

Choose **Add preservation rule → Metadata rule**. The **Add a condition** box searches all imported genres, tags, collections, ratings and libraries, plus Movie and TV series. Use its arrow to browse, or type a category/value prefix: `Genre Ani` finds Animation and Anime when those genres exist in your library. Select a choice, then choose **Add condition**. Library choices show imported names; connections distinguish libraries with the same name.

Each group can combine its conditions with **AND** or **OR** once it contains more than one condition. Select existing rows and choose **Group with OR** or **Group with AND**, or use **Add group** to build a nested group directly. For example, group Animation and Anime with OR, add a Movies library condition outside that group, and choose AND for the outer group. The resulting rule reads `(Genre: Animation OR Genre: Anime) AND Library: Movies`. Groups are evaluated together like parentheses. **Ungroup** moves their conditions into the parent; the remove button deletes the selected condition or group.

The editor displays the full expression and offers **Preview matching titles** before saving. Editing conditions clears an outdated preview. Existing saved rules retain their meaning when opened in the new editor; AI proposals can be refined with the same grouping controls. Rules use exact imported metadata rather than guesses about a title's audience. Empty groups and unsupported values cannot be saved. Expressions support up to 100 conditions/groups and six levels, and the same evaluator protects titles during cleanup preview and immediately before deletion.

## Cleanup workflow

To test real deletion with generated media, run `node tests/browser/cleanup-providers.cjs` from this checkout. The [end-to-end guide and readiness assessment](docs/cleanup-readiness.md) lists prerequisites, measured Plex and Jellyfin requests, and the checks to make before enabling deletion on your own server.

Deletion is disabled for new connections. After validating imports, link connections sharing media files or configure advanced path mappings, and enable deletion on the source media server. **Plex alone or Jellyfin alone is sufficient; Tautulli is optional.** Cleanup uses imported last-played dates and recorded activity. The optional **Confirmed reliable history since** date documents coverage; leave it blank when unknown. Unconfirmed or shorter coverage adds a review note and does not exclude a title. Imported history cannot prove that an item has never been played outside the retained records.

When Tautulli is configured, its imported playback history still contributes to activity and prevents recent titles from qualifying. A failed or stale optional Tautulli connection adds a review note while available imported history remains usable. Missing, failed or stale media-server imports still block deletion for affected titles. Keep regular syncs enabled. Reviewing and executing a plan do not run full library imports.

Under **Settings → Reporting & email**, enter a **Test recipient email** and select **Send test email** to check the current SMTP fields without saving them. A blank password reuses the saved password. Success means the SMTP server accepted the message; check the recipient's inbox to confirm delivery. SMTP tests are disabled in demo mode.

For an SMTP server you trust that uses a self-signed certificate, enable **Allow self-signed SMTP certificates**. The option is off by default and applies to both draft tests and saved email delivery settings. Hostname, expiration and other certificate validation checks still apply.

Test results appear beside the SMTP test controls and are brought into view. Failures identify the failed step, host, port and security mode, include credential-redacted server details and error codes, and suggest what to check. **Retry test email** sends another test using the current fields without reloading the page or saving settings.

Select a policy, review eligible titles, and create a draft. Selection has no fixed title or finite-episode count cap. Internal listing pages and provider batches remain bounded, and every selected scope must have complete verified membership and current fingerprints. **Active plans** contains drafts, notices, waiting plans, ready reviews and current executions. Cancelled plans and finished runs move to **History**, with filters for their outcomes and a persistent attention link for uncertain operations.

Choose **Prepare notices** to select this plan’s wait from **0–365 days** (the default is **7 days**, editable in Settings). Preparing notices does not authorize deletion or unmonitoring. The duration and recipients are captured at this step and cannot be silently shortened afterward. Review the personalized notices, then send them through configured SMTP or export them for external delivery. Confirm **NOTICES SENT** only after external delivery. The actual waiting clock and visible deadline start after every required notice is SMTP-accepted, or after that explicit external confirmation. If Settings explicitly disables required notices, the setup dialog explains that preparing the plan starts its wait immediately.

**Send notices** validates and renders the captured recipients, commits their protected messages and returns HTTP 202 without waiting for SMTP. Email acceptance shows names and captured email addresses (or **No email address**), exclusions, attempt counts, scheduled retries and sanitized failure guidance. Its current-plan status reads never send mail. Background delivery uses fresh service scopes and a durable cross-process SMTP lease; a slow SMTP connection does not hold the application operation gate. Notice delivery, optional readiness mail and explicit SMTP tests share this coordination. A busy SMTP test returns an actionable response instead of blocking unrelated requests.

Host configuration controls pacing and safe automatic retries. These keys live under `Reporting:SmtpDelivery`; environment variables use double underscores, for example `Reporting__SmtpDelivery__MinimumIntervalSeconds`.

| Key | Default | Valid values |
| --- | --- | --- |
| `MinimumIntervalSeconds` | `2` | `0–3600`; zero explicitly disables the pacing delay |
| `RetryDelaySeconds` | `60` | `1–86400`; fallback delay before safe temporary-failure retry |
| `MaximumRetryDelaySeconds` | `3600` | `1–86400`, at least the fallback delay; bounds exponential retry delay |
| `MaximumAttempts` | `5` | `1–10`; total submissions per automatic retry cycle |

SMTP concurrency is one across processes and plans. The transport has a 60-second deadline, the durable lease lasts two minutes and renews every 20 seconds, and the worker checks due messages every two seconds. Neither pacing nor retry sleeps run inside HTTP requests or database transactions. The current MailKit adapter does not extract a server retry-period hint; known temporary negative responses use the configured fallback/backoff. The dispatch contract can respect a trustworthy structured hint when supplied; it never parses arbitrary server message text for delays. A global cooldown also delays other plans.

Only outcomes known not to have been accepted can retry automatically. A positive final SMTP response remains accepted if disconnect fails afterward. An interrupted or abandoned Sending claim becomes **Uncertain**, never a new automatic send. Accepted, Excluded, Sending and Uncertain notices are excluded from **Review failed notices**. Explicit failed-only confirmation reviews at most 100 exact envelopes at a time, rechecks current authorization and the captured revision, and can start another bounded retry cycle before the original waiting deadline. It retains lifetime attempt history, original protected bodies and private capabilities, respects existing cooldowns, and cannot extend the deadline. Further failures require another explicit review action. A changed review conflicts without partially queueing recipients.

Excluded recipients are not SMTP-accepted. Required completion rules remain in force, and an all-excluded plan stays in Notices for review. Temporary permission unavailability pauses delivery; confirmed privacy or identity changes require recipient review. Already in-flight SMTP acceptance cannot be undone by a concurrent cancellation or permission change; the outcome is retained without advancing a cancelled or invalid plan.

Expiry records **Ready for review** and places the plan in the persistent in-app ready queue, including after a restart. It never starts deletion. **Email when this plan is ready for review** optionally uses your configured SMTP with an explicit readiness recipient; administrators’ email addresses are never assumed. A failed readiness email does not hide or block the ready queue. An uncertain send requires verification and an explicit retry.

Choose **Review deletion** when ready. Lensarr checks the selected titles against the local catalog, verifies the affected servers and shows exact file deletion and Sonarr/Radarr unmonitoring operations. Wait for **Current** and review every page. Typing **DELETE MEDIA** authorizes all eligible titles in the plan, including those on other pages. The review expires after 15 minutes and can be used once. A changed inventory, destination or operation requires another review. Queued execution is abandoned on restart and needs fresh confirmation.

**Cancel plan** is available throughout every pre-execution stage. Cancellation is durably accepted independently of long imports or provider calls and prevents further notice, readiness-email and media-operation claims. During execution, **Stop remaining work** stops subsequent operations; an already claimed operation may finish. It cannot recall sent notices, restore files, or undo monitoring changes. History retains the administrator/time and each individual file and monitoring outcome.

Library and Cleanup start in **Grouped** view. Use **+** beside a series to load its seasons, then **+** beside a season to load one episode page. Collapse with **−**; closed descendants stop loading. Movies remain normal library rows. **View → Seasons** and **View → Episodes** show TV-only flat lists, with the series/season context in each row. Search, sort and cursor paging apply on the server; a flat view does not download every series first. Details open only the clicked series, season or episode; the main lists retain all browsing controls.

Cleanup keeps **Whole series** and **Entire season** choices explicit. TV browse rows show metadata, with eligibility checked only when you explicitly select a title, season or episode. **Checking season…** or **Checking episode…** remains unchecked until complete current membership and safety checks succeed. A blocked choice shows its actual reason. Mixed parents show the finite selected count; checking all visible episodes never silently becomes whole-series deletion. **Review selection** lists the selected targets, including selections hidden by another view, page, search or collapsed group.

A known cleanup-policy exclusion on a series or season also makes its descendants read-only. With **Show ineligible** off, those results are hidden before paging; when shown, details and history remain available. Unknown inventory and missing numbering remain separate from policy exclusion. Large seasons are certified against their complete finite inventory, with independently verified children selectable when no known ancestor policy failure applies.

Finite plans have no fixed episode or source-copy count cap. Certification reads the complete exact provider membership and physical closure without sentinel truncation; browsing and playback history continue across bounded pages. Specials is season 0; missing numbering stays unknown. View changes, search and collapse never replace frozen selection proof. A changed catalog cursor offers **Reload list**; display refresh does not add newly discovered children to an existing selection.

Draft creation checks the explicit selection and captures its inventory. Finite selections also bind the inventory observed during certification. Moved libraries, changed files/versions or provider mappings require another review. Notices, the waiting period, final review and History retain the frozen episode scope. Partial actions delete complete verified episode items through the configured media server. Optional Sonarr changes use exact reviewed episode IDs; no Sonarr file-deletion permission is implied. Ambiguous identity, ranges, Jellyfin alternates, or a file affecting an unselected episode/copy block selective cleanup. Reported bytes are file-size estimates, not a promise of physical space reclaimed from hard links.

Open a row's details for only that series, season or episode's own overview. The modal has no catalog browser or cleanup selection tree. Small parent links navigate explicitly; child metrics never fall back to series totals. Viewers, files, related retained requests and person playback records load only when their section opens, with source/copy choices loaded on demand. Activity starts at **All recorded history** independently of the dashboard period. Exact episode-copy and season filters run before server paging; unavailable or unmapped historical evidence remains available in series history. Series counters do not establish which episodes were watched, and qualified duration is separate from reported progress. View sort labels identify all-time activity/play rankings; recorded-play counts and watch hours use the chosen reporting period, while latest retained activity and current file sizes keep their own scope.

Use the single Search field for titles and child paths: `rick and morty season 2`, `season 1 rick and morty`, `Season 1`, `rick s1e3`, or an episode name. Grouped search returns matching paths without fetching every parent's children; counts describe direct matches. Flat season and episode names include the series. Season artwork falls back to its series, and episode artwork to its season then series, through the authorized lazy image proxy. Grouped seasons keep a blank art slot when no distinct own poster is known.

Results use the shared 12, 24, 48 or 96 page sizes. A page checkbox explicitly checks and selects whole titles or exact episodes on that page; mixed search ancestry is context, not a bulk selection. The selection column stays left of disclosure controls at every depth. Selections persist across pages and searches; **Review selection** includes hidden targets, and **Clear selection** removes them all.

Before deleting a title, Lensarr checks its inventory, recent usage and active playback on the affected servers. TV checks can include every episode of the selected series. Lensarr rechecks age, source health, protections, pending keep requests and the reviewed file fingerprint. It submits identical shared file sets to one owner. Partial overlaps, conflicting sizes, unverified paths and files referenced by other titles are excluded. New episodes or replacement files require another review.

The provider removes the files. A successful request records provider acceptance. Verify the actual files for your first test and whenever a result is uncertain. There is no Lensarr recycle bin. A source change can still race a network operation.

Interrupted or ambiguous deletions are marked **Uncertain** and prevent another plan for that title. Verify the exact files or monitoring state in the provider, then use **Verified applied** or **Verified not applied** for each uncertain operation in History. Verification records an outcome and never retries it. Retained files require a new reviewed plan for any retry. SMTP sends also avoid automatic retries after an uncertain outcome; use external notices and manual confirmation after checking delivery.

If Radarr/Sonarr still monitor a deleted title, they may reacquire it. Optional associated manager connections support unmonitoring by verified TMDB/TVDB identity before the provider deletion. When using these controls, review the manager association; the app does not manage download queues or delete through the manager.

## AI without a provider framework

OpenAI is optional and uses the Responses API with strict JSON-schema output. Under **Settings → AI assistance**, **OpenAI model** is a single searchable text box with a dropdown arrow, using the same interaction as the linked-account picker. Open the arrow to browse every predefined choice without typing, type a model name or description to filter suggestions, or keep your own model ID, including snapshots and fine-tuned models. Arrow keys and Enter select a suggestion; Escape, Tab or clicking elsewhere dismisses the list without replacing your text. Suggestions are `gpt-6-luna`, `gpt-6.1-sol` and `gpt-6-astra`, verified against the [OpenAI model catalog](https://developers.openai.com/api/docs/models) and [Structured Outputs documentation](https://developers.openai.com/api/docs/guides/structured-outputs). Account access varies; custom IDs remain supported as models evolve. Configure your API key there as well. Only the prompt and metadata vocabulary are sent, with `store=false`; no viewer information, history, file paths or media-server credentials are included. The output is validated against local metadata and previewed. The model cannot execute deletion or save an exception itself.

`IExceptionRuleInterpreter` is the small extension point for another provider. Add a separate implementation and DI registration returning the same `RuleDraft`; the core rule validation and review process remain unchanged. No general-purpose agent or multi-provider framework is required.

## Develop and test

Requires .NET 10 SDK and Node.js 24.

```bash
cd src/DavidHome.Lensarr/Frontend
npm ci
npm run test:build
npm run test:cleanup
npm run test:dashboard
npm run test:listings
npm run test:people
npm run test:requesters
npm run test:settings
npm run test:preservation
npm run build
cd ../../..
dotnet restore DavidHome.Lensarr.sln --locked-mode
dotnet test DavidHome.Lensarr.sln --no-restore
Reporting__DemoMode=true dotnet run --project src/DavidHome.Lensarr --urls http://localhost:5080
```

Create your administrator account in the browser on first launch. Use a separate `Reporting__DataPath` to run multiple development instances. `npm run watch` rebuilds frontend assets during development.

`npm run build` generates minified JavaScript, CSS and HTML in `wwwroot/dist`, including the HTML inside Lit template strings. Terser handles JavaScript; a production-only template loader compacts embedded markup while preserving Lit bindings, property-name case, inline word spacing and preformatted text. This follows [Lit’s production guidance](https://lit.dev/docs/tools/production/). Content-hashed bundle names invalidate older cached assets. Production builds enforce a 250 kB asset limit and a 300 kB entry-point limit. Build the frontend before building or publishing the .NET host; GitHub Actions and the Dockerfile already follow this order. The host uses [ASP.NET Core static assets](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/static-files?view=aspnetcore-10.0) for precompressed Gzip/Brotli delivery and ETags. Hashed bundles can be cached for a year; the entry page revalidates to pick up new bundle names. Development watch builds remain unminified. After rebuilding frontend assets locally, rebuild and restart the .NET host so its static-asset manifest and precompressed files match the new bundle names.

Required test CI runs business-logic unit tests only. `tests/test-profiles.json` explicitly classifies every fully qualified test method; `tests/unit.runsettings` is also the default for plain `dotnet test`. An explicit `dotnet test --filter ...` is an on-demand override rather than an intersection with the default; use the profile runner when you need its full inventory audit. Unit tests use pure rules and small in-memory collaborators. Real SQLite, hosted HTTP, DI wiring, filesystem/process, browser, scale/allocation and performance tests remain available on demand even when they are fast or verify security boundaries. No test bodies, timing budgets or assertions are disabled.

After the frontend build and package restore above:

```bash
dotnet build tests/DavidHome.Lensarr.Tests --no-restore -c Release
python3 scripts/test-profile.py unit
python3 scripts/test-profile.py --inventory-only
```

The profile runner checks the complete assembly discovery against the explicit manifest, verifies exact method filters, and proves that the unit and optional DataRow inventories partition full discovery. It then compares the real TRX against the selected profile: missing, extra, skipped or failed cases cannot be reported as a complete pass. Inventory artifacts under `artifacts/tests/<profile>/` retain fully qualified methods and SHA-256 Counters of normalized display labels without duplicating sample payloads. New or removed test methods require an intentional manifest update; regenerate and review the unit default with `python3 scripts/test-profile.py --write-unit-settings`.

Optional suites are explicit commands (all require the Release test build):

```bash
python3 scripts/test-profile.py integration
python3 scripts/test-profile.py browser
python3 scripts/test-profile.py performance --method DavidHome.Lensarr.Tests.PublicNoticeBrowserTests.MaximumPlanPagesAndSearchMeetTheRenderedBudgetOnLargeUnrelatedInventory
python3 scripts/test-profile.py tooling
```

An optional `--method` selects one exact method in that profile, including all its DataRows. Partial selection is rejected for the required unit profile. `scripts/test-shard.sh` is a thin wrapper around these profiles; the old broad `core`/`representative` selectors are superseded.

GitLab exposes the four optional profiles as manual, nonblocking jobs; set `LENSARR_TEST_METHOD` when launching a job to select one exact method. GitHub exposes the same profiles through **Run workflow** (`test_profile`, with optional `test_method`). Neither provider downloads Chrome or starts an optional test suite on an ordinary push/MR. Frontend Node unit tests, production builds, type/style/organization checks and dependency security gates remain required.

Browser tests use `/usr/bin/google-chrome` by default; override `LENSARR_CHROME_PATH` locally or install Chromium only when needed (`cd src/DavidHome.Lensarr/Frontend && npx playwright install --with-deps chromium`). They create isolated application/auth data and perform real API-backed desktop/mobile workflows without contacting your providers, sending real email or deleting real media. Screenshots are written to `artifacts/browser/`. The performance profile includes large fixtures and browser budgets; it may be expensive, so select the exact method needed.

CI builds the host before optional web/browser tests so they can verify production Gzip/Brotli responses and cache headers. For a local publish, set `LENSARR_WEB_TEST_PUBLISH_PATH` to its absolute directory. Without it, web tests use checkout build assets. Tooling tests include source-contract and GitVersion/process checks; restore the version tool with `dotnet tool restore` before requesting that profile.

Cleanup load benchmarks use an isolated synthetic Jellyfin catalog (720 movies, 152 series, 3,590 episodes, nine people, 40,482 counters and no play events), including protected, recently played, never-played, shared-file and unknown-numbering scopes. They create their own database once per test process. `LENSARR_CLEANUP_LOAD_DATABASE` may point to an existing **synthetic benchmark** database to reuse it read-only; the browser app always uses its own SQLite backup. Never supply a live application database. Chrome, production assets, the build/runtime, viewport, request counts, payloads, server phases and every action-to-usable-paint timing are recorded in `artifacts/browser/cleanup-load-latency.jsonl` and test output.

On controlled Release hardware without a debugger or overlapping test/build jobs, enforce **every** navigation, paging and Show ineligible sample below 1,000 ms:

```bash
LENSARR_CLEANUP_STRICT_LATENCY=1 python3 scripts/test-profile.py performance --method DavidHome.Lensarr.Tests.CleanupLoadBrowserTests.CounterHeavyNavigationAndToggleLatency
```

Without that explicit flag, an explicitly requested performance run records the same raw timings and functional assertions, but its summary sets `strictLatencyPassed` to false: CI success alone does not establish subsecond latency on unknown hardware. Deterministic VM/allocation/raw-document guards, prepared-proof checks, single discovery requests and local selection assertions remain active independently of timing mode. `npm run test:listings` also verifies the mode/reporting contract. Capture an idle run and a representative concurrent synthetic import run separately; preserve all misses rather than discarding outliers. During development, one global 96-episode controller sample measured 1,071 ms while a separate SQLite regression suite overlapped (1,032 ms in readiness); that correlation did not establish the sole cause and was not accepted as a strict pass.

The solution follows the adjacent DavidHome reference: `src/` projects for Models, Contracts, Core, storage, integrations, AI, notifications and the web host; `tests/`; central package versions; DI extension methods; and a host-local Webpack frontend. Each C# type has its own file. Details are in [architecture](docs/architecture.md), [the implementation plan](docs/implementation-plan.md), [the application API](docs/application-api.md), [coding standards review](docs/code-review.md), and [validation results](docs/validation.md).

The application API uses `/api/v1`, with URL-based versioning from `Asp.Versioning.Mvc`. Update external API clients that previously used `/api/...`; the frontend already uses the versioned routes. `/health` stays outside API versioning. API contract versions are independent of GitVersion's beta and final application releases.

API listings return `items`, `hasMore`, `nextCursor`, and `pageSize`. Pass the returned cursor with the same filters and page size to read the next page. Start again without a cursor after changing filters; exact totals and numeric page offsets are not required. Cursors expire after seven days.

Frontend source uses separate Lit components in `components/`, screens in `pages/`, dialog bodies in `dialogs/`, feature state/actions in `controllers/`, API transport in `services/`, and individual types in `models/`. `app.ts` only loads the shell and styles. Run `npm run format` to format TypeScript, Lit templates and CSS; CI checks formatting, file organization, strict types and unused imports.

MIT licensed. Eligible branch builds publish to GHCR; host deployment is configurable. No image was published or external deployment performed during development.

Automatic notice-library access uses current verified Plex/Jellyfin account permissions, unioned across linked real accounts without combining connection namespaces. Missing or unsupported policies remain Unknown; content restrictions never imply unrestricted access. Manual selections are explicit overrides retained across imports, including an empty selection to deny notices. `ReportEnabled` remains an independent opt-out. Existing concrete scopes and wildcard choices retain manual intent; previously unconfirmed access stays denied until reviewed.

`Reporting__PermissionFreshnessHours` controls automatic permission freshness (default 24 hours, validated range 1–720). Stale automatic permissions temporarily block personal notice reads and relevant workflow transitions; same-scope successful verification restores availability within the original notice deadline. Confirmed authorization changes permanently invalidate old capabilities and require a reviewed notice revision. No permission lookup occurs during a page request; normal configured provider synchronization refreshes the local evidence.

`Reporting__CleanupReviewLeadHours` controls when newly scheduled waits prepare provisional cleanup-review evidence (default **4 hours**, validated range **1–168**). Restart after changing host configuration. Scheduling never changes the captured notice deadline; provisional evidence cannot authorize execution before the waiting period ends.

Final cleanup reviews are prepared by a durable background worker. Existing waiting and ready plans receive one bounded, resumable indexed scheduling pass; later lifecycle changes schedule work transactionally. Pre-deadline snapshots are provisional and cannot authorize execution. Opening a review or selecting **Refresh checks** requests background preparation; status and generation-bound item, operation, file and episode pages do not wait for provider imports. Concurrent refresh requests share the in-flight generation. Previous rows may remain visible during refresh or failure, but only a current, unexpired successful generation can be confirmed.

Preparation reads indexed evidence for the selected scopes and probes each affected media server once. The operation queue can still wait behind an import already in progress. Changes to catalog or safety data can invalidate a review. Confirmation consumes the reviewed manifest in a short transaction. The worker then checks each title directly with the providers before submitting the approved actions. Neither preparation nor polling executes deletion or extends the waiting deadline.

Opening final cleanup review reuses its stored job and snapshot, including stale or expired display evidence. Explicit **Refresh checks** requests a new generation only when no preparation is queued or running; repeated requests and closing the modal do not cancel or restart durable work. Stale evidence never enables confirmation.
