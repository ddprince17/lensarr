# Media Library Reporting implementation plan

Initial plan agreed on 2026-10-09. The owner accepted the recommended answers to both planning questionnaires. The screen labels below now match the current interface; see the [user guide](user-guide.md) for navigation and Settings tabs. Delivery-order notes describe the original implementation sequence.

## Agreed product and deployment choices

- One self-hosted community per installation; multiple optional connections.
- Plex or Jellyfin works independently. Both may connect to the same files.
- Current stable platform versions are the initial compatibility target.
- ASP.NET Core / C# on .NET 10, with Lit, TypeScript and Tailwind CSS.
- One AMD64 Docker image, SQLite and a persistent application-data volume.
- Local administrator/viewer accounts; optional OIDC is a future extension.
- Administrators see named viewing statistics. Viewers see their own statistics and anonymous totals.
- Movies and whole-series cleanup; retain episode-level viewing information.
- A detailed-session play requires two minutes of active viewing. Provider counters are separate evidence.
- SMTP and downloadable HTML/CSV reports; users can request that an administrator keep an item.
- Preview, administrator approval, configurable notice period, revalidation, then API deletion.
- Jellyfin Playback Reporting history can be imported when installed.
- Wizarr supplies membership and invitation insights; its current documented API has no playback feed. Aggregate plays only from playback evidence, never user/invitation/request totals.
- OpenAI interprets exclusion prompts into reviewable metadata rules. The model is configurable.

The development instance needs no NAS access or live service credentials. The owner's catalog contains approximately 870 movies and 123 series. Plex and Jellyfin share files; Radarr and Sonarr manage acquisition.

## Repository pattern

Follow `../davidhome-optimizely-virtualtext`: a root solution, `src` and `tests`, centralized build/package properties, Models/Contracts/Core separation, replaceable integrations/storage, dependency-injection extensions, and a web project's `Frontend` directory.

Planned projects:

```text
src/
  Directory.Build.props
  Directory.Packages.props
  DavidHome.MediaLibrary.Reporting.Models/
  DavidHome.MediaLibrary.Reporting.Contracts/
  DavidHome.MediaLibrary.Reporting.Core/
  DavidHome.MediaLibrary.Reporting.Storage.Sqlite/
  DavidHome.MediaLibrary.Reporting.Integrations/
    Plex/ Jellyfin/ Tautulli/ Seerr/ Wizarr/ Servarr/
  DavidHome.MediaLibrary.Reporting.AI.OpenAI/
  DavidHome.MediaLibrary.Reporting.Notifications.Email/
  DavidHome.MediaLibrary.Reporting/
    Frontend/
tests/
  Directory.Build.props
  Directory.Packages.props
  DavidHome.MediaLibrary.Reporting.Tests/
  browser/
docs/
```

The host composes services. Models have no provider dependencies. Contracts expose storage, media/history/request connectors, notification delivery and AI rule interpretation. Core implements matching, metrics, exclusions, cleanup and report workflows. Integration clients retain provider identifiers and return normalized evidence.

## Evidence and matching

Store source-reported catalog dates separately from the application's first-observed date. Preserve observation dates across rescans. Neither timestamps nor missing history prove that an item has never been played.

Keep source counters, detailed sessions, completion information and observed playback duration separate. Exclude pauses from active time where the source provides it. Missing measured duration remains unavailable. Optional, explicitly labeled Plex runtime and Jellyfin activity-interval estimates are separate from measured hours. Record source health, import coverage and uncertainty.

Tautulli is the preferred detailed source for its associated Plex server. Avoid adding Plex history to Tautulli history for overlapping coverage. Provider-native history remains useful when a detailed source is absent. Preserve historical evidence after a catalog item disappears.

Link people using stable provider IDs and explicit administrator mappings. Display names alone cannot establish identity. Match catalog titles by media type and provider IDs such as TMDB/TVDB/IMDb, while preserving individual editions and copies.

For shared storage, an administrator links media-server connections under **Settings → Connections → Configure → Shared media connections**. Matching filenames and extensions within a logical movie or numbered episode identify shared assets despite different directory layouts. Group membership is symmetric and removable from either connection. Known size conflicts, ambiguous filenames and partial overlaps block cleanup. Advanced root/path mappings remain available for folder-specific sharing. Content IDs group titles; file identity still requires a reviewed sharing assertion. The application uses provider metadata without mounting or hashing NAS files.

## Screens

| Sidebar label | Behavior |
| --- | --- |
| Overview | Popularity, unique viewers, watch hours with provenance, recent trends, source health and time filters. |
| Media library | Search/sort movies and series; open title details for provider copies, episodes, dates and viewing evidence. |
| People | Search/filter/paging, viewing activity and, for administrators, profile/account linking and duplicate review. |
| Library cleanup | Administrator cleanup conditions, affected titles/files, estimated space, exclusions and reviewed batches. |
| Preservation rules | Administrator title protection, nested metadata expressions, optional AI proposals and match previews. |
| Removal notices | Administrator recipient previews, requested/other sections, exports, sending and keep-request decisions; personal notices for viewers. |
| Sync status | Administrator per-connection progress, import history, processed counts, failures and technical diagnostics. |
| Settings | Administrator tabs: Connections, Reporting & email, AI assistance, Access & accounts, Activity log. |

