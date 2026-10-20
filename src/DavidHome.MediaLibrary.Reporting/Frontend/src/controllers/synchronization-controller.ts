import type { SyncOverview } from '../models/sync-overview';
import type { SyncRun } from '../models/sync-run';
import type { SynchronizationState } from '../models/synchronization-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';

export class SynchronizationController extends FeatureController<SynchronizationState> {
  private epoch = 0;
  private detailEpoch = 0;

  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      overview: null,
      connectionId: '',
      outcome: '',
      page: 1,
      refreshing: false,
      detailId: null,
      detail: null,
      detailLoading: false,
      detailError: '',
    });
  }

  async load(): Promise<void> {
    const epoch = ++this.epoch;
    this.state.refreshing = true;
    const query = new URLSearchParams({ page: String(this.state.page), pageSize: '20' });
    if (this.state.connectionId) query.set('connectionId', this.state.connectionId);
    if (this.state.outcome) query.set('status', this.state.outcome);
    try {
      const overview = await api<SyncOverview>(`/sync?${query}`);
      if (epoch !== this.epoch) return;
      this.state.overview = overview;
      if (
        this.state.detailId &&
        !this.state.detailLoading &&
        (this.state.detail?.status === 'running' || this.state.detail?.status === 'queued')
      ) {
        await this.showRun(this.state.detailId, true);
      }
    } finally {
      if (epoch === this.epoch) this.state.refreshing = false;
    }
  }

  async queue(connectionId?: string, fullHistory = false): Promise<void> {
    await api(
      connectionId
        ? `/sync/${encodeURIComponent(connectionId)}${fullHistory ? '?fullHistory=true' : ''}`
        : '/sync',
      'POST',
    );
    await Promise.all([this.load(), this.workspace.poll()]);
    this.workspace.notify('Import queued. Progress and results appear in Sync status.');
  }

  async showRun(id: string, refresh = false): Promise<void> {
    const epoch = ++this.detailEpoch;
    this.state.detailId = id;
    this.state.detailError = '';
    if (!refresh) {
      this.state.detail = null;
      this.state.detailLoading = true;
    }
    try {
      const run = await api<SyncRun>(`/sync/runs/${encodeURIComponent(id)}`);
      if (epoch === this.detailEpoch) this.state.detail = run;
    } catch (error) {
      if (epoch === this.detailEpoch) this.state.detailError = (error as Error).message;
    } finally {
      if (epoch === this.detailEpoch) this.state.detailLoading = false;
    }
  }

  closeRun(): void {
    ++this.detailEpoch;
    this.state.detailId = null;
    this.state.detail = null;
    this.state.detailLoading = false;
    this.state.detailError = '';
  }
}
