import type { CleanupSummary } from '../models/cleanup-summary';
import type { Batch } from '../models/batch';
import type { Delivery } from '../models/delivery';
import type { KeepRequest } from '../models/keep-request';
import type { Report } from '../models/report';
import type { ReportsState } from '../models/reports-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import type { CursorPage } from '../models/cursor-page';
import { PagedListing } from './paged-listing';
import { FeatureController } from './feature-controller';
import type { PeopleController } from './people-controller';
export class ReportsController extends FeatureController<ReportsState> {
  readonly reportListing: PagedListing<Report>;
  readonly batchListing: PagedListing<Batch>;
  readonly deliveryListing: PagedListing<Delivery>;
  readonly keepListing: PagedListing<KeepRequest>;
  constructor(
    workspace: WorkspaceHost,
    readonly people: PeopleController,
  ) {
    super(workspace, {
      reports: [],
      smtpConfigured: false,
      batches: [],
      selectedBatch: '',
      selectedBatchStatus: '',
      selectedBatchName: '',
      selectedReport: '',
      deliveries: [],
      keepRequests: [],
      keepItem: null,
      keepReason: '',
    });
    this.batchListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Batch>>(`/cleanup/batches?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.batches = page.items;
        const selected = page.items.find((batch) => batch.id === this.state.selectedBatch);
        if (selected) this.state.selectedBatchStatus = selected.status;
        if (!this.state.selectedBatch) {
          const first = page.items.find((batch) => batch.status === 'notices') ?? page.items[0];
          this.state.selectedBatch = first?.id ?? '';
          this.state.selectedBatchName = first?.name ?? '';
          this.state.selectedBatchStatus = first?.status ?? '';
          this.reportListing.reset();
        }
      },
    );
    this.deliveryListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Delivery>>(`/reports/deliveries?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.deliveries = page.items;
      },
    );
    this.keepListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<KeepRequest>>(`/keep-requests?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.keepRequests = page.items;
      },
    );
    this.reportListing = new PagedListing(
      workspace,
      (query, signal) => {
        if (this.workspace.admin && !this.state.selectedBatch)
          return Promise.resolve({
            items: [],
            hasMore: false,
            nextCursor: null,
            pageSize: Number(query.get('pageSize')),
          });
        return api<CursorPage<Report>>(
          `${this.workspace.admin ? `/reports/${this.state.selectedBatch}/preview` : '/reports'}?${query}`,
          'GET',
          undefined,
          signal,
        );
      },
      (page) => {
        this.state.reports = page.items;
        if (
          !page.items.some(
            (report) => `${report.batchId}:${report.personId}` === this.state.selectedReport,
          )
        )
          this.state.selectedReport = page.items[0]
            ? `${page.items[0].batchId}:${page.items[0].personId}`
            : '';
      },
    );
  }
  override hostDisconnected() {
    this.batchListing.cancel();
    this.deliveryListing.cancel();
    this.keepListing.cancel();
    this.reportListing.cancel();
  }
  async load() {
    if (this.workspace.admin) {
      await Promise.all([
        this.batchListing.load(),
        this.deliveryListing.load(),
        this.keepListing.load(),
        api<CleanupSummary>('/cleanup/summary').then((summary) => {
          this.state.smtpConfigured = summary.smtpConfigured;
        }),
      ]);
      await this.loadReports();
    } else await Promise.all([this.loadReports(), this.keepListing.load()]);
  }
  async loadReports() {
    if (this.workspace.admin && !this.state.selectedBatch) {
      this.state.reports = [];
      return;
    }
    await this.reportListing.load(new URLSearchParams({ batch: this.state.selectedBatch }));
  }
  selectBatch(id: string, name?: string, status?: string) {
    this.state.selectedBatchName =
      name ?? this.state.batches.find((batch) => batch.id === id)?.name ?? 'Selected plan';
    this.state.selectedBatch = id;
    this.state.selectedBatchStatus =
      status ?? this.state.batches.find((batch) => batch.id === id)?.status ?? '';
    this.reportListing.reset();
    void this.loadReports();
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

  retryDelivery(id: string) {
    this.workspace.confirm(
      'Retry this notice?',
      'Check delivery before retrying an unconfirmed send. It may already have arrived, so another attempt can send a duplicate. Accepted notices will not be resent.',
      'RESEND NOTICE',
      async () => {
        await api(`/reports/deliveries/${id}/retry`, 'POST', { confirmation: 'RESEND NOTICE' });
        this.workspace.modal = null;
        await this.load();
      },
    );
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
