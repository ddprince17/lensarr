import type { Batch } from '../models/batch';
import type { Candidate } from '../models/candidate';
import type { CleanupState } from '../models/cleanup-state';
import type { KeepRequest } from '../models/keep-request';
import type { Policy } from '../models/policy';
import { defaultPolicy } from '../models/policy';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import type { CursorPage } from '../models/cursor-page';
import { PagedListing } from './paged-listing';
import { FeatureController } from './feature-controller';
import type { PeopleController } from './people-controller';
import type { ReportsController } from './reports-controller';
import type { MediaController } from './media-controller';
import type { CleanupSummary } from '../models/cleanup-summary';
import type { CleanupExecutionReview } from '../models/cleanup-execution-review';
export class CleanupController extends FeatureController<CleanupState> {
  readonly selectionLimit = 200;
  readonly listing: PagedListing<Candidate>;
  readonly batchListing: PagedListing<Batch>;
  readonly historyListing: PagedListing<Batch>;
  private reviewRequest?: AbortController;
  readonly keepListing: PagedListing<KeepRequest>;

  constructor(
    workspace: WorkspaceHost,
    readonly people: PeopleController,
    readonly reports: ReportsController,
    readonly media: MediaController,
  ) {
    super(workspace, {
      policy: defaultPolicy(),
      selected: new Set(),
      candidates: [],
      batches: [],
      history: [],
      activeStatus: 'active',
      historyStatus: 'history',
      summary: null,
      actionBatch: null,
      noticeDays: 7,
      readyEmail: '',
      notifyByEmail: false,
      executionReview: null,
      reviewLoading: false,
      executionConfirmation: '',
      keepRequests: [],
      showBlocked: false,
      search: '',
      tab: 'candidates',
    });
    this.batchListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Batch>>(`/cleanup/batches?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.batches = page.items;
      },
    );
    this.historyListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Batch>>(`/cleanup/batches?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.history = page.items;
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
    this.listing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Candidate>>(`/cleanup/preview?${query}`, 'POST', this.state.policy, signal),
      (page) => {
        this.state.candidates = page.items;
        const blocked = new Set(
          page.items
            .filter((candidate) => !candidate.eligible)
            .map((candidate) => candidate.item.key),
        );
        this.state.selected = new Set([...this.state.selected].filter((key) => !blocked.has(key)));
      },
    );
  }
  override hostDisconnected() {
    this.listing.cancel();
    this.batchListing.cancel();
    this.historyListing.cancel();
    this.cancelReview();
    this.keepListing.cancel();
  }
  async load() {
    await Promise.all([this.loadCandidates(), this.refreshBatches(), this.loadKeepRequests()]);
  }
  private query() {
    return new URLSearchParams({
      search: this.state.search,
      showBlocked: String(this.state.showBlocked),
    });
  }
  async loadCandidates() {
    await this.listing.load(this.query());
  }
  async loadKeepRequests() {
    await this.keepListing.load();
  }
  get candidatePage() {
    return { items: this.listing.state.items };
  }
  searchCandidates(search: string) {
    this.state.search = search;
    this.listing.queue(this.query());
  }
  showBlockedCandidates(show: boolean) {
    this.state.showBlocked = show;
    void this.loadCandidates();
  }
  changePageSize(pageSize: number) {
    void this.listing.resize(pageSize);
  }
  changePage(delta: number) {
    void this.listing.navigate(delta);
  }

  selectCandidate(candidate: Candidate, selected: boolean) {
    if (!candidate.eligible) return;
    const next = new Set(this.state.selected);
    if (selected && next.size < this.selectionLimit) next.add(candidate.item.key);
    if (!selected) next.delete(candidate.item.key);
    this.state.selected = next;
  }

  selectCandidatePage(selected: boolean) {
    const next = new Set(this.state.selected);
    for (const candidate of this.candidatePage.items) {
      if (!candidate.eligible) continue;
      if (!selected) next.delete(candidate.item.key);
      else if (next.size < this.selectionLimit) next.add(candidate.item.key);
    }
    this.state.selected = next;
  }

