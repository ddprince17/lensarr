import { ApiRequestError } from '../models/api-request-error';
import type { NoticePreparation } from '../models/notice-preparation';
import type { NoticeHeldReview } from '../models/notice-held-review';
import type { NoticeRecipientStatus } from '../models/notice-recipient-status';
import type { NoticeRecipientSummary } from '../models/notice-recipient-summary';
import type { CleanupSummary } from '../models/cleanup-summary';
import type { Batch } from '../models/batch';
import type { Delivery } from '../models/delivery';
import type { NoticeDeliveryPage } from '../models/notice-delivery-page';
import type { NoticeRetryReview } from '../models/notice-retry-review';
import type { NoticeRetryQueueResult } from '../models/notice-retry-queue-result';
import type { KeepRequest } from '../models/keep-request';
import type { KeepBulkDecisionResult } from '../models/keep-bulk-decision-result';
import type { KeepDecision } from '../models/keep-decision';
import type { Report } from '../models/report';
import type { ReportsState } from '../models/reports-state';
import type { NoticeQueueResult } from '../models/notice-queue-result';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { submitBulkKeepDecision } from '../services/keep-bulk-decision';
import type { CursorPage } from '../models/cursor-page';
import { PagedListing } from './paged-listing';
import { FeatureController } from './feature-controller';
import type { PeopleController } from './people-controller';
export class ReportsController extends FeatureController<ReportsState> {
  readonly reportListing: PagedListing<NoticeRecipientStatus>;
  readonly batchListing: PagedListing<Batch>;
  readonly deliveryListing: PagedListing<Delivery>;
  readonly keepListing: PagedListing<KeepRequest>;
  private batchLoadEpoch = 0;
  private batchLoadItems: Batch[] = [];
  private batchSelectionInitialized = false;
  private pendingBatchId = '';
  private batchOptionsVerified = false;
  private confirmedEmptyVisual = false;
  private selectionEpoch = 0;
  constructor(
    workspace: WorkspaceHost,
    readonly people: PeopleController,
  ) {
    super(workspace, {
      recipientReview: null,
      recipientSummary: null,
      preparationProblem: null,
      preparationMessage: '',
      heldReview: null,
      heldPersonId: '',
      heldReason: '',
      heldError: '',
      heldSaving: false,
      queueSummary: null,
      reports: [],
      smtpConfigured: false,
      batches: [],
      selectedBatch: '',
      selectedBatchStatus: '',
      selectedBatchName: '',
      selectedBatchVerified: false,
      batchSelectionNotice: '',
      selectedReport: '',
      deliveries: [],
      deliverySummary: null,
      failedReview: null,
      failedReviewAfter: null,
      nextFailedAfter: null,
      remainingFailedCount: 0,
      keepRequests: [],
      keepDecisions: {},
      keepItem: null,
      keepReason: '',
    });
    this.batchListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Batch>>(`/cleanup/batches?${query}`, 'GET', undefined, signal),
      (page) => {
        if (this.batchListing.state.page === 1) {
          this.batchLoadItems = [...page.items];
        } else {
          this.batchLoadItems.push(...page.items);
        }
      },
    );
    this.batchListing.state.pageSize = 100;
    this.deliveryListing = new PagedListing(
      workspace,
      (query, signal) => {
        query.set('batch', this.state.selectedBatch);
        return api<NoticeDeliveryPage>(`/reports/deliveries?${query}`, 'GET', undefined, signal);
      },
      (page) => {
        this.state.deliveries = page.items;
        this.state.deliverySummary = (page as NoticeDeliveryPage).summary ?? null;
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
      async (query, signal) => {
        if (
          this.workspace.admin &&
          (!this.state.selectedBatch || !this.state.selectedBatchVerified)
        )
          return {
            items: [],
            hasMore: false,
            nextCursor: null,
            pageSize: Number(query.get('pageSize')),
          };
        if (this.workspace.admin && this.state.selectedBatchStatus === 'notices') {
          const page = await api<
            CursorPage<NoticeRecipientStatus> & { summary: NoticeRecipientSummary }
          >(
            `/reports/${this.state.selectedBatch}/recipient-status?${query}`,
            'GET',
            undefined,
            signal,
          );
          return {
            ...page,
            items: page.items.map((item) => ({
              ...item,
              batchId: this.state.selectedBatch,
              report: item.report ? { ...item.report, artwork: item.artwork } : null,
            })),
          };
        }
        if (this.workspace.admin) {
          const page = await api<
            CursorPage<{ report: Report; artwork: NonNullable<Report['artwork']> }>
          >(`/reports/${this.state.selectedBatch}/preview?${query}`, 'GET', undefined, signal);
          return {
            ...page,
            items: page.items.map((item) => ({
              batchId: item.report.batchId,
              personId: item.report.personId,
              name: item.report.name,
              report: { ...item.report, artwork: item.artwork },
              disposition: null,
            })) as NoticeRecipientStatus[],
          };
        }
        const page = await api<CursorPage<Report>>(`/reports?${query}`, 'GET', undefined, signal);
        return {
          ...page,
          items: page.items.map((report) => ({
            batchId: report.batchId,
            personId: report.personId,
            name: report.name,
            report,
            disposition: null,
          })) as NoticeRecipientStatus[],
        };
      },
      (page) => {
        this.state.reports = page.items.flatMap((item) => (item.report ? [item.report] : []));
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
    if (workspace.admin) {
      this.reportListing.state.pageSize = 6;
    }
  }
  override hostDisconnected() {
    ++this.batchLoadEpoch;
    ++this.selectionEpoch;
    this.batchListing.cancel();
    this.deliveryListing.cancel();
    this.keepListing.cancel();
    this.reportListing.cancel();
  }
  get hasActivePlanSelection(): boolean {
    return (
      this.state.selectedBatchVerified &&
      this.state.batches.some((batch) => batch.id === this.state.selectedBatch)
    );
  }
  get hasConfirmedNoActivePlans(): boolean {
    return (
      this.workspace.admin &&
      this.batchSelectionInitialized &&
      this.confirmedEmptyVisual &&
      !this.pendingBatchId &&
      !this.batchListing.state.error &&
      !this.state.batches.length &&
      !this.state.selectedBatch
    );
  }
  async load() {
    if (this.workspace.admin) {
      const current = await this.loadBatchOptions();
      if (current && this.hasActivePlanSelection) {
        await this.loadSelectedPlanData();
      }
    } else {
      await Promise.all([this.loadReports(), this.keepListing.load()]);
    }
  }
  private async loadSelectedPlanData(): Promise<void> {
    if (!this.hasActivePlanSelection) {
      return;
    }
    const epoch = this.selectionEpoch;
    await Promise.all([
      this.loadReports(),
      this.deliveryListing.load(),
      this.keepListing.load(),
      api<CleanupSummary>('/cleanup/summary').then((summary) => {
        if (epoch === this.selectionEpoch) {
          this.state.smtpConfigured = summary.smtpConfigured;
        }
      }),
    ]);
  }
  async refreshActiveBatches(): Promise<void> {
    if (!this.workspace.admin || this.batchListing.state.loading) {
      return;
    }
    const previousSelection = this.state.selectedBatch;
    const current = await this.loadBatchOptions(true);
    if (current && this.hasActivePlanSelection && this.state.selectedBatch !== previousSelection) {
      await this.loadSelectedPlanData();
    }
  }
  private async loadBatchOptions(preserveEmptyVisual = false): Promise<boolean> {
    const keepEmptyVisual =
      preserveEmptyVisual &&
      this.batchOptionsVerified &&
      this.confirmedEmptyVisual &&
      !this.pendingBatchId &&
      !this.state.selectedBatch;
    const epoch = ++this.batchLoadEpoch;
    this.batchOptionsVerified = false;
    this.confirmedEmptyVisual = keepEmptyVisual;
    this.batchLoadItems = [];
    this.batchListing.reset();
    this.batchListing.state.pageSize = 100;
    await this.batchListing.load(new URLSearchParams({ activity: 'active' }), 1);
    while (
      epoch === this.batchLoadEpoch &&
      this.batchListing.state.hasMore &&
      !this.batchListing.state.error
    ) {
      await this.batchListing.navigate(1);
    }
    if (epoch !== this.batchLoadEpoch) {
      return false;
    }
    if (this.batchListing.state.error) {
      this.batchOptionsVerified = false;
      this.confirmedEmptyVisual = false;
      this.state.batches = [];
      this.clearBatchSelection('');
      return true;
    }
    this.batchOptionsVerified = true;
    this.state.batches = this.batchLoadItems.filter(
      (batch) => batch.status !== 'cancelled' && batch.status !== 'completed',
    );
    this.confirmedEmptyVisual = this.state.batches.length === 0;
    if (this.pendingBatchId) {
      const requested = this.state.batches.find((batch) => batch.id === this.pendingBatchId);
      this.pendingBatchId = '';
      if (requested) {
        this.setSelectedBatch(requested);
        this.clearActivePlanData();
      } else {
        this.clearBatchSelection('This plan is no longer active.');
      }
      return true;
    }
    if (!this.state.selectedBatch) {
      if (!this.batchSelectionInitialized) {
        const first =
          this.state.batches.find((batch) => batch.status === 'notices') ?? this.state.batches[0];
        this.batchSelectionInitialized = true;
        if (first) {
          this.setSelectedBatch(first);
        }
      }
      if (!this.hasActivePlanSelection) {
        this.clearActivePlanData();
      }
      return true;
    }
    const selected = this.state.batches.find((batch) => batch.id === this.state.selectedBatch);
    if (selected && selected.status !== 'cancelled' && selected.status !== 'completed') {
      this.state.selectedBatchName = selected.name;
      this.state.selectedBatchStatus = selected.status;
      this.state.selectedBatchVerified = true;
      this.state.batchSelectionNotice = '';
      return true;
    }
    const replacement =
      this.state.batches.find((batch) => batch.status === 'notices') ?? this.state.batches[0];
    if (replacement) {
      this.setSelectedBatch(replacement);
      this.clearActivePlanData();
      return true;
    }
    this.clearBatchSelection('');
    return true;
  }
  async loadReports() {
    if (this.workspace.admin) {
      this.reportListing.state.pageSize = 6;
    }
    const parameters = new URLSearchParams();
    if (this.workspace.admin) {
      parameters.set('batch', this.state.selectedBatch);
    }
    const search = this.reportListing.searchTerm;
    if (search) {
      parameters.set('search', search);
    }
    if (this.workspace.admin && !this.hasActivePlanSelection) {
      this.state.reports = [];
      this.clearReportResults();
      return;
    }
    await this.reportListing.load(parameters, 1);
  }
  selectBatch(id: string, name?: string, status?: string) {
    this.confirmedEmptyVisual = false;
    ++this.selectionEpoch;
    ++this.batchLoadEpoch;
    this.batchListing.cancel();
    this.pendingBatchId = '';
    this.state.queueSummary = null;
    this.batchSelectionInitialized = true;
    if (!id) {
      this.clearBatchSelection('');
      return;
    }
    const selected = this.state.batches.find((batch) => batch.id === id);
    if (!selected || name !== undefined || status !== undefined) {
      this.clearBatchSelection('');
      this.pendingBatchId = id;
      return;
    }
    this.setSelectedBatch(selected);
    this.state.selectedBatchName = name ?? selected.name;
    this.state.selectedBatchStatus = status ?? selected.status;
    this.state.batchSelectionNotice = '';
    this.clearActivePlanData();
    void this.loadSelectedPlanData();
  }
  private setSelectedBatch(batch: Batch): void {
    this.state.selectedBatch = batch.id;
    this.state.selectedBatchVerified = true;
    this.state.selectedBatchName = batch.name;
    this.state.selectedBatchStatus = batch.status;
    this.state.batchSelectionNotice = '';
  }
  private clearBatchSelection(message: string): void {
    this.state.selectedBatch = '';
    this.state.selectedBatchVerified = false;
    this.state.selectedBatchName = '';
    this.state.selectedBatchStatus = '';
    this.state.batchSelectionNotice = message;
    this.clearActivePlanData();
  }
  private clearActivePlanData(): void {
    this.deliveryListing.reset();
    this.deliveryListing.state.error = '';
    this.keepListing.reset();
    this.keepListing.state.error = '';
    this.state.deliveries = [];
    this.state.deliverySummary = null;
    this.state.failedReview = null;
    this.state.failedReviewAfter = null;
    this.state.nextFailedAfter = null;
    this.state.remainingFailedCount = 0;
    this.state.keepRequests = [];
    this.state.queueSummary = null;
    this.state.recipientReview = null;
    this.state.recipientSummary = null;
    this.state.preparationProblem = null;
    this.state.preparationMessage = '';
    this.state.heldReview = null;
    this.clearReportResults();
  }
  private clearReportResults(): void {
    this.reportListing.cancel();
    this.reportListing.state.items = [];
    this.reportListing.state.page = 1;
    this.reportListing.state.hasMore = false;
    this.reportListing.state.error = '';
    this.state.reports = [];
    this.state.selectedReport = '';
  }
  public async decideKeep(id: string, decision: string, reason?: string): Promise<boolean> {
    const row = this.state.keepRequests.find((item) => item.id === id);
    if (!row || this.state.keepDecisions[id]?.saving) return false;
    if (row.status === 'pending' ? !row.canDecide : !row.canChangeDecision) return false;
    this.state.keepDecisions = {
      ...this.state.keepDecisions,
      [id]: { saving: true, error: '', feedback: '' },
    };
    try {
      const updated = await api<KeepRequest>(`/keep-requests/${id}/decision`, 'POST', {
        decision,
        expectedVersion: row.decisionVersion,
        expectedPlanRevision: row.planRevision,
        reason,
      });
      // Update only this committed row. Preserve filters, cursor, focus and every other draft.
      this.state.keepRequests = this.state.keepRequests.map((item) =>
        item.id === id ? updated : item,
      );
      this.keepListing.state.items = this.keepListing.state.items.map((item) =>
        item.id === id ? updated : item,
      );
      this.state.keepDecisions = {
        ...this.state.keepDecisions,
        [id]: {
          saving: false,
          error: '',
          feedback:
            decision === 'accepted'
              ? 'Saved. This exact scope is preserved.'
              : 'Saved. Keep request declined. Any independent preservation rules, if present, are unchanged.',
        },
      };
      return true;
    } catch (error) {
      this.state.keepDecisions = {
        ...this.state.keepDecisions,
        [id]: {
          saving: false,
          error:
            error instanceof Error
              ? error.message
              : 'The answer could not be saved. Refresh this request and try again.',
          feedback: '',
        },
      };
      return false;
    }
  }

  public async refreshKeepRequests(): Promise<void> {
    await this.keepListing.load();
  }

  public async bulkDecideKeep(
    requests: KeepRequest[],
    decision: KeepDecision,
  ): Promise<KeepBulkDecisionResult> {
    let result: KeepBulkDecisionResult;
    try {
      result = await submitBulkKeepDecision(requests, decision);
    } catch (error) {
      if (error instanceof ApiRequestError && error.status === 409) {
        await this.refreshKeepRequests();
      }
      throw error;
    }
    const updated = new Map(result.items.map((request) => [request.id, request]));
    this.state.keepRequests = this.state.keepRequests.map(
      (request) => updated.get(request.id) ?? request,
    );
    this.keepListing.state.items = this.keepListing.state.items.map(
      (request) => updated.get(request.id) ?? request,
    );
    return result;
  }

  async reviewRecipients(returnFocus?: HTMLElement): Promise<void> {
    this.state.recipientReview = null;
    const id = this.state.selectedBatch;
    const review = await api<NoticePreparation>(`/reports/${id}/preparation`);
    if (id !== this.state.selectedBatch) return;
    this.state.recipientReview = review;
    await this.workspace.openModal('recipientReview', returnFocus);
  }

  async openHeldReview(personId: string): Promise<void> {
    this.state.heldError = '';
    this.state.heldReason = '';
    const batch = this.state.selectedBatch;
    const review = await api<NoticeHeldReview>(
      `/reports/${batch}/recipients/${encodeURIComponent(personId)}/review`,
    );
    if (batch !== this.state.selectedBatch || this.state.selectedReport !== `${batch}:${personId}`)
      return;
    this.state.heldPersonId = personId;
    this.state.heldReview = review;
  }

  async resolveHeld(personId: string, exclude: boolean): Promise<void> {
    const review = this.state.heldReview;
    const reason = this.state.heldReason.trim();
    if (
      !review ||
      this.state.heldPersonId !== personId ||
      this.state.heldSaving ||
      (exclude ? !review.canExclude : !review.canApprove)
    )
      return;
    if (exclude && (reason.length < 3 || reason.length > 1000)) {
      this.state.heldError = 'Enter a reason from 3 to 1000 characters.';
      return;
    }
    this.state.heldSaving = true;
    this.state.heldError = '';
    try {
      await api(
        `/reports/${this.state.selectedBatch}/recipients/${encodeURIComponent(personId)}/${exclude ? 'exclude' : 'review'}`,
        'POST',
        {
          revision: review.revision,
          fingerprint: review.fingerprint,
          ...(exclude ? { reason } : {}),
        },
      );
      this.state.heldReview = null;
      this.workspace.notify(
        exclude
          ? 'Not notified. No Send was recorded.'
          : 'Current facts approved. Send remains a separate action.',
      );
      await this.reportListing.load();
    } catch (error) {
      this.state.heldError =
        error instanceof Error ? error.message : 'The action could not be completed.';
    } finally {
      this.state.heldSaving = false;
    }
  }

  async sendNotices(): Promise<void> {
    this.state.preparationProblem = null;
    this.state.preparationMessage = '';
    let result: NoticeQueueResult;
    try {
      result = await api<NoticeQueueResult>(`/reports/${this.state.selectedBatch}/send`, 'POST');
    } catch (error) {
      if (error instanceof ApiRequestError && error.noticePreparation) {
        if (error.noticePreparation.kind === 'recipientReview') {
          await this.reviewRecipients();
        } else {
          if (this.workspace.modal === 'recipientReview') this.workspace.modal = null;
          this.state.preparationProblem = error.noticePreparation;
          this.state.preparationMessage = error.message;
        }
      }
      throw error;
    }
    this.workspace.modal = null;
    await Promise.all([this.deliveryListing.load(), this.reportListing.load()]);
    this.state.queueSummary = result;
    this.workspace.notify(
      result.reviewRequired
        ? `${result.queued} notices queued. Held recipients still need attention.`
        : 'Notice preparation recorded.',
    );
  }

  private requireActivePlanForAction(): void {
    if (!this.hasActivePlanSelection) throw new Error('Select a current active plan first.');
  }

  async refreshDeliveries(): Promise<void> {
    if (
      this.workspace.page !== 'reports' ||
      !this.workspace.admin ||
      !this.hasActivePlanSelection ||
      this.workspace.busy ||
      this.workspace.modal ||
      this.deliveryListing.state.loading
    )
      return;
    await this.deliveryListing.load();
  }

  async reviewFailed(afterId: string | null = null): Promise<void> {
    this.requireActivePlanForAction();
    const id = this.state.selectedBatch;
    const epoch = this.selectionEpoch;
    const query = afterId ? `?afterId=${encodeURIComponent(afterId)}` : '';
    const review = await api<NoticeRetryReview>(`/reports/${id}/failed-retry${query}`);
    if (
      id !== this.state.selectedBatch ||
      epoch !== this.selectionEpoch ||
      this.workspace.page !== 'reports'
    )
      return;
    this.state.failedReviewAfter = afterId;
    this.state.failedReview = review;
  }

  confirmFailedRetry(): void {
    const review = this.state.failedReview;
    if (!review?.eligibleCount) return;
    const afterId = this.state.failedReviewAfter;
    this.workspace.confirm(
      'Retry these failed notices?',
      `Queue the ${review.eligibleCount} eligible recipients shown in this review. ${review.blockedCount} blocked failures stay unchanged. Original messages and notice deadlines are retained. Accepted, excluded, sending and uncertain messages will not be resent. Each explicit retry starts a bounded automatic retry cycle and respects the existing SMTP cooldown.`,
      'RETRY FAILED NOTICES',
      async () => {
        this.requireActivePlanForAction();
        if (this.state.selectedBatch !== review.batchId || this.state.failedReview !== review) {
          throw new Error('The reviewed plan changed. Review its current failed notices again.');
        }
        const result = await api<NoticeRetryQueueResult>(
          `/reports/${review.batchId}/failed-retry`,
          'POST',
          {
            expectedRevision: review.revision,
            fingerprint: review.fingerprint,
            afterId,
            confirmation: 'RETRY FAILED NOTICES',
          },
        );
        this.workspace.modal = null;
        this.state.failedReview = null;
        this.state.nextFailedAfter = result.nextAfterId;
        this.state.remainingFailedCount = result.remainingFailedCount;
        await this.deliveryListing.load();
        this.workspace.notify(
          `${result.queued} failed notices queued; ${result.blocked} blocked notices unchanged.`,
        );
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
