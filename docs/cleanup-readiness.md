# Cleanup readiness and end-to-end testing

**Assessment on 24 December 2026.** Lensarr can delete files through both providers in an isolated installation. The branch is ready for controlled testing. A production rollout still depends on server permissions, how copies are shared, recipient configuration and a recoverable media backup.

## What blocked the last step

| Finding | Effect | Change and evidence |
| --- | --- | --- |
| Ready review and confirmed execution both ran imports | A one-title plan read unrelated libraries and users twice. An unrelated source could delay cleanup. | Review reads selected scopes from SQLite and probes each affected media server once. Execution verifies each selected title against that server. Neither operation advances the import checkpoint. |
| Jellyfin's per-user movie endpoint returned 404 for an account without library access | An administrator API key could import and find the movie, then fail during playback verification. | Reproduced with a restricted account. The exact `/Items?ids=…&userId=…` query now verifies counters for every account. Missing or mismatched evidence stops that title. |
| Jellyfin fell back to enumerating the entire library on a search miss | A failed lookup could be as expensive as another import. | One bounded library search must independently prove the exact ID and type. Missing, ambiguous or incomplete results retain the title. TV checks verify the parent, episode membership and media paths. |
| A Plex metadata lookup could trigger synchronous analysis | A single operation waited 24.2 seconds in the isolated Plex fixture. | Request `skipRefresh=1` and `checkFileAvailability=1` for that item. The traced lookup took 6 ms on a fresh equivalent fixture. An unavailable file blocks deletion. |
| Plex can mark a movie watched without adding a history row | A recent viewing signal could be missed. | Check both current metadata and history scoped by `metadataItemID`. A new watched flag or resume position can stop execution. No viewing session or person is inferred from metadata alone. |
| The waiting worker and final checks interpreted refreshed access differently | A plan could stay in Waiting after successful notices, or stay Queued after a preflight error. | Validate the same captured recipients, permissions and revocations throughout. Show a hold reason. When execution cannot start, return the plan to Ready and require a new one-use review. |
| A zero-day deadline could fall between SQLite and .NET timestamp precision | The worker could miss a due claim on its first pass. | Match the scheduling precision, then check the exact recorded deadline before claiming. |
| The application waited for periodic tasks even after a direct administrator request | Multiple two-second intervals could elapse before a ready review appeared. | Wake idle workers on demand. Keep the scheduled retry delay if the worker fails before claiming queued work. Check progress promptly at first, then poll more slowly. |
| The UI exposed an outdated candidate list or an older review during background work | Released titles could appear missing. Typing during a refresh could be lost. | Reopen candidates with fresh ownership information. Confirmation requires the current plan revision, review generation and title page. The field stays disabled during checks. |
| Several plans created on the same day looked alike in History | An administrator had to expand each plan to find the title or learn why it was skipped. | A single-title plan shows its title directly. History displays the finish time and any recorded skip, failure or verification message without loading the full list of records. |

## Repeat the real-provider check

Run from the repository root on a Linux AMD64 host with local Docker Engine, the .NET 10 SDK, Node.js 24 and npm, GNU tar, FFmpeg and Chrome or Chromium. Allow access to the package registries for the initial build and image pulls. Set `LENSARR_CHROME_PATH` if Chrome is installed in a different location. The host must be able to reach its own Docker bridge addresses.

```bash
node tests/browser/cleanup-providers.cjs
```

The [browser test](../tests/browser/cleanup-providers.cjs) builds a Release publish, launches Lensarr with an empty temporary data directory and creates an administrator in Chrome. It configures the test connection and initial import through Lensarr's authenticated HTTP API. [The fixture](../tests/browser/cleanup-lab.cjs) creates separate, offline Docker networks, generates silent videos and puts them into temporary filesystems inside newly created servers. It accepts no live media URL, library mount or provider token. It never uses your existing Lensarr database.

For each provider the test selects a movie in the browser, creates a draft, prepares a zero-day plan with no recipients, confirms the external notice step, opens the review, checks the path and tests the typed confirmation. It marks the first movie watched **after review** and verifies the file survives. It then approves another movie, verifies exactly one DELETE, checks the History result and compares the remaining physical files with the expected list.

On Jellyfin the test also selects S01E02 in the Episodes view. It verifies the reviewed path and the single episode DELETE, then checks that S01E01, S01E03 and the three remaining movies still exist. Jellyfin assigns the series a new import date, so the fixture sets the series date to 2001 through Jellyfin’s admin API before Lensarr imports it. The normal minimum-age policy applies.

