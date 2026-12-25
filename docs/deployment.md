# GitHub Actions, GitVersion and deployment

The [workflow](../.github/workflows/build.yml) validates the application on pushes and pull requests. Successful pushes to `main`, `release/*` or `hotfix/*` publish an AMD64 image to `ghcr.io/<owner>/lensarr`, using the lowercase GitHub owner. An optional self-hosted runner deploys the exact tested image digest.

## Versions and channels

[GitVersion.yml](../GitVersion.yml) and the pinned [.NET tool manifest](../.config/dotnet-tools.json) define the version policy:

| Branch | Semantic version | Moving image tag | Deployment environment |
| --- | --- | --- | --- |
| `main` | Final, for example `0.1.1` | `latest` | `production` |
| `release/*` | Beta, for example `0.2.0-beta.2` | `beta` | `beta` |
| `hotfix/*` | Final, for example `0.2.1` | `latest` | `production` |
| Other branches / pull requests | Validation only | None | None |

The initial untagged release is seeded at `0.1.0`. Main and hotfix default to patch increments after a published stable tag. Release branches default to a minor increment; a name such as `release/0.2.0` supplies the intended upcoming release version. Hotfix names can describe the correction, such as `hotfix/login-error`; their version comes from stable history. `+semver: minor` or `+semver: major` in commit messages can request a larger increment.

Every published image receives its exact semantic-version tag and a `sha-<commit>` tag. The workflow writes `v<SemVer>` into Git after publishing. These Git tags are necessary to advance stable versions in [GitVersion continuous deployment](https://gitversion.net/docs/reference/modes/continuous-deployment/). Retrying the same tagged commit retains the version. Beta calculations also retain their `beta` label when a release branch starts at a stable tagged commit.

Merge hotfix branches back into main so later builds share their release history. A new merge commit on main can produce the next stable patch. Publication is serialized, and the script rejects a version already tagged for a different commit or a stable version that would move `latest` backwards. Update an outdated branch from the latest stable history instead of retagging an existing release.

The calculated version is supplied to .NET publish and OCI image labels. `/health` reports the embedded semantic version. Local builds use `0.0.0-local`; they do not calculate or publish Git versions automatically.

## Enable image publication

1. Push the repository to GitHub with `main` as its default branch.
2. Enable Actions. The publish job requires `contents: write` for version tags and `packages: write` for GHCR. Organization or tag rules must permit these operations by the workflow.
3. Push a change to an eligible branch. Tests, formatting and the container health/version check must pass before publication.
4. Set the GHCR package visibility to public if community users should pull without credentials. GitHub packages start private unless configured otherwise. See [publishing container images](https://docs.github.com/en/actions/tutorials/publish-packages/publish-docker-images).

The workflow uses the scoped `GITHUB_TOKEN`; no registry password or personal access token is required for publication. Pull requests run on GitHub-hosted runners and cannot publish or deploy.

## Enable automatic host deployment

Set the repository Actions variable **`LENSARR_DEPLOY_ENABLED=true`**. Leaving it unset still builds and publishes images.

Create GitHub environments named **`production`** and **`beta`**. Register a Linux AMD64 self-hosted runner on each target Docker host with the corresponding custom label:

- Production: `lensarr-production`
- Beta: `lensarr-beta`

The standard `self-hosted`, `Linux` and `X64` labels must also be present. Keep the runner current. It needs Docker Engine, Docker Compose v2 with `--wait` support, Git, Bash, Python 3, curl, and access to the Docker daemon. The host deployment job pulls images; it does not need the .NET SDK or Node.js.

Set these variables independently in each environment:

| Variable | Production default | Beta default | Purpose |
| --- | --- | --- | --- |
| `LENSARR_DEPLOY_PROJECT` | `lensarr` | `lensarr-beta` | Compose project identity |
| `LENSARR_DATA_VOLUME` | `lensarr-data` | `lensarr-beta-data` | Persistent database and key-ring volume; defaults to `<project>-data` |
| `LENSARR_PORT` | `8080` | `8081` | Published host port |
| `LENSARR_SECURE_COOKIES` | `false` | `false` | Set `true` when serving through HTTPS |
| `LENSARR_APPLICATION_URL` | Empty | Empty | Public application URL override; blank uses the saved Reporting & email preference |
| `LENSARR_SYNC_HISTORY_RETENTION_DAYS` | `30` | `30` | Import diagnostic retention, 1–3650 days; library and playback data are preserved |

For an existing installation, set `LENSARR_DATA_VOLUME` to its **existing volume name** before enabling deployment. Changing the name starts with a different database and key ring. Beta and production must use separate volumes and ports, including when the runners share a Docker host.

The deploy job logs into GHCR with its scoped read token, checks that its digest still represents the current `latest` or `beta` channel, pulls `image@sha256:...`, updates the container through [compose.deploy.yaml](../compose.deploy.yaml), waits for `/ready` to report completed preparation/recovery, then verifies `/health` against the published semantic version. HTTP liveness can become available before reporting is operational. Superseded queued jobs exit without changing containers. Secrets and settings remain in the persistent application volume. Set your public URL in application settings after initial setup, or configure `LENSARR_APPLICATION_URL` in the GitHub environment. The workflow passes it through Compose as `Reporting__ApplicationUrl`; it takes precedence and makes the Settings field read-only without overwriting the stored preference. Removing the override restores that stored preference after container recreation. The workflow does not delete volumes.

If health verification fails, the job fails for operator review. It does not automatically roll back a potentially migrated database. Use a known image digest and a compatible full data-volume backup when recovery requires it.

Use environment deployment branch rules to allow main/hotfix branches in production and release branches in beta. Required reviewers are optional if your hosting policy calls for them; the repository does not impose an approval step. [GitHub environment configuration](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments).

## Checks and local verification

The default GitHub Actions job builds and audits the frontend, checks file organization and formatting, publishes the .NET host locally, verifies test discovery, runs the unit profile and validates the Compose files. Integration, browser, performance and tooling profiles are available through manual workflow dispatch. The tooling fixtures use disposable repositories to test GitVersion without modifying the project's tags.

```bash
dotnet tool restore
python3 scripts/test-profile.py tooling
python3 scripts/test-profile.py unit
```

Image publication requires an eligible push or workflow dispatch. Pull requests run checks without publishing or deploying an image. For the isolated Plex and Jellyfin trial, see the [cleanup readiness guide](cleanup-readiness.md).
