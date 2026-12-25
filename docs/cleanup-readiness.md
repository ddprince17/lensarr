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
| The application waited for periodic tasks even after a direct administrator request | Multiple two-second intervals could elapse before a ready review appeared. | Wake the relevant worker on demand. Show fast checks promptly, then poll more slowly when the provider needs time. Scheduled recovery continues. |
| The UI exposed an outdated candidate list or an older review during background work | Released titles could appear missing. Typing during a refresh could be lost. | Reopen candidates with fresh ownership information. Confirmation requires the current plan revision, review generation and title page. The field stays disabled during checks. |

## Repeat the real-provider check

Run from the repository root on a Linux AMD64 host with local Docker Engine, the .NET 10 SDK, Node.js 24 and npm, GNU tar, FFmpeg and Chrome or Chromium. Allow access to the package registries for the initial build and image pulls. Set `LENSARR_CHROME_PATH` if Chrome is installed in a different location. The host must be able to reach its own Docker bridge addresses.

```bash
node tests/browser/cleanup-providers.cjs
```

The [browser test](../tests/browser/cleanup-providers.cjs) builds a Release publish, launches Lensarr with an empty temporary data directory and creates an administrator in Chrome. It configures the test connection and initial import through Lensarr's authenticated HTTP API. [The fixture](../tests/browser/cleanup-lab.cjs) creates separate, offline Docker networks, generates silent videos and puts them into temporary filesystems inside newly created servers. It accepts no live media URL, library mount or provider token. It never uses your existing Lensarr database.

For each provider the test selects a movie in the browser, creates a draft, prepares a zero-day plan with no recipients, confirms the external notice step, opens the review, checks the path and tests the typed confirmation. It marks the first movie watched **after review** and verifies the file survives. It then approves another movie, verifies exactly one DELETE, checks the History result and compares the remaining physical files with the expected list. The third movie must stay untouched. An unexpected inventory request or changed sync timestamp fails the run. Review and History screenshots are saved in `artifacts/cleanup-smoke/`.

The ordinary unit and browser suites do not run this opt-in destructive fixture. If using a previously built publish, set `LENSARR_WEB_TEST_PUBLISH_PATH` to that directory. Leave it unset to test your checkout.

### Observed behavior

The starting revision was `a357a6d`. Both servers could already delete a simple movie with a working administrator connection. These are observed HTTP request counts from isolated one-movie plans after the initial import. They include review, validation and the DELETE. The baseline runs had one Jellyfin account.

| Server | Original review + execution | Scoped review + execution | Whole-library imports during cleanup |
| --- | ---: | ---: | ---: |
| Plex 1.43.6.11212-fa660d0cd | 8 + 12 | 2 + 6 | 2 → 0 |
| Jellyfin 12.4.0, one user | 9 + 16 | 2 + 9 | 2 → 0 |
| Jellyfin 12.4.0, with a second restricted user | Playback check returned 404 | 2 + 10 | 0 after the change |

These counts describe the fixtures. Periodic playback sampling can add a separate session request. Actual work grows with selected titles, affected servers, episode counts and Jellyfin users. The TV inventory check can read all episodes **in a selected series**, including siblings needed to verify a shared file or parent rule. A separate disposable API exercise deleted only S01E02 on both servers and retained S01E01 and S01E03. That exercise supplied an older parent date to satisfy minimum-age rules for the newly created show. The repeatable browser command uses real movie dates.

### Review time

On the final local browser run, the two Jellyfin reviews became current in 950 and 394 ms and the two Plex reviews in 898 and 445 ms, measured from external notice confirmation. All four outcomes appeared in the history API within 0.6 seconds of execution confirmation. The test checks that API every 400 ms. These numbers describe a single local run with generated media and zero waiting days.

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
7. Check **History** and the files on the provider. A successful API submission records provider acceptance. Lensarr cannot independently verify a NAS filesystem. A rejected request may require correcting permissions. If an outcome is uncertain, verify the files and monitoring state before resolving it. Never blindly resubmit a timed-out delete.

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