Earlier working names Dashboard, Library, Cleanup, Exceptions and Reports refer to these screens. Account administration and audit records are Settings tabs; source project names and API resources do not imply additional menu items.

Use responsive tables, pagination, keyboard-accessible dialogs, dark/light themes and explicit empty/error states. Match the reference's Lit light-DOM components so compiled Tailwind utilities apply consistently. [Lit render-root documentation](https://lit.dev/docs/components/shadow-dom/), [Tailwind PostCSS documentation](https://tailwindcss.com/docs/installation/using-postcss).

## Cleanup workflow

Default candidate conditions: no recorded playback for 365 days, no new media for 90 days, usable history evidence, no active playback and no protection. Never-played candidates require a separate age condition and sufficient observation evidence.

For series, evaluate all episodes across connected servers. A recently added or played episode protects the series. Missing/failed imports and unidentified shared assets prevent execution. Manual protections and approved keep requests override cleanup conditions.

Each approved batch captures its rules, targets, source identities, asset fingerprint, affected users, approximate bytes and approval actor. Changing a batch requires a new preview. Notify users, honor the configured notice period, and require an administrator execution action. Immediately before each deletion, refresh relevant catalogs/history/sessions and recheck protections, asset identity and eligibility. Skip changed items. Persist per-target results and reconcile uncertain network outcomes before retrying.

Deletion operates through the configured server APIs. Optional Radarr/Sonarr connections can unmonitor affected titles before removing files, because continued acquisition can defeat cleanup. Do not delete Seerr request records: they are useful attribution history. One storage asset has one deletion owner; refresh other servers afterwards.

## Exclusions and AI

Support manually protected titles, expiry dates, genres, certifications, tags, collections and selected libraries. Dynamic rules also protect future matching additions. Unknown metadata remains visible for review.

For a prompt such as “protect children's movies, especially animated ones,” use family-related genres/tags/collections and appropriate certifications. Animation alone is insufficient. Show the interpreted rule, unresolved terms and matching items before saving it.

Use a small `IExceptionRuleInterpreter` contract with an OpenAI implementation. Send the prompt and supported metadata vocabulary, with no personal playback data. Receive a constrained JSON rule, validate every field/operator, evaluate locally, and require an administrator to save it. Handle refusal, unsupported rules and interrupted responses. [OpenAI Structured Outputs](https://developers.openai.com/api/docs/guides/structured-outputs).

Additional providers can implement the same contract later without a general-purpose AI orchestration framework. Keep AI optional; all manual/rule-based protections work without it.

## Reports and access

Every recipient report has exactly two title sections: “Your requested titles” and “Other planned titles.” Match imported Seerr requests by type/provider IDs and requester identity. Keep request/season/edition context where available. An absent match means no request was found in imported records, not proof that the person never requested it.

Include title, removal date, reason and an application link for a keep request. Restrict reports to entitled library content. Require explicit recipient mapping, validated email addresses and an administrator send action. Queue messages persistently; record SMTP acceptance separately from delivery guarantees. Support recipient HTML/CSV exports without SMTP.

## Operations and validation

Use encrypted stored connection credentials, a persistent key ring, masked settings responses, password hashing, cookie authentication, CSRF protection, login rate limits and administrator checks on every mutation. Restrict media connections to configured HTTP(S) destinations and preserve path-prefix support. No secrets in logs or exports.

Synchronization runs in a background worker with pagination, incremental checkpoints, bounded timeouts and per-source failures. Interrupted imports do not replace a complete catalog with a partial result. Only approved batches can execute; startup and scheduled synchronization are read-only toward media.

Provide Docker/Compose configuration, installation/backup instructions, a demo dataset that uses simulated connectors, reproducible frontend assets, and CI builds/tests. The image runs as an unprivileged user and needs application storage only.

Meaningful checks cover duplicate history imports, people/file matching, pause-aware metrics, incomplete history, newly added episodes, changed assets, protected titles, notice periods, repeated/partial deletions, report grouping, authorization, secret redaction, SQLite persistence and browser workflows. Live service compatibility must be verified against the deployed versions; deleting a real library is outside development validation.

## Delivery order

1. Solution, persistent models, account setup, configuration and frontend shell.
2. Catalog/history/request connectors, shared-file and identity matching, synchronization.
3. Dashboard/library/people views with provenance and source health.
4. Manual/dynamic exclusions and optional AI rule drafts.
5. Cleanup previews, approvals, keep requests and recipient reports.
6. Revalidated per-item/batch deletion, optional acquisition controls and audit outcomes.
7. Container packaging, browser/API checks, installation and API capability documentation.

Each phase contributes to the complete requested application; phases do not replace requested features with placeholders.

## Implementation outcome

The solution, provider adapters, analytics, reviewed cleanup, exceptions, notifications, local authorization, Lit/Tailwind interface, isolated demo, Docker/Compose files, CI and documentation are implemented. Unit, API and browser checks cover source overlap, shared files, deletion safeguards and report access. Production provider calls and an actual Docker build are separate environment validations; no production credentials or media files were used. The initial release is 0.1.0.

Wizarr targets the maintained `wizarrrr/wizarr` API, with explicit account linking. Plex cloud identifiers from Seerr are not silently equated to PMS account IDs. See [provider capabilities](provider-capabilities.md) and [architecture](architecture.md) for the final evidence and matching rules.