  public policyUpdate(key: keyof Policy, value: unknown) {
    this.state.policy = { ...this.state.policy, [key]: value };
    this.state.selected = new Set();
    this.listing.reset();
  }
  public async previewCleanup() {
    this.state.selected = new Set();
    this.listing.reset();
    await this.loadCandidates();
  }
  public resolveOutcome(batchId: string, itemKey: string, filesDeleted: boolean) {
    this.workspace.confirm(
      'Resolve an uncertain deletion',
      'Verify the physical files and the media servers before confirming this outcome. Files that remain require a new reviewed batch for a retry.',
      'VERIFIED OUTCOME',
      async () => {
        await api(`/cleanup/batches/${batchId}/targets/${itemKey}/resolve`, 'POST', {
          confirmation: 'VERIFIED OUTCOME',
          filesDeleted,
        });
        this.workspace.modal = null;
        await this.workspace.loadPage();
      },
    );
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
  async refreshBatches() {
    await Promise.all([
      this.batchListing.load(
        new URLSearchParams({
          activity: this.state.activeStatus,
          search: this.batchListing.searchTerm,
        }),
      ),
      this.historyListing.load(
        new URLSearchParams({
          activity: this.state.historyStatus,
          search: this.historyListing.searchTerm,
        }),
      ),
      this.loadSummary(),
    ]);
  }

  async loadSummary() {
    this.state.summary = await api<CleanupSummary>('/cleanup/summary');
    if (this.workspace.status) this.workspace.status.cleanupCounts = this.state.summary.counts;
  }

  filterPlans(history: boolean, status: string) {
    if (history) this.state.historyStatus = status;
    else this.state.activeStatus = status;
    void this.refreshBatches();
  }

  prepareNotices(batch: Batch) {
    this.state.actionBatch = batch;
    this.state.noticeDays = batch.noticeDays;
    this.state.readyEmail = batch.readyEmail || '';
    this.state.notifyByEmail = batch.notifyByEmail;
    void this.workspace.openModal('cleanupNotices');
  }

  async startNotices() {
    await api(`/cleanup/batches/${this.state.actionBatch!.id}/prepare-notices`, 'POST', {
      noticeDays: this.state.noticeDays,
      requireNotices: this.state.summary?.requireNotices ?? true,
      readyEmail: this.state.notifyByEmail ? this.state.readyEmail : '',
      notifyByEmail: this.state.notifyByEmail,
    });
    this.workspace.modal = null;
    await this.refreshBatches();
    this.workspace.notify(
      'Notices prepared. Review and send them, or confirm notices delivered externally.',
    );
  }

  reviewNotices(batch: Batch) {
    this.reports.selectBatch(batch.id, batch.name, batch.status);
    location.hash = 'reports';
  }

  async confirmNotices(batch: Batch): Promise<void> {
    await api(`/cleanup/batches/${batch.id}/notices`, 'POST', { confirmation: 'NOTICES SENT' });
    this.workspace.modal = null;
    await this.refreshBatches();
    this.workspace.notify('External notices confirmed. The selected waiting period has started.');
  }

  async openExecutionReview(batch: Batch): Promise<void> {
    this.state.actionBatch = batch;
    this.state.executionReview = null;
    this.state.executionConfirmation = '';
    await this.workspace.openModal('cleanupReview');
    if (this.workspace.modal === 'cleanupReview') await this.refreshExecutionReview();
  }

  async refreshExecutionReview(): Promise<void> {
    this.cancelReview();
    this.state.executionConfirmation = '';
    const request = (this.reviewRequest = new AbortController());
    this.state.reviewLoading = true;
    this.workspace.error = '';
    try {
      const review = await api<CleanupExecutionReview>(
        `/cleanup/batches/${this.state.actionBatch!.id}/review`,
        'POST',
        undefined,
        request.signal,
      );
      if (!request.signal.aborted && this.workspace.modal === 'cleanupReview')
        this.state.executionReview = review;
    } catch (error) {
      if (!request.signal.aborted) this.workspace.error = (error as Error).message;
    } finally {
      if (!request.signal.aborted) this.state.reviewLoading = false;
    }
  }

  cancelReview() {
    this.reviewRequest?.abort();
    this.state.reviewLoading = false;
  }

  async executeBatch(): Promise<void> {
    await api(`/cleanup/batches/${this.state.actionBatch!.id}/execute`, 'POST', {
      confirmation: this.state.executionConfirmation,
      reviewId: this.state.executionReview!.id,
    });
    this.workspace.modal = null;
    this.workspace.notify(
      'Cleanup queued. You can stop remaining work; an operation already started may finish.',
    );
    await this.refreshBatches();
  }

  openCancellation(batch: Batch) {
    this.state.actionBatch = batch;
    void this.workspace.openModal('cleanupCancel');
  }

  async cancelBatch(): Promise<void> {
    const batch = await api<Batch>(`/cleanup/batches/${this.state.actionBatch!.id}/cancel`, 'POST');
    this.workspace.modal = null;
    await this.refreshBatches();
    this.workspace.notify(
      batch.status === 'executing'
        ? 'Stop requested. An operation already started may finish; remaining work will stop.'
        : batch.status === 'cancelled'
          ? 'Plan cancelled. Its notice and operation records are in History.'
          : 'Execution already finished. Review the recorded outcomes in History.',
    );
  }

  retryReadyEmail(batch: Batch) {
    this.workspace.confirm(
      'Retry readiness email?',
      'Check whether the earlier email arrived. An unconfirmed send may have been delivered; retrying can send a duplicate. The in-app ready queue remains available.',
      'RESEND EMAIL',
      async () => {
        await api(`/cleanup/batches/${batch.id}/ready-email/retry`, 'POST', {
          confirmation: 'RESEND EMAIL',
        });
        this.workspace.modal = null;
        await this.refreshBatches();
      },
    );
  }

  resolveAction(batch: Batch, itemKey: string, index: number, applied: boolean) {
    this.workspace.confirm(
      'Verify provider operation',
      'Check this exact operation in the provider. This records your verified outcome and does not retry the operation.',
      'VERIFIED OUTCOME',
      async () => {
        await api(
          `/cleanup/batches/${batch.id}/targets/${encodeURIComponent(itemKey)}/actions/${index}/resolve`,
          'POST',
          { confirmation: 'VERIFIED OUTCOME', filesDeleted: applied },
        );
        this.workspace.modal = null;
        await this.refreshBatches();
      },
    );
  }

  async createDraft(): Promise<void> {
    await api<Batch>('/cleanup/batches', 'POST', {
      name: '',
      policy: this.state.policy,
      itemKeys: [...this.state.selected],
    });
    this.batchListing.reset();
    await this.refreshBatches();
    this.state.tab = 'batches';
    this.state.selected = new Set();
  }
}
