import type { Audit } from '../models/audit';
import type { Connection } from '../models/connection';
import type { LocalAccount } from '../models/local-account';
import type { Settings } from '../models/settings';
import type { SettingsState } from '../models/settings-state';
import type { SyncOverview } from '../models/sync-overview';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { uid } from '../utils/uid';
import { titleCase } from '../utils/formatting';
import type { CursorPage } from '../models/cursor-page';
import { PagedListing } from './paged-listing';
import { FeatureController } from './feature-controller';
import type { PeopleController } from './people-controller';
import { PlexSetupController } from './plex-setup-controller';
export class SettingsController extends FeatureController<SettingsState> {
  readonly accountListing: PagedListing<LocalAccount>;
  readonly auditListing: PagedListing<Audit>;
  readonly plexSetup: PlexSetupController;
  constructor(
    workspace: WorkspaceHost,
    readonly people: PeopleController,
  ) {
    super(workspace, {
      settings: null,
      smtpTestRecipient: '',
      smtpTesting: false,
      smtpTestError: '',
      smtpTestMessage: '',
      connections: [],
      syncOverview: null,
      accounts: [],
      audit: [],
      formConnection: null,
      probeLibraries: [],
      formAccount: null,
      tab: 'connections',
    });
    this.accountListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<LocalAccount>>(`/accounts?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.accounts = page.items;
      },
    );
    this.auditListing = new PagedListing(
      workspace,
      (query, signal) => api<CursorPage<Audit>>(`/audit?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.audit = page.items;
      },
    );
    this.plexSetup = new PlexSetupController(workspace, this);
  }
  async load() {
    const [settings] = await Promise.all([
      api<Settings>('/settings'),
      this.loadConnections(),
      this.accountListing.load(),
      this.auditListing.load(),
    ]);
    this.state.settings = settings;
  }
  async loadConnections(): Promise<void> {
    const [connections, overview] = await Promise.all([
      api<Connection[]>('/connections'),
      api<SyncOverview>('/sync?pageSize=1'),
    ]);
    this.state.connections = connections;
    this.state.syncOverview = overview;
  }
  public newConnection() {
    this.state.probeLibraries = [];
    this.state.formConnection = {
      id: uid(),
      kind: 'plex',
      name: '',
      baseUrl: '',
      secret: '',
      enabled: true,
      mediaServerConnectionId: null,
      libraryIds: [],
      storageRoots: [],
      sharedMediaConnectionIds: [],
      historyReliableSince: null,
      deletionEnabled: false,
      unmonitorBeforeDelete: false,
      legacyQueryApiKey: false,
      importPlaybackReporting: true,
      historyImportDays: 3650,
      estimateWatchTime: false,
    };
    void this.workspace.openModal('connection');
  }
  mediaPeers(connection: Connection): Connection[] {
    return connection.sharedMediaGroupId
      ? this.state.connections.filter(
          (other) =>
            other.id !== connection.id &&
            other.sharedMediaGroupId === connection.sharedMediaGroupId,
        )
      : [];
  }
  editConnection(connection: Connection): void {
    this.state.formConnection = {
      ...structuredClone(connection),
      secret: '',
      sharedMediaConnectionIds: this.mediaPeers(connection).map((other) => other.id),
    };
    this.state.probeLibraries = [];
    void this.workspace.openModal('connection');
  }
  linkSharedMedia(id: string): void {
    const form = this.state.formConnection;
    const other = this.state.connections.find(
      (connection) => connection.id === id && ['plex', 'jellyfin'].includes(connection.kind),
    );
    if (!form || !other || id === form.id || !['plex', 'jellyfin'].includes(form.kind)) return;
    const ids = new Set([
      ...(form.sharedMediaConnectionIds ?? []),
      other.id,
      ...this.mediaPeers(other).map((peer) => peer.id),
    ]);
    ids.delete(form.id);
    this.state.formConnection = { ...form, sharedMediaConnectionIds: [...ids] };
  }
  unlinkSharedMedia(id: string): void {
    const form = this.state.formConnection;
    if (form)
      this.state.formConnection = {
        ...form,
        sharedMediaConnectionIds: (form.sharedMediaConnectionIds ?? []).filter(
          (other) => other !== id,
        ),
      };
  }
  get defaultConnectionName(): string {
    const connection = this.state.formConnection;
    if (!connection) return '';
    const names = new Set(
      this.state.connections
        .filter((other) => other.id !== connection.id)
        .map((other) => other.name.trim().toLowerCase()),
    );
    const platform = titleCase(connection.kind);
    let name = platform;
    for (let number = 2; names.has(name.toLowerCase()); number++) {
      name = `${platform} ${number}`;
    }
    return name;
  }
  public async saveSettings() {
    if (this.state.settings) {
      this.state.settings = await api('/settings', 'PUT', this.state.settings);
      this.workspace.notify('Workspace preferences saved.');
    }
  }

  async testSmtp(): Promise<void> {
    if (!this.state.settings || this.state.smtpTesting) return;
    this.state.smtpTesting = true;
    this.state.smtpTestError = '';
    this.state.smtpTestMessage = '';
    try {
      const result = await api<{ message: string }>('/settings/smtp/test', 'POST', {
        smtp: this.state.settings.smtp,
        recipient: this.state.smtpTestRecipient.trim(),
      });
      this.state.smtpTestMessage = result.message;
    } catch (error) {
      this.state.smtpTestError =
        error instanceof TypeError
          ? 'The SMTP test could not reach Lensarr. Check the application connection and retry the test.'
          : error instanceof Error
            ? error.message
            : 'The SMTP test failed. Check the settings and retry the test.';
    } finally {
      this.state.smtpTesting = false;
    }
  }

  async disableConnection(c: Connection): Promise<void> {
    await api(`/connections/${c.id}`, 'DELETE');
    await this.workspace.loadPage();
  }
  async syncLibrary(connectionId?: string): Promise<void> {
    await api(connectionId ? `/sync/${encodeURIComponent(connectionId)}` : '/sync', 'POST');
    await Promise.all([this.loadConnections(), this.workspace.poll()]);
  }

  async saveAccount(a: LocalAccount): Promise<void> {
    await api(`/accounts/${a.id}`, 'PUT', a);
    this.workspace.modal = null;
    await this.workspace.loadPage();
    await this.workspace.refreshSession();
  }

  async saveConnection(c: Connection): Promise<void> {
    await api(`/connections/${c.id}`, 'PUT', c);
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
}
