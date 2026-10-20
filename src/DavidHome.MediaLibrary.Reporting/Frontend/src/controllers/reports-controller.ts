import type { Batch } from '../models/batch';
import type { Delivery } from '../models/delivery';
import type { KeepRequest } from '../models/keep-request';
import type { Report } from '../models/report';
import type { ReportsState } from '../models/reports-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import type { PeopleController } from './people-controller';
export class ReportsController extends FeatureController<ReportsState> {
  constructor(
    workspace: WorkspaceHost,
    readonly people: PeopleController,
  ) {
    super(workspace, {
      reports: [],
      batches: [],
      selectedBatch: '',
      selectedReport: '',
      deliveries: [],
      keepRequests: [],
      keepItem: null,
      keepReason: '',
    });
  }
  async load() {
    if (this.workspace.admin) {
      [this.state.batches, this.state.deliveries, this.state.keepRequests] = await Promise.all([
        api<Batch[]>('/cleanup/batches'),
        api<Delivery[]>('/reports/deliveries'),
        api<KeepRequest[]>('/keep-requests'),
      ]);
      await this.people.loadDirectory();
      if (!this.state.selectedBatch)
        this.state.selectedBatch =
          this.state.batches.find((x) => x.status === 'approved')?.id ||
          this.state.batches[0]?.id ||
          '';
      this.state.reports = this.state.selectedBatch
        ? await api<Report[]>(`/reports/${this.state.selectedBatch}/preview`)
        : [];
    } else {
      [this.state.reports, this.state.keepRequests] = await Promise.all([
        api<Report[]>('/reports'),
        api<KeepRequest[]>('/keep-requests'),
      ]);
    }
    if (!this.state.reports.some((x) => `${x.batchId}:${x.personId}` === this.state.selectedReport))
      this.state.selectedReport = this.state.reports[0]
        ? `${this.state.reports[0].batchId}:${this.state.reports[0].personId}`
        : '';
  }
  public decideKeep(id: string, decision: string) {
    void this.workspace.run(
      async () => {
        await api(`/keep-requests/${id}/decision`, 'POST', { decision });
        await this.workspace.loadPage();
      },
      decision === 'accepted' ? 'Title preserved.' : 'Keep request declined.',
    );
  }

  async sendNotices(): Promise<void> {
    await api(`/reports/${this.state.selectedBatch}/send`, 'POST');
    this.workspace.modal = null;
    await this.workspace.loadPage();
    this.workspace.notify('Notices queued for SMTP.');
  }

  async submitKeepRequest(): Promise<void> {
    await api('/keep-requests', 'POST', {
      batchId: this.state.keepItem!.batchId,
      itemKey: this.state.keepItem!.itemKey,
      reason: this.state.keepReason,
    });
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
}
