// Disposable Linux Docker fixtures for the opt-in browser smoke test. No existing server
// URLs, mounts, keys, Plex claims or incoming connections from outside the host are used.
const assert = require('node:assert/strict');
const { execFileSync } = require('node:child_process');
const { randomUUID } = require('node:crypto');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { setTimeout: delay } = require('node:timers/promises');

const images = {
  jellyfin: 'jellyfin/jellyfin@sha256:fea863d0cd9ec445985d9c75fc6ed64e38a1d2766cf0c250a33d553f4fc1b771',
  plex: 'plexinc/pms-docker@sha256:78be67b5a53da4ca21c9c78614486b9e54a39715f2c4eb558b451c7ff49e02ff',
};
const titles = ['Lake Test (2000)', 'Hill Test (2001)', 'Cloud Test (2002)', 'River Test (2003)'];
const root = '/media/lab/';
const file = name => root + 'movies/' + name + '/' + name + '.mkv';
const episodes = [1, 2, 3].map(n => root + 'tv/Echo Trail (1999)/Season 01/Echo Trail (1999) - S01E0' + n + '.mkv');
const docker = (...args) => execFileSync('docker', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'inherit'] }).trim();

async function until(check, description, seconds = 90) {
  const end = Date.now() + seconds * 1000;
  while (Date.now() < end) {
    const result = await check();
    if (result) return result;
    await delay(400);
  }
  throw new Error('Timed out waiting for ' + description);
}

function makeMedia(directory) {
  const sample = path.join(directory, 'silent.mkv');
  execFileSync('ffmpeg', ['-nostdin', '-loglevel', 'error', '-f', 'lavfi', '-i', 'color=c=black:s=320x180:r=2', '-t', '61', '-c:v', 'mpeg4', '-an', sample]);
  for (const location of [...titles.map(file), ...episodes]) {
    const media = path.join(directory, path.relative(root, location));
    const folder = path.dirname(media);
    fs.mkdirSync(folder, { recursive: true });
    fs.copyFileSync(sample, media);
    // Only the in-container archive is writable by the provider's unprivileged process.
    for (const item of [media, folder]) fs.utimesSync(item, 978307200, 978307200);
  }
  return execFileSync('tar', ['--mode=a+rwX', '-C', directory, '-cf', '-', 'movies', 'tv']);
}

async function jellyfinEpisode(api, userId) {
  const series = await until(async () => {
    const { Items } = await api('GET', '/Items?recursive=true&includeItemTypes=Series');
    if (Items.length === 1) return Items[0];
  }, 'Jellyfin series indexing');
  const rows = await until(async () => {
    const { Items } = await api('GET', '/Items?recursive=true&includeItemTypes=Episode&fields=Path&parentId=' + series.Id);
    if (Items.length === episodes.length) return Items;
  }, 'Jellyfin episode indexing');
  assert.deepEqual(rows.map(row => row.Path).sort(), episodes);
  // Jellyfin gives a newly indexed series today's date. Set the fixture's original
  // import date through its admin API to exercise the normal minimum-age policy.
  const route = '/Items/' + series.Id;
  const details = route + '?userId=' + userId;
  const original = await api('GET', details);
  assert.equal(original.Id, series.Id);
  await api('POST', route, { ...original, DateCreated: '2001-01-01T00:00:00.0000000Z' });
  assert.ok((await api('GET', details)).DateCreated.startsWith('2001-01-01'));
  const episode = rows.find(row => row.Path === episodes[1]);
  return {
    id: episode.Id, parentId: series.Id, path: episode.Path, title: 'Echo Trail S01E02',
    artwork: rows.map(row => '/Items/' + row.Id + '/Images/Primary'),
  };
}