Finally the test withdraws write permission on a third generated movie and its folder **inside each temporary container**, after the review is open. It requires one rejected DELETE, an unchanged file list and a **Verification required** warning in History. A fourth movie remains untouched throughout. An unexpected inventory request, a second DELETE or a changed sync timestamp fails the run. Review and History screenshots are saved in `artifacts/cleanup-smoke/`.

The ordinary unit and browser suites do not run this opt-in destructive fixture. If using a previously built publish, set `LENSARR_WEB_TEST_PUBLISH_PATH` to that directory. Leave it unset to test your checkout.

### Observed behavior

The starting revision was `a357a6d`. Both servers could already delete a simple movie with a working administrator connection. These are observed HTTP request counts from isolated one-movie plans after the initial import. They include review, validation and the DELETE. The baseline runs had one Jellyfin account.

| Server | Original review + execution | Scoped review + execution | Whole-library imports during cleanup |
| --- | ---: | ---: | ---: |
| Plex 1.43.6.11212-fa660d0cd | 8 + 12 | 2 + 6 | 2 → 0 |
| Jellyfin 12.4.0, one user | 9 + 16 | 2 + 9 | 2 → 0 |
| Jellyfin 12.4.0, with a second restricted user | Playback check returned 404 | 2 + 10 | 0 after the change |

These counts describe the fixtures. Periodic playback sampling and artwork displayed in the browser can add separate requests. Actual work grows with selected titles, affected servers, episode counts and Jellyfin users. The TV inventory check can read all episodes **in a selected series**, including siblings needed to verify a shared file or parent rule. A separate disposable Plex API test deleted only S01E02 while retaining S01E01 and S01E03. That test supplied a synthetic older parent date. The automated Plex browser check covers movies.

In the read-only fixture, Plex returned HTTP 400 and Jellyfin returned HTTP 500 at the **File deletion** step. The files stayed on disk. Those status codes have multiple causes. If you see one, first distinguish a failure during **Inventory verification** from a failed delete. For the latter, check the media server's deletion setting, operating-system service account, writable mount and parent directory permissions. Giving Lensarr direct write access to your media does not correct a provider permission problem.

### Review time

A seven-case local browser run with generated media and zero waiting days reached a current review in 460–1,023 ms from notice confirmation. The history API showed each outcome within 584 ms of execution confirmation, including the episode and read-only cases. The test checks that API every 400 ms. These timings illustrate one run on this host.

A separate Release-mode comparison used the same synthetic catalog for both versions. It contained 400 candidate movies, 41 series, 898 episodes and an unrelated movie with 2,000 history events. The simulated provider had no network delay. Timing covers review preparation through loading the manifest, excluding draft creation, notice delivery, display and execution.

| Selection | `a357a6d` | Scoped review | Full provider imports |
| --- | ---: | ---: | ---: |
| One movie | 3,814 ms | 79 ms | 1 → 0 |
| All 441 candidates | 4,347 ms | 252 ms | 1 → 0 |

