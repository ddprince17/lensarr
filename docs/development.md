# Develop and test Lensarr

For a ready-to-run image, use the [installation guide](../README.md#run-in-docker). Run these commands from the repository root to build from source.

## Local Docker build

The [build override](../compose.build.yaml) uses the local Dockerfile and tags the result as `lensarr:local`. Use a dedicated volume and project name to keep development separate from an installed workspace.

```bash
LENSARR_PORT=5080 LENSARR_DATA_VOLUME=lensarr-dev-data docker compose -p lensarr-dev -f compose.yaml -f compose.build.yaml up --build -d
```

Open [localhost:5080](http://localhost:5080). To stop it, run `docker compose -p lensarr-dev -f compose.yaml -f compose.build.yaml down`. Build only from a checkout with safe application settings. Docker copies the application configuration into the image.

## Build the web host and tests

Requires .NET 10 SDK and Node.js 24.

```bash
cd src/DavidHome.Lensarr/Frontend
npm ci
npm run format:check
npm run test:build
npm run test:startup
npm run test:sync
npm run test:artwork
npm run test:cleanup
npm run test:dashboard
npm run test:listings
npm run test:people
npm run test:media
npm run test:requesters
npm run test:settings
npm run test:preservation
npm run build
cd ../../..
dotnet restore DavidHome.Lensarr.sln --locked-mode
dotnet tool restore
dotnet build tests/DavidHome.Lensarr.Tests --no-restore -c Release -m:1
python3 scripts/test-profile.py unit
Reporting__DemoMode=true dotnet run --project src/DavidHome.Lensarr --urls http://localhost:5080
```

Create your administrator account in the browser on first launch. Use a separate `Reporting__DataPath` to run multiple development instances. `npm run watch` rebuilds frontend assets during development.

`npm run build` generates minified JavaScript, CSS and HTML in `wwwroot/dist`, including the HTML inside Lit template strings. Terser handles JavaScript; a production-only template loader compacts embedded markup while preserving Lit bindings, property-name case, inline word spacing and preformatted text. This follows [Lit’s production guidance](https://lit.dev/docs/tools/production/). Content-hashed bundle names invalidate older cached assets. Production builds enforce a 250 kB asset limit and a 300 kB entry-point limit. Build the frontend before building or publishing the .NET host; GitHub Actions and the Dockerfile already follow this order. The host uses [ASP.NET Core static assets](https://learn.microsoft.com/en-us/aspnet/core/fundamentals/static-files?view=aspnetcore-10.0) for precompressed Gzip/Brotli delivery and ETags. Hashed bundles can be cached for a year; the entry page revalidates to pick up new bundle names. Development watch builds remain unminified. After rebuilding frontend assets locally, rebuild and restart the .NET host so its static-asset manifest and precompressed files match the new bundle names.

## Test profiles

Required CI runs the .NET unit profile, frontend tests and release checks. `tests/test-profiles.json` explicitly classifies every fully qualified test method; `tests/unit.runsettings` is also the default for plain `dotnet test`. An explicit `dotnet test --filter ...` is an on-demand override rather than an intersection with the default; use the profile runner when you need its full inventory audit. Unit tests use pure rules and small in-memory collaborators. Real SQLite, hosted HTTP, DI wiring, filesystem/process, browser, scale/allocation and performance tests remain available on demand even when they are fast or verify security boundaries. No test bodies, timing budgets or assertions are disabled.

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

## Architecture and API

The solution follows the adjacent DavidHome reference: `src/` projects for Models, Contracts, Core, storage, integrations, AI, notifications and the web host; `tests/`; central package versions; DI extension methods; and a host-local Webpack frontend. Each C# type has its own file. Details are in [architecture](architecture.md), [the implementation plan](implementation-plan.md), [the application API](application-api.md), [coding standards review](code-review.md), and [validation results](validation.md).

The application API uses `/api/v1`, with URL-based versioning from `Asp.Versioning.Mvc`. Update external API clients that previously used `/api/...`; the frontend already uses the versioned routes. `/health` stays outside API versioning. API contract versions are independent of GitVersion's beta and final application releases.

API listings return `items`, `hasMore`, `nextCursor`, and `pageSize`. Pass the returned cursor with the same filters and page size to read the next page. Start again without a cursor after changing filters; exact totals and numeric page offsets are not required. Cursors expire after seven days.

Frontend source uses separate Lit components in `components/`, screens in `pages/`, dialog bodies in `dialogs/`, feature state/actions in `controllers/`, API transport in `services/`, and individual types in `models/`. `app.ts` only loads the shell and styles. Run `npm run format` to format TypeScript, Lit templates and CSS; CI checks formatting, file organization, strict types and unused imports.

`IExceptionRuleInterpreter` is the small extension point for another provider. Add a separate implementation and DI registration returning the same `RuleDraft`; the core rule validation and review process remain unchanged. No general-purpose agent or multi-provider framework is required.

See [GitHub Releases and deployment](deployment.md) for the GitVersion policy and the steps that publish each tested image.
