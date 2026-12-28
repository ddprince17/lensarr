# Lensarr

Lensarr is a self-hosted dashboard for **Plex and Jellyfin**. See what people watch, find movies and shows that take up space, and review the exact files you could remove. Connect either server or use both.

[Docker run](#option-1-docker-run) · [Docker Compose](#option-2-docker-compose) · [First sync](#connect-your-library) · [Latest release](https://github.com/ddprince17/lensarr/releases/latest) · [Container image](https://github.com/ddprince17/lensarr/pkgs/container/lensarr)

![Lensarr Overview with sample Plex and Jellyfin data, viewing activity, watch hours and active viewers](docs/images/overview.png)

## What you can do

- **Understand viewing habits.** See popular titles, recent activity and time watched. Lensarr distinguishes recorded playback from estimates and missing history.
- **Find space to reclaim.** Filter by library, age, size or activity. Inspect a movie, a whole series, a season or individual episodes.
- **Protect favorites.** Preserve individual titles or set rules for collections, genres, ratings and other metadata.
- **Ask before removing anything.** Share personalized removal notices, review requests to keep items and choose a waiting period.

**Deletion is off by default.** You can use all the reporting features without enabling it. When you approve a cleanup, Plex or Jellyfin removes the files through its own API. Lensarr needs no access to your media folders.

## Run in Docker

Lensarr runs on **Linux AMD64 (x86-64)** and **Linux ARM64 (64-bit ARM)**. Both use the same image tag. Docker automatically selects the right build for your host.

The app includes its own database. You need one persistent volume, a free port and a network route to your media server. Choose **one** of the following options. Neither requires a source checkout.

### Option 1. Docker run

```sh
docker run -d \
  --name lensarr \
  --restart unless-stopped \
  -p 127.0.0.1:8080:8080 \
  -v lensarr-data:/data \
  ghcr.io/ddprince17/lensarr:latest
```

Open [http://localhost:8080](http://localhost:8080) on the Docker host and [create your workspace](#connect-your-library).

### Option 2. Docker Compose

Save this as `compose.yaml` in a new directory. You can also download the [full Compose file](https://github.com/ddprince17/lensarr/releases/latest/download/compose.yaml) pinned to the latest stable release.

```yaml
services:
  lensarr:
    image: ghcr.io/ddprince17/lensarr:latest
    restart: unless-stopped
    ports:
      - "127.0.0.1:8080:8080"
    volumes:
      - lensarr-data:/data

volumes:
  lensarr-data:
    name: lensarr-data
```

Run this command in the same directory, then open [http://localhost:8080](http://localhost:8080).

```sh
docker compose up -d
```

Both examples listen only on the Docker host. If port 8080 is busy, change the mapping to `127.0.0.1:8090:8080` and open port 8090 instead. For a remote host, use an SSH tunnel such as `ssh -L 8080:127.0.0.1:8080 user@server` for private setup. Before sharing Lensarr, configure [HTTPS and secure cookies](docs/administration.md#networking-and-https).

<details>
<summary>Install from GitHub Releases without a registry connection</summary>

Download `compose.yaml`, `SHA256SUMS` and **one** image archive from the [same release](https://github.com/ddprince17/lensarr/releases/latest). Run `uname -m` on the Linux Docker host to choose the archive.

| Host architecture | Download |
| --- | --- |
| `x86_64` (AMD64) | `lensarr-linux-amd64.tar.gz` |
| `aarch64` or `arm64` (ARM64) | `lensarr-linux-arm64.tar.gz` |

Transfer the three files to an empty directory on the Docker host and run

```sh
sha256sum --check --ignore-missing SHA256SUMS &&
docker load --input lensarr-linux-*.tar.gz &&
docker compose up -d --pull never
```

Check that both downloaded files show `OK`. The checksum command skips the archive for the other architecture. The downloaded Compose file uses the exact version included in the archive.

</details>

<details>
<summary>Explore the demo without connecting a media server</summary>

```sh
docker run --rm -p 127.0.0.1:8081:8080 \
  -e Reporting__DemoMode=true \
  ghcr.io/ddprince17/lensarr:latest
```

Open [http://localhost:8081](http://localhost:8081) and create a temporary administrator. The demo uses sample data and simulates deletion. Press Ctrl+C in the terminal to discard the demo. It uses its own temporary storage.

</details>

## Connect your library

1. Choose an administrator username and password, then select **Create workspace**. The first person to complete setup becomes the administrator. There are no default credentials.
2. Open **Settings → Connections** and add your server.
   - **Plex** — choose **Sign in with Plex**, sign in as the server owner and select your server. You can also enter a reachable server URL and token manually.
   - **Jellyfin** — enter your server URL and an administrator API key from **Dashboard → API Keys**.
3. Choose the libraries to import or leave the library IDs empty to import all movie and TV libraries. Leave deletion disabled. Select **Test & save connection**.
4. Choose **Overview → Sync library**. Check **Sync status** for progress and warnings. The first import can take longer while Lensarr collects history and artwork.
5. Open **Media library** and pick a title to see its files and viewing history. Use **People** to check account matches and **Overview** to compare time periods.

Inside the container, `localhost` points to Lensarr. Use your media server’s LAN address, such as `http://192.168.1.20:8096`, or a service name such as `http://jellyfin:8096` on a shared Docker network.

### Optional connections

| To add | Use |
| --- | --- |
| More detailed Plex playback history | Tautulli linked to the Plex server it monitors |
| Historical Jellyfin session durations | The Jellyfin Playback Reporting plugin |
| Requests and requester information | Seerr |
| Unmonitoring before deletion | Radarr for movies or Sonarr for series |
| Email notices | SMTP under **Settings → Reporting & email** |

Lensarr can only report activity that providers still retain or that it has observed. A missing play history does not prove nobody watched a title.

## Review a cleanup

Start with a disposable copy in a test library. [The controlled trial guide](docs/cleanup-readiness.md#first-installation-and-controlled-trial) walks through the entire process.

1. Verify the import and configure **Preservation rules**. If Plex and Jellyfin use the same files, [link the shared connections](docs/user-guide.md#shared-media-connections) before reviewing space estimates.
2. For a real deletion, confirm your media server can delete the test file and enable deletion for that connection in Lensarr. Keep a separate, recoverable media backup.
3. Open **Library cleanup**, choose criteria, select a title and choose **Create draft**. Review **Prepare notices**, recipients and the wait, which defaults to seven days. Deliver any required notices and resolve keep requests.
4. When the plan is ready, choose **Review deletion**. Lensarr checks the selected titles and affected servers without importing the entire library again. The end of the wait never triggers deletion on its own.
5. Wait for **Current** and review the file paths and actions on **every page**. Typing `DELETE MEDIA` confirms all eligible items in the plan. Check **History** and verify the files on your server.

**Lensarr has no recycle bin.** If the result is uncertain, verify the files and monitoring state before taking further action.

## Updates and backups

Stop Lensarr and back up the **entire `lensarr-data` volume**, including `/data/keys`, before updating. It contains your accounts, database, settings and encryption keys. Run only one Lensarr instance per data volume. Avoid `docker compose down -v` on an installed workspace because it removes the volume.

- **Compose** — run `docker compose pull` and `docker compose up -d`. If you downloaded the pinned Compose file, update its image version first.
- **Docker run** — run `docker pull ghcr.io/ddprince17/lensarr:latest`, stop and remove the old container with `docker stop lensarr && docker rm lensarr`, then repeat the [original command](#option-1-docker-run) using the same volume.

`latest` tracks stable builds. To pin a version, replace `:latest` with an exact image tag from [GitHub Releases](https://github.com/ddprince17/lensarr/releases), such as `:0.1.1`. GitVersion calculates the version from Git history. GitHub Releases creates the matching `v0.1.1` tag on the tested commit. [Release policy and automation](docs/deployment.md#versions-and-channels) explains patch increments, beta builds and retries.

**Upgrading from 0.1.0 on ARM64?** That release was AMD64-only. Use `latest` or version `0.1.1` or later and remove any `platform: linux/amd64` line from your old Compose file so Docker selects ARM64.

## Troubleshooting and further reading

- **App still starting?** Check [readiness](http://localhost:8080/ready) and [version](http://localhost:8080/health). Use `docker logs lensarr` or `docker compose logs lensarr` for startup errors.
- **Library empty?** Check the server address, credentials and selected libraries in **Settings → Connections**. Open **Sync status → View details** for the failing import.
- **Title missing from cleanup?** Choose **Show ineligible titles** to inspect protections, recent activity, access or an existing plan.

[User guide](docs/user-guide.md) · [Administration](docs/administration.md) · [Provider capabilities](docs/provider-capabilities.md) · [Build and test](docs/development.md) · [API](docs/application-api.md) · [Report an issue](https://github.com/ddprince17/lensarr/issues)

Licensed under the [MIT License](LICENSE).