async function jellyfin(api, headers) {
  const password = randomUUID();
  headers.Authorization = 'MediaBrowser Client="Lensarr fixture", Device="Lab", DeviceId="temporary", Version="1"';
  const info = await until(async () => {
    try {
      const response = await api('GET', '/System/Info/Public');
      if (response?.Version && typeof response.StartupWizardCompleted === 'boolean') return response;
    } catch (error) {
      // Docker can report healthy while Jellyfin swaps the temporary startup
      // listener. Retry only this read, never setup writes or media mutations.
      const code = error.cause?.code;
      if (!['ECONNREFUSED', 'ECONNRESET', 'UND_ERR_SOCKET'].includes(code)) throw error;
      console.warn('Jellyfin startup probe interrupted, retrying', code);
    }
  }, 'Jellyfin setup wizard');
  assert.equal(info.StartupWizardCompleted, false);
  await api('POST', '/Startup/Configuration', { ServerName: 'Lensarr fixture', UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' });
  await api('GET', '/Startup/User');
  await api('POST', '/Startup/User', { Name: 'admin', Password: password });
  await api('POST', '/Startup/RemoteAccess', { EnableRemoteAccess: true });
  await api('POST', '/Startup/Complete');
  const auth = await api('POST', '/Users/AuthenticateByName', { Username: 'admin', Pw: password });
  headers.Authorization += ', Token="' + auth.AccessToken + '"';
  await api('POST', '/Auth/Keys?app=Lensarr');
  const key = (await api('GET', '/Auth/Keys')).Items.find(v => v.AppName === 'Lensarr').AccessToken;
  const limited = await api('POST', '/Users/New', { Name: 'restricted', Password: randomUUID() });
  await api('POST', '/Users/' + limited.Id + '/Policy', {
    ...limited.Policy, EnableAllFolders: false, EnabledFolders: [], EnableContentDeletion: false,
  });
  const options = {
    LibraryOptions: { EnableRealtimeMonitor: false, EnableInternetProviders: false, EnableChapterImageExtraction: false, EnableTrickplayImageExtraction: false },
  };
  await api('POST', '/Library/VirtualFolders?name=Movies&collectionType=movies&paths=/media/lab/movies&refreshLibrary=false', options);
  await api('POST', '/Library/VirtualFolders?name=Television&collectionType=tvshows&paths=/media/lab/tv&refreshLibrary=false', options);
  await api('POST', '/Library/Refresh');
  return {
    key, version: info.Version,
    episode: await jellyfinEpisode(api, auth.User.Id),
    movies: async () => (await api('GET', '/Items?recursive=true&includeItemTypes=Movie&fields=Path')).Items.map(row => ({ id: row.Id, path: row.Path })),
    watched: id => api('POST', '/UserPlayedItems/' + id + '?userId=' + auth.User.Id),
    deletion: id => '/Items/' + id,
  };
}

async function plex(api, headers) {
  headers['X-Plex-Client-Identifier'] = 'lensarr-lab';
  const info = (await api('GET', '/identity')).MediaContainer;
  assert.equal(Number(info.claimed), 0);
  await api('POST', '/library/sections?' + new URLSearchParams({
    name: 'Movies', type: 'movie', location: '/media/lab/movies', scanner: 'Plex Movie', agent: 'tv.plex.agents.movie', language: 'en-US',
  }));
  const sections = (await api('GET', '/library/sections')).MediaContainer.Directory;
  assert.equal(sections.length, 1);
  const library = '/library/sections/' + sections[0].key + '/all?type=1';
  return {
    key: 'offline-unclaimed-fixture', version: info.version,
    movies: async () => ((await api('GET', library)).MediaContainer.Metadata || []).map(row => ({
      id: row.ratingKey, path: row.Media[0].Part[0].file, added: row.addedAt,
    })),
    watched: id => api('GET', '/:/scrobble?identifier=com.plexapp.plugins.library&key=' + id),
    deletion: id => '/library/metadata/' + id,
  };
}

// Record only method and pathname. Do not log provider credentials or full URLs.
// After the initial sync reject every broad catalogue request, even if the app would recover.
async function proxy(upstream, kind, provider) {
  const log = [];
  let target;
  let series;
  let imported = false;
  let allowedDelete;
  const faults = [];
  const server = http.createServer(async (req, res) => {
    try {
      const url = new URL(req.url, upstream);
      assert.equal(url.origin, upstream);
      const { pathname, searchParams } = url;
      log.push(req.method + ' ' + pathname);
      if (req.method === 'DELETE') {
        assert.equal(pathname, allowedDelete, 'Delete outside the confirmed synthetic item');
        allowedDelete = undefined;
      } else {
        assert.equal(req.method, 'GET');
        if (imported) {
          if (kind === 'plex') {
            assert.ok(['/identity', '/library/sections', '/library/metadata/' + target,
              '/status/sessions', '/status/sessions/history/all'].includes(pathname), 'Unexpected Plex read ' + pathname);
            if (pathname.endsWith('/history/all')) assert.equal(searchParams.get('metadataItemID'), target);
            if (pathname.startsWith('/library/metadata/')) {
              assert.equal(searchParams.get('skipRefresh'), '1');
              assert.equal(searchParams.get('checkFileAvailability'), '1');
            }
          } else {
            assert.ok(['/System/Info', '/Library/VirtualFolders', '/Users', '/Items', '/Sessions', ...provider.episode.artwork].includes(pathname),
              'Unexpected Jellyfin read ' + pathname);
            if (pathname === '/Items') {
              const children = series && searchParams.get('parentId') === series &&
                searchParams.get('includeItemTypes')?.split(',').includes('Episode');
              const matches = searchParams.get('parentId') && searchParams.get('searchTerm') &&
                searchParams.get('startIndex') === '0' && searchParams.get('limit') === '250';
              assert.ok(target && ([target, series].includes(searchParams.get('ids')) || children || matches), 'Unscoped Jellyfin catalogue request');
            }
          }
        }
      }
      const headers = { ...req.headers };
      for (const name of ['host', 'connection', 'content-length', 'transfer-encoding', 'accept-encoding']) delete headers[name];
      const reply = await fetch(url, { method: req.method, headers, redirect: 'error', signal: AbortSignal.timeout(30000) });
      res.writeHead(reply.status, { 'content-type': reply.headers.get('content-type') || 'application/octet-stream' });
      res.end(Buffer.from(await reply.arrayBuffer()));
    } catch (error) {
      faults.push(error.message);
      res.writeHead(502).end();
    }
  });
  await new Promise((resolve, reject) => server.once('error', reject).listen(0, '127.0.0.1', resolve));
  return {
    baseUrl: 'http://127.0.0.1:' + server.address().port,
    log,
    imported() { imported = true; },
    select(id, parentId) { target = id; series = parentId; log.length = 0; },
    allowDelete() { allowedDelete = provider.deletion(target); },
    verify() { assert.deepEqual(faults, []); },
    close() { server.close(); server.closeAllConnections(); },
  };
}

async function withLab(kind, media, run) {
  assert.equal(process.platform, 'linux');
  assert.ok((process.env.DOCKER_HOST || docker('context', 'inspect', '--format', '{{.Endpoints.docker.Host}}')).startsWith('unix://'), 'Use a local Linux Docker daemon');
  const name = 'lensarr-' + kind + '-' + randomUUID();
  const jelly = kind === 'jellyfin';
  const network = docker('network', 'create', '--internal', '--label', 'lensarr.fixture=' + name, name);
  let container, relay;
  try {
    // Run both media services without root's ability to bypass write permissions.
    // The Plex image drops privileges itself after its initialization scripts.
    const owner = jelly ? ',uid=1654,gid=1654,mode=0700' : '';
    container = docker('run', '-d', '--rm', '--label', 'lensarr.fixture=' + name, '--network', network,
      ...(jelly ? ['--user', '1654:1654', '--env', 'HOME=/config'] : []),
      '--tmpfs', '/media/lab:rw,size=64m' + owner, '--tmpfs', '/config:rw,exec,size=4g' + owner,
      '--tmpfs', jelly ? '/cache:rw,exec,size=4g' + owner : '/transcode:rw,size=256m', images[kind]);
    const folders = jelly ? ['movies', 'tv'] : ['movies'];
    execFileSync('docker', ['exec', '-i', container, 'tar', '-C', '/media/lab', '-xf', '-', ...folders], { input: media });
    const ip = docker('inspect', '-f', '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}', container);
    assert.equal(require('node:net').isIPv4(ip), true);
    const origin = 'http://' + ip + (jelly ? ':8096' : ':32400');
    const headers = { Accept: 'application/json' };
    const api = async (method, route, body) => {
      const response = await fetch(origin + route, {
        method, headers: body ? { ...headers, 'Content-Type': 'application/json' } : headers,
        body: body && JSON.stringify(body), redirect: 'error', signal: AbortSignal.timeout(15000),
      });
      assert.ok(response.ok, method + ' ' + route.split('?')[0] + ' returned ' + response.status);
      const text = await response.text();
      if (text && response.headers.get('content-type')?.includes('json')) return JSON.parse(text);
    };
    // Jellyfin briefly answers /System/Info/Public via a temporary startup server
    // before replacing the listener. Wait for the image's actual readiness probe.
    await until(() => docker('inspect', '-f', '{{.State.Health.Status}}', container) === 'healthy', kind + ' startup');
    const provider = await (jelly ? jellyfin : plex)(api, headers);
    const inventory = await until(async () => {
      const rows = await provider.movies();
      if (rows.length === titles.length) return rows;
    }, kind + ' media indexing', 180);
    assert.deepEqual(inventory.map(movie => movie.path).sort(), titles.map(file).sort());
    const movies = titles.map(title => ({ ...inventory.find(row => row.path === file(title)), title: title.split(' (')[0] }));
    // Plex can give the last file in a new library today's date. Keep it as the
    // untouched witness so the real minimum-age check remains in force.
    movies.sort((left, right) => (left.added ?? 0) - (right.added ?? 0));
    assert.equal(new Set(movies.map(row => row.id)).size, movies.length);
    const files = () => docker('exec', container, 'find', root, '-type', 'f', '-name', '*.mkv').split('\n').sort();
    assert.deepEqual(files(), titles.map(file).concat(jelly ? episodes : []).sort());
    const denyWrite = movie => {
      assert.ok(titles.map(file).includes(movie.path));
      docker('exec', container, 'chmod', 'a-w', path.dirname(movie.path), movie.path);
    };
    relay = await proxy(origin, kind, provider);
    console.log(kind, provider.version, 'indexed', files().length, 'synthetic files');
    await run({ kind, provider, relay, movies, files, denyWrite });
    relay.verify();
  } finally {
    relay?.close();
    try {
      if (container) docker('container', 'rm', '--force', container);
    } finally {
      docker('network', 'rm', network);
    }
  }
}

module.exports = { makeMedia, withLab, until };
