# GitHub Actions, GitVersion and deployment

Installing Lensarr? Use the [Docker run or Compose guide](../README.md#run-in-docker). This page covers publishing new versions and optional deployment to a managed host.

The [workflow](../.github/workflows/build.yml) validates the application on pushes and pull requests. Successful pushes to `main`, `release/*` or `hotfix/*` publish one image for Linux AMD64 and ARM64 to `ghcr.io/<owner>/lensarr` and create a [GitHub Release](https://github.com/ddprince17/lensarr/releases). An optional self-hosted runner deploys the tested digest.

## Versions and channels

[GitVersion.yml](../GitVersion.yml) and the pinned [.NET tool manifest](../.config/dotnet-tools.json) define the version policy.

| Branch | Semantic version | Moving image tag | Deployment environment |
| --- | --- | --- | --- |
| `main` | Final, for example `0.1.1` | `latest` | `production` |
| `release/*` | Beta, for example `0.2.0-beta.2` | `beta` | `beta` |
| `hotfix/*` | Final, for example `0.2.1` | `latest` | `production` |
| Other branches / pull requests | Validation only | None | None |

The initial untagged release is seeded at `0.1.0`. Main and hotfix default to patch increments after a published stable tag. Release branches default to a minor increment; a name such as `release/0.2.0` supplies the intended upcoming release version. Hotfix names can describe the correction, such as `hotfix/login-error`; their version comes from stable history. `+semver: minor` or `+semver: major` in commit messages can request a larger increment.

## How both architectures reach the same tags

The [image workflow](../.github/workflows/images.yml) runs on native GitHub-hosted runners for AMD64 (`ubuntu-24.04`) and ARM64 (`ubuntu-24.04-arm`). Pull requests build and test both images locally on those runners, without logging into GHCR. An eligible release follows these steps after the application checks pass.

1. Calculate the version once with GitVersion and the full Git history. [Version validation](../scripts/prepare-release.py) checks the branch, version and source commit. Both builds embed this version in the .NET application and OCI labels.
2. Build each Linux image and upload it to GHCR by digest without a release tag. On each native runner, [check the image](../scripts/test-container-image.sh) for the expected architecture, revision and version. Start the container, wait for `/ready` and confirm the version reported by `/health`. Save the tested image for offline installation.
3. Once **both** jobs succeed, [combine their digests](../scripts/publish-release.sh) in an OCI image index. Check that the index contains exactly the tested `linux/amd64` and `linux/arm64` manifests before and after publishing the version and `sha-<commit>` tags.
4. Run [`gh release create`](https://cli.github.com/manual/gh_release_create) with `v<SemVer>` and the full tested commit as `--target`. GitHub Releases creates the Git tag and publishes generated release notes, a version-pinned `compose.yaml`, `lensarr-linux-amd64.tar.gz`, `lensarr-linux-arm64.tar.gz` and `SHA256SUMS`. Beta builds are marked as pre-releases.
5. Verify the Git tag target, release assets and index digest in the release notes. Move `latest` or `beta` to that same index and verify its digest.

Docker selects the matching image when pulling any of those tags. For a fixed reference that works on both architectures, copy the index digest from the release notes. To inspect the current stable image, run

```sh
docker buildx imagetools inspect ghcr.io/ddprince17/lensarr:latest
```

The first multi-platform version is `:0.1.1`, tagged `v0.1.1` on GitHub. The original `:0.1.0` image supports AMD64 only. [GitVersion](https://gitversion.net/docs/reference/modes/continuous-deployment/) reads the release tags on every build. Do not pre-create the tags. A retry of the same published commit checks the existing release, pulls the versioned image on both native runners and repeats the checks. It can restore the channel tag without replacing the version or creating another release.

Merge hotfix branches back into main so later builds share their release history. A new merge commit on main can produce the next stable patch. Publication is serialized, and the script rejects a version already tagged for a different commit or a stable version that would move `latest` backwards. Update an outdated branch from the latest stable history instead of retagging an existing release.

Local source builds use `0.0.0-local` and never publish automatically.

## Enable image publication

1. Push the repository to GitHub with `main` as its default branch.
2. Enable Actions. The publish job requires `contents: write` for GitHub Releases and tags and `packages: write` for GHCR. Organization or tag rules must permit these operations by the workflow.
3. Push a change to an eligible branch. Tests, formatting and the container checks on both native runners must pass before publication.
4. After first publication, check [package visibility](https://docs.github.com/en/packages/learn-github-packages/configuring-a-packages-access-control-and-visibility). For anonymous pulls, set the container package to **Public** and verify the image from a signed-out Docker client. The public repository and package have separate visibility settings.

The workflow uses the scoped `GITHUB_TOKEN`; no registry password or personal access token is required for publication. Pull requests run on GitHub-hosted runners and cannot publish or deploy.

## Enable automatic host deployment

Set the repository Actions variable **`LENSARR_DEPLOY_ENABLED=true`**. Leaving it unset still builds and publishes images.

Create GitHub environments named **`production`** and **`beta`**. Register a Linux AMD64 or ARM64 self-hosted runner on each target Docker host. Assign the corresponding custom label.

- Production: `lensarr-production`
- Beta: `lensarr-beta`

Keep the standard `self-hosted` and `Linux` labels. The runner needs Docker Engine, Docker Buildx with `imagetools inspect`, Docker Compose v2 with `--wait` support, Git, Bash, Python 3, curl and access to the Docker daemon.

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

The deploy job logs into GHCR with its scoped read token, compares the tested index digest with the current `latest` or `beta` index in GHCR, pulls `image@sha256:...`, updates the container through [compose.deploy.yaml](../compose.deploy.yaml), waits for `/ready` to report completed preparation/recovery, then verifies `/health` against the published semantic version. HTTP liveness can become available before reporting is operational. Superseded queued jobs exit without changing containers. Secrets and settings remain in the persistent application volume. Set your public URL in application settings after initial setup, or configure `LENSARR_APPLICATION_URL` in the GitHub environment. The workflow passes it through Compose as `Reporting__ApplicationUrl`; it takes precedence and makes the Settings field read-only without overwriting the stored preference. Removing the override restores that stored preference after container recreation. The workflow does not delete volumes.

If health verification fails, the job fails for operator review. It does not automatically roll back a potentially migrated database. Use a known image digest and a compatible full data-volume backup when recovery requires it.

Use environment deployment branch rules to allow main/hotfix branches in production and release branches in beta. Required reviewers are optional if your hosting policy calls for them; the repository does not impose an approval step. [GitHub environment configuration](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments).

## Checks and local verification

The default GitHub Actions job builds and audits the frontend, checks file organization and formatting, publishes the .NET host locally, verifies test discovery, runs the unit profile and validates the Compose files. Integration, browser, performance and tooling profiles are available through manual workflow dispatch. Each validation job runs GitVersion in disposable repositories and tests the publication script with simulated network commands. The local release checks require Git, .NET, Python 3, Bash, jq, gzip, sha256sum and Docker Compose.

```bash
dotnet tool restore
python3 scripts/test-versioning.py
python3 scripts/test-release.py
python3 scripts/test-deployment.py
dotnet build tests/DavidHome.Lensarr.Tests -c Release
python3 scripts/test-profile.py tooling
python3 scripts/test-profile.py unit
```

Image publication requires an eligible push or workflow dispatch. Pull requests run checks without publishing or deploying an image. For the isolated Plex and Jellyfin trial, see the [cleanup readiness guide](cleanup-readiness.md).
