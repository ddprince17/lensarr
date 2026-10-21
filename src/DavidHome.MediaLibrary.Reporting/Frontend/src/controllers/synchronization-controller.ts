import type { SyncOverview } from '../models/sync-overview';
import type { SyncRun } from '../models/sync-run';
import type { SynchronizationState } from '../models/synchronization-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { PagedListing } from './paged-listing';
import { FeatureController } from './feature-controller';

export class SynchronizationController extends FeatureController<SynchronizationState> {
  readonly listing: PagedListing<SyncRun>;
  private detailEpoch = 0;

  constructor(workspace: WorkspaceHost) {
    super(workspace, {
      overview: null,
      connectionId: '',
      outcome: '',
      detailId: null,
      detail: null,
      detailLoading: false,
      detailError: '',
    });
    this.listing = new PagedListing(
      workspace,
      async (query, signal) => {
        const overview = await api<SyncOverview>(`/sync?${query}`, 'GET', undefined, signal);
        return { ...overview.history, overview };
      },
      (page) => {
        this.state.overview = (page as typeof page & { overview: SyncOverview }).overview;
      },
    );
  }

  override hostDisconnected() {
    this.listing.cancel();
  }

  async load(): Promise<void> {
    const query = new URLSearchParams();
    if (this.state.connectionId) query.set('connectionId', this.state.connectionId);
    if (this.state.outcome) query.set('status', this.state.outcome);
    await this.listing.load(query);
    if (
      this.state.detailId &&
      !this.state.detailLoading &&
      (this.state.detail?.status === 'running' || this.state.detail?.status === 'queued')
    )
      await this.showRun(this.state.detailId, true);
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