The [performance test](../tests/DavidHome.Lensarr.Tests/CleanupReviewLatencyTests.cs) verifies one server probe, the exact eligible titles, no sync and no deletion. After the [Release test build](../README.md#develop-and-test), run it with

```bash
python3 scripts/test-profile.py performance --method DavidHome.Lensarr.Tests.CleanupReviewLatencyTests.RepresentativeFinalReviewProbesOnceWithoutImporting
```

## First installation and controlled trial

1. Build the checkout under review with `docker compose up --build -d` or follow the [Docker guide](../README.md#run-in-docker). Complete administrator setup privately and retain the data volume, including the encryption keys. Demo mode exercises the interface and simulates operations. Use a separate, non-demo instance for the real trial.
2. In **Settings → Connections**, add one test server and restrict the connection to a disposable library. Run an initial sync. Check the server identity, library, import errors and activity in **Sync status**. Keep normal imports scheduled. A failed or overdue media-server sync still blocks deletion.
3. Verify that Plex or Jellyfin itself can remove a disposable copy and has write access to its media directories. Enable deletion for that connection in Lensarr. Lensarr calls the server API and needs no filesystem mount of the library. If two servers manage the same files, configure shared media or explicit root mappings and check ownership before enabling either connection.
4. In **Library cleanup**, choose the age and activity criteria and refresh the preview. Use **Show ineligible titles** to diagnose missing rows. Recently added episodes, unfinished playback, an active plan, a preservation rule, or a pending keep request can block selection.
5. Create a draft and choose **Prepare notices**. The default wait is seven days. Use zero days for your isolated test. A zero-day plan still requires any configured notices. For real recipients, send through SMTP or deliver the exports before confirming **NOTICES SENT**. Waiting starts after delivery is accepted or explicitly confirmed.
6. In **Active plans**, open **Review deletion**. Wait for **Current**, check the exact actions and file paths, then type **DELETE MEDIA** only when every eligible title on every page can be removed. The review lasts at most 15 minutes and authorizes one execution. Closing the dialog leaves preparation running.
7. Check **History** and the files on the provider. Single-title plans show their title, finish time and any recorded failure or skip reason. Expand the plan for the individual operations. A successful API submission records provider acceptance. Lensarr cannot independently verify a NAS filesystem. A rejected request may require correcting permissions. If an outcome is uncertain, verify the files and monitoring state before resolving it. Never blindly resubmit a timed-out delete.

## Coverage across the application

| Area | What works in the checkout | Limit of the evidence |
| --- | --- | --- |
| Installation and access | The AMD64 container starts as a non-root user. Health, readiness, first administrator setup, login and desktop and mobile navigation passed. Replacing a non-demo container with another using the same volume retained the administrator and active session. | Linux and a local Docker Engine were used. Back up and restore the data directory, including its keys, on the intended host before relying on it. |
| Reporting | The demo and test suites exercise synchronization, the overview, media, playback history, people, duplicate matching, preservation rules and exports. The disposable servers also exercise real imports and post-review playback. | Compare counts, history coverage, mapped accounts and shared paths with your actual servers. A missing playback source can affect which titles qualify. |
| Notices and keep decisions | Browser tests exercise recipient access, links, requests, administrator decisions and cancelled plans. Delivery tests cover acceptance, retry and uncertain outcomes. | The destructive trial uses external confirmation with no recipients. It does not prove real email delivery or that your public links are reachable. |
| Optional services | Automated fixtures cover provider responses, manager operations and AI rule selection. [Provider capabilities](provider-capabilities.md) describes the evidence and permissions for each integration. | No live Tautulli, Seerr, Radarr, Sonarr, mail or AI credentials were used. Enable only the integrations needed for your installation. |
| Delivery | The initial push to GitHub failed workflow lint. This branch fixes that failure, builds from a clean checkout and produces a runnable local container. | Publishing a release image and validating deployment require an approved merge and successful release workflow. |

## Diagnosing a blocked plan

- **No candidates** — Check the selected libraries, minimum age, never-played setting, preservation rules and the exclusion reason for the title. Check for an existing active plan.
- **Still waiting** — Check accepted notices, the recorded deadline, any delivery failures and changes in recipient access. Resolve the hold shown on the plan.
- **Confirmation disabled** — Wait for a current review with eligible titles, load its title page and check the exact file paths. Refresh expired checks. Type the complete confirmation only after reviewing the whole selection.
- **No changes or verification required** — Open the History record and inspect the failing operation and provider. If playback or metadata changed, reassess the title. If the provider rejected the request, check that server's logs and file permissions. Resolve uncertain outcomes only after checking both the files and monitoring state.

## Remaining work by priority

| Priority | Before | What remains |
| --- | --- | --- |
| High | Real library cleanup | Validate the actual claimed Plex owner account or Jellyfin API key, deletion settings, filesystem permissions, backup restore and one expendable file on each storage root. The test used unclaimed Plex on a private network. It does not validate your server configuration. |
| High | Shared or managed media | Confirm all copies and aliases are represented. A scoped check cannot discover every newly created, unrelated alias between ordinary imports. Run a fresh import after moving files or changing mappings. Verify Radarr/Sonarr unmonitoring separately if enabled. |
| High | Sending real notices | Verify canonical account mapping, per-library access, delivery to a test inbox, public HTTPS notice links, keep requests and cancellation. Isolated SMTP and browser coverage do not establish delivery through your mail provider. |
| Medium | Large plans | Measure on a representative copy of your own data. Live checks still cost one or more requests per title and per user. Long-running imports can occupy the operation queue. Start with small batches and check the first outcomes. |
| Medium | Release and hosting | Validate the pull request, then publish from an approved merge. Configure GHCR visibility and any self-hosted deployment runner separately. The [deployment guide](deployment.md) covers the opt-in deploy switch. |
| Follow-up | Long-term compatibility | Recheck the provider contracts when updating Plex or Jellyfin. Large ambiguous Jellyfin search results and unprovable library membership intentionally stop the operation. Optional history, request, AI and manager integrations have separate credentials and need their own installation tests. |

See the [API contract](application-api.md#preservation-and-cleanup), [provider details](provider-capabilities.md) and [validation notes](validation.md) for deeper checks.
