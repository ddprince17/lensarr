import type { PlexSetupChallenge } from '../models/plex-setup-challenge';
import type { PlexSetupState } from '../models/plex-setup-state';
import type { PlexSetupStatus } from '../models/plex-setup-status';
import type { PlexServerSelection } from '../models/plex-server-selection';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import type { SettingsController } from './settings-controller';

/** Owns the short-lived Plex setup workflow; credentials remain on the server. */
export class PlexSetupController extends FeatureController<PlexSetupState> {
  private timer?: number;
  private popup: Window | null = null;
  private epoch = 0;

  constructor(
    workspace: WorkspaceHost,
    private readonly settings: SettingsController,
  ) {
    super(workspace, { challenge: null, phase: 'idle', servers: [], busy: false, error: '' });
  }

  override hostDisconnected(): void {
    this.cancel();
  }

  async start(): Promise<void> {
    const connection = this.settings.state.formConnection;
    if (!connection || this.state.busy) return;
    this.cancel();
    const epoch = this.epoch;
    // Opening synchronously from the click keeps the popup eligible for browser permission.
    const popup = window.open('about:blank', '_blank', 'popup,width=800,height=700');
    if (popup) popup.opener = null;
    this.popup = popup;
    this.state.busy = true;
    try {
      const challenge = await api<PlexSetupChallenge>('/connections/plex/setup', 'POST', {
        connectionId: connection.id,
      });
      if (epoch !== this.epoch) return;
      this.state.challenge = challenge;
      this.state.phase = 'waiting';
      if (popup && !popup.closed) popup.location.replace(challenge.authorizationUrl);
      this.schedule(epoch);
    } catch (error) {
      if (epoch === this.epoch) {
        this.state.error = (error as Error).message;
        this.state.phase = 'error';
        popup?.close();
      }
    } finally {
      if (epoch === this.epoch) this.state.busy = false;
    }
  }

  async selectServer(serverId: string): Promise<void> {
    const challenge = this.state.challenge;
    const server = this.state.servers.find((candidate) => candidate.id === serverId);
    const connection = this.settings.state.formConnection;
    if (!challenge || !server || !connection || this.state.busy) return;
    const epoch = this.epoch;
    this.settings.state.formConnection = {
      ...connection,
      plexSetupId: challenge.id,
      plexServerId: server.id,
      baseUrl: connection.lastSuccessfulSync ? connection.baseUrl : server.connections[0].uri,
      secret: '',
      libraryIds: connection.serverIdentity === server.id ? connection.libraryIds : [],
    };
    this.settings.state.probeLibraries = [];
    this.state.busy = true;
    this.state.error = '';
    try {
      const selected = await api<PlexServerSelection>(
        `/connections/plex/setup/${challenge.id}/server`,
        'POST',
        { serverId },
      );
      if (epoch !== this.epoch || this.settings.state.formConnection?.id !== connection.id) return;
      this.settings.state.formConnection = {
        ...this.settings.state.formConnection,
        baseUrl: connection.lastSuccessfulSync ? connection.baseUrl : selected.baseUrl,
      };
      this.settings.state.probeLibraries = selected.libraries;
    } catch (error) {
      if (epoch === this.epoch) this.state.error = (error as Error).message;
    } finally {
      if (epoch === this.epoch) this.state.busy = false;
    }
  }

  cancel(): void {
    ++this.epoch;
    clearTimeout(this.timer);
    this.popup?.close();
    this.popup = null;
    const id = this.state.challenge?.id;
    this.state.challenge = null;
    this.state.phase = 'idle';
    this.state.servers = [];
    this.state.busy = false;
    this.state.error = '';
    const connection = this.settings.state.formConnection;
    if (connection?.plexSetupId) {
      this.settings.state.formConnection = {
        ...connection,
        plexSetupId: undefined,
        plexServerId: undefined,
      };
    }
    if (id) {
      // Abandoned sessions also expire server-side if a tab closes or this best-effort request fails.
      void api(`/connections/plex/setup/${id}`, 'DELETE').catch(() => {});
    }
  }

  private schedule(epoch: number): void {
    this.timer = window.setTimeout(() => {
      void this.check(epoch);
    }, 2000);
  }

  private async check(epoch: number): Promise<void> {
    const challenge = this.state.challenge;
    if (!challenge || epoch !== this.epoch) return;
    try {
      if (Date.now() >= Date.parse(challenge.expiresAt))
        throw new Error('Plex sign-in expired. Start sign-in again.');
      const status = await api<PlexSetupStatus>(
        `/connections/plex/setup/${challenge.id}/status`,
        'POST',
      );
      if (epoch !== this.epoch) return;
      this.state.phase = status.state;
      this.state.servers = status.servers;
      if (status.state === 'waiting') {
        this.schedule(epoch);
      } else {
        this.popup?.close();
        this.popup = null;
        if (status.servers.length === 1) await this.selectServer(status.servers[0].id);
      }
    } catch (error) {
      if (epoch === this.epoch) {
        this.state.error = (error as Error).message;
        this.state.phase = 'error';
      }
    }
  }
}
