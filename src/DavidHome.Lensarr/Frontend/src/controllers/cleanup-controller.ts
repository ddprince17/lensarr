import { cleanupPolicyBlock } from '../utils/cleanup-policy-block';
import type { TvNode } from '../models/tv-node';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import { changeCleanupSelection } from './cleanup-selection';
import type { TvBrowseController } from './tv-browse-controller';
import type { TvViewMode } from '../models/tv-view-mode';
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
import type { CleanupReviewItem } from '../models/cleanup-review-item';
import type { KeepBulkDecisionResult } from '../models/keep-bulk-decision-result';
import type { KeepDecision } from '../models/keep-decision';
import type { CleanupPlanConflict } from '../models/cleanup-plan-conflict';
import { ApiRequestError } from '../models/api-request-error';
import { submitBulkKeepDecision } from '../services/keep-bulk-decision';
export class CleanupController extends FeatureController<CleanupState> {
  private tvBrowseController?: TvBrowseController;
  private browseModule?: Promise<TvBrowseController>;
  private viewEpoch = 0;
  get tvBrowse() {
    return this.tvBrowseController!;
  }
  private async ensureTvBrowse() {
    if (this.tvBrowseController) return this.tvBrowseController;
    return (this.browseModule ??= import('./tv-browse-controller').then(
      ({ TvBrowseController }) =>
        (this.tvBrowseController = new TvBrowseController(
          this.workspace,
          () => ({
            policy: this.state.policy,
            showBlocked: this.state.showBlocked,
          }),
          24,
          (page) => this.observeDiscovery(page.items),
        )),
    ));
  }
  readonly batchListing: PagedListing<Batch>;
  readonly historyListing: PagedListing<Batch>;
  private readonly policyDecisions = new Map<string, MediaDiscoveryHit>();
  readonly tvSelections = new Map<string, TvNode>();
  readonly selectionIssues = new Map<string, string[]>();
  readonly selectionNames = new Map<string, string>();
  private readonly selectionRequests = new Map<string, AbortController>();
  private selectionEpoch = 0;
  private readonly selectionRows = new Map<string, MediaDiscoveryHit>();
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
      batches: [],
      history: [],
      activeStatus: 'active',
      historyStatus: 'history',
      summary: null,
      actionBatch: null,
      noticeDays: 7,
      readyEmail: '',
      notifyByEmail: false,
      reviewStatus: null,
      reviewItems: null,
      reviewItemCursors: [null],
      reviewItemPageIndex: 0,
      reviewItemsLoading: false,
      expandedReviewItem: null,
      reviewActions: {},
      reviewEpisodes: {},
      reviewFiles: {},
      reviewLoading: false,
      executionConfirmation: '',
      ownershipConflicts: [],
      keepRequests: [],
      showBlocked: false,
      view: 'grouped',
      search: '',
      tab: 'candidates',
    });
    this.batchListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Batch>>(
          `/cleanup/batches?summaries=true&${query}`,
          'GET',
          undefined,
          signal,
        ),
      (page) => {
        this.state.batches = page.items;
      },
    );
    this.historyListing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Batch>>(
          `/cleanup/batches?summaries=true&${query}`,
          'GET',
          undefined,
          signal,
        ),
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
  }

  override hostDisconnected() {
    this.cancelSelectionChecks();
    this.tvBrowseController?.cancel();
    this.batchListing.cancel();
    this.historyListing.cancel();
    this.cancelReview();
    this.keepListing.cancel();
  }
  async load() {
    await Promise.all([
      this.state.tab === 'candidates' ? this.loadCandidates() : undefined,
      this.refreshBatches(),
      this.loadKeepRequests(),
    ]);
  }
  async loadCandidates() {
    const browse = await this.ensureTvBrowse();
    browse.state.view = this.state.view;
    browse.state.search = this.state.search;
    await browse.load();
  }
  async loadKeepRequests() {
    await this.keepListing.load();
  }
  searchCandidates(search: string) {
    this.state.search = search;
    void this.ensureTvBrowse().then((browse) => {
      browse.state.view = this.state.view;
      browse.search(this.state.search);
    });
  }
  showBlockedCandidates(show: boolean) {
    this.cancelSelectionChecks();
    this.state.showBlocked = show;
    this.tvBrowseController?.reset();
    void this.loadCandidates();
  }
  selectCandidate(candidate: Candidate, selected: boolean) {
    if (
      selected &&
      (!candidate.eligible ||
        !!candidate.eligibility?.blockingReasons?.length ||
        candidate.eligibility?.policyEligible === false ||
        candidate.eligibility?.ancestorPolicyEligible === false)
    )
      return;
    const next = new Set(this.state.selected);
    for (const key of next)
      if (key === candidate.item.key || key.startsWith(candidate.item.key + '~tv~'))
        next.delete(key);
    if (selected) next.add(candidate.item.key);
    this.state.selected = next;
    if (selected) this.selectionNames.set(candidate.item.key, candidate.item.title);
    this.pruneSelectionProofs();
  }

  get partialEpisodeCount() {
    return new Set(
      [...this.state.selected].flatMap((key) => this.tvSelections.get(key)?.episodeKeys ?? []),
    ).size;
  }

  tvSelected(key: string, _rootKey = key.split('~tv~')[0], members?: string[]) {
    return (
      this.state.selected.has(key) ||
      (!!members?.length &&
        members.every((episode) =>
          [...this.state.selected].some((parent) =>
            this.tvSelections.get(parent)?.episodeKeys.includes(episode),
          ),
        )) ||
      [...this.state.selected].some((parent) =>
        this.tvSelections.get(parent)?.episodeKeys.includes(key),
      )
    );
  }

  selectedEpisodes(rootKey: string, season?: number | null) {
    return new Set(
      [...this.state.selected]
        .flatMap((key) => this.tvSelections.get(key)?.episodeKeys ?? [])
        .filter(
          (key) =>
            key.startsWith(rootKey + '~tv~') &&
            (season === undefined || Number(key.split('~tv~')[1].split(':')[0]) === season),
        ),
    ).size;
  }

  checkingSelection(key: string) {
    return this.selectionRequests.has(key);
  }
  get hasSelectionChecks() {
    return this.selectionRequests.size > 0;
  }
  selectionTitle(key: string) {
    const proof = this.tvSelections.get(key);
    const suffix = key.split('~tv~')[1];
    if (proof && suffix?.includes(':') && proof.item.scopeKind !== 'episode')
      return `${proof.item.title} / Episode ${suffix.split(':')[1]}`;
    return proof?.item.title ?? this.selectionNames.get(key) ?? 'Selected title';
  }
  removeSelection(key: string) {
    this.selectionRequests.get(key)?.abort();
    this.selectionRequests.delete(key);
    this.state.selected = new Set([...this.state.selected].filter((selected) => selected !== key));
    this.selectionIssues.delete(key);
    this.state.ownershipConflicts = this.state.ownershipConflicts.filter(
      (conflict) => conflict.itemKey !== key,
    );
    this.pruneSelectionProofs();
  }

  cancelSelectionChecks() {
    ++this.selectionEpoch;
    for (const request of this.selectionRequests.values()) request.abort();
    this.selectionRequests.clear();
    this.selectionRows.clear();
  }

  clearSelection() {
    this.cancelSelectionChecks();
    this.state.selected = new Set();
    this.tvSelections.clear();
    this.policyDecisions.clear();
    this.selectionNames.clear();
    this.selectionIssues.clear();
    this.state.ownershipConflicts = [];
  }

  preparedSelection(row: MediaDiscoveryHit, revision: string) {
    const proof = row.preparedSelection;
    const ownership = row.activePlan !== undefined ? row.activePlan : proof?.activePlan;
    return row.canReview &&
      !this.policyBlocked(row) &&
      !ownership &&
      proof?.complete &&
      proof.eligible &&
      proof.fingerprint &&
      proof.revision === revision &&
      row.preparedPolicyKey === JSON.stringify(this.state.policy)
      ? proof
      : null;
  }

  checkPageSelections(rows: MediaDiscoveryHit[], revision: string, selected: boolean) {
    const nodes = rows.map((row) =>
      selected
        ? this.preparedSelection(row, revision)
        : (this.tvSelections.get(row.key) ?? row.preparedSelection),
    );
    if (nodes.some((node) => !node)) {
      this.workspace.notify(
        'A selection is no longer ready. Reload this page. No selection was changed.',
      );
      return;
    }
    this.applyPreparedSelection(nodes as TvNode[], selected);
  }

  private applyPreparedSelection(nodes: TvNode[], selected: boolean) {
    const next = changeCleanupSelection(
      { selected: this.state.selected, proofs: this.tvSelections },
      nodes,
      selected,
    );
    if (!next) {
      this.workspace.notify(
        'This change cannot form a verified selection. No selection was changed. Remove the parent first to choose independent safe scopes.',
      );
      return;
    }
    this.tvSelections.clear();
    for (const [key, proof] of next.proofs) this.tvSelections.set(key, proof);
    this.state.selected = next.selected;
    this.pruneSelectionProofs();
    this.workspace.requestUpdate();
  }

  policyBlocked(row: MediaDiscoveryHit): boolean {
    if (
      !!row.eligibility?.blockingReasons?.length ||
      row.eligibility?.policyEligible === false ||
      row.eligibility?.ancestorPolicyEligible === false
    )
      return true;
    return [...this.policyDecisions.values()].some((decision) => cleanupPolicyBlock(row, decision));
  }
  private updateOwnershipIssue(
    key: string,
    ownership: CleanupPlanConflict | null | undefined,
  ): boolean {
    const current = this.selectionIssues.get(key) ?? [];
    const retained = current.filter(
      (issue) =>
        !issue.startsWith('This scope is already in an active cleanup plan.') &&
        !issue.startsWith('Active plan ownership is still being indexed.'),
    );
    if (ownership) {
      retained.push(
        ownership.indexReady
          ? 'This scope is already in an active cleanup plan. Remove it before creating a draft.'
          : 'Active plan ownership is still being indexed. Refresh before creating a draft.',
      );
    }
    if (
      current.length === retained.length &&
      current.every((issue, index) => issue === retained[index])
    ) {
      return false;
    }
    if (retained.length) {
      this.selectionIssues.set(key, retained);
    } else {
      this.selectionIssues.delete(key);
    }
    return true;
  }
  observeDiscovery(rows: MediaDiscoveryHit[]) {
    let changed = false;
    for (const row of rows) {
      const ownership =
        row.activePlan !== undefined ? row.activePlan : row.preparedSelection?.activePlan;
      if (this.state.selected.has(row.key)) {
        changed = this.updateOwnershipIssue(row.key, ownership) || changed;
      }
      if (!row.eligibility) continue;
      const blocked =
        !!row.eligibility.blockingReasons?.length ||
        row.eligibility.policyEligible === false ||
        row.eligibility.ancestorPolicyEligible === false;
      if (blocked) this.policyDecisions.set(row.key, row);
      else this.policyDecisions.delete(row.key);
      // Bounded display observations; selected issues remain until explicitly rechecked/removed.
      while (this.policyDecisions.size > 128)
        this.policyDecisions.delete(this.policyDecisions.keys().next().value!);
      if (!blocked) continue;
      for (const [key, request] of this.selectionRequests) {
        const pending = this.selectionRows.get(key);
        if (pending && cleanupPolicyBlock(pending, row)) {
          request.abort();
          this.selectionRequests.delete(key);
          this.selectionRows.delete(key);
          this.selectionIssues.set(key, [
            'This scope is read-only because its ancestor or own policy decision changed.',
          ]);
          changed = true;
        }
      }
      for (const selected of this.state.selected) {
        const proof = this.tvSelections.get(selected);
        const target = {
          key: selected,
          rootKey: selected.split('~tv~')[0],
          seasonNumber: proof?.seasonNumber ?? null,
        };
        if (selected === row.rootKey || cleanupPolicyBlock(target, row)) {
          this.selectionIssues.set(selected, [
            'This selection is read-only because its scope or ancestor is excluded by the cleanup policy. Remove it or refresh and review the policy.',
          ]);
          changed = true;
        }
      }
    }
    if (changed) this.workspace.requestUpdate();
  }
  get hasBlockedSelections() {
    return [...this.state.selected].some((key) => this.selectionIssues.has(key));
  }

  checkTvSelection(row: MediaDiscoveryHit, selected: boolean, revision: string) {
    const proof = selected
      ? this.preparedSelection(row, revision)
      : (this.tvSelections.get(row.key) ?? row.preparedSelection);
    if (!proof) return;
    this.selectionIssues.delete(row.key);
    this.applyPreparedSelection([proof], selected);
  }

  private pruneSelectionProofs() {
    for (const key of this.tvSelections.keys())
      if (!this.state.selected.has(key)) this.tvSelections.delete(key);
    for (const key of this.selectionNames.keys())
      if (!this.state.selected.has(key)) this.selectionNames.delete(key);
  }

  selectTv(node: TvNode, selected: boolean, _parentKey?: string) {
    this.applyPreparedSelection([node], selected);
  }

  async setView(view: TvViewMode) {
    const epoch = ++this.viewEpoch,
      browser = await this.ensureTvBrowse();
    if (epoch !== this.viewEpoch) return;
    this.state.view = view;
    browser.state.search = this.state.search;
    await browser.view(view);
  }

  public policyUpdate(key: keyof Policy, value: unknown) {
    this.clearSelection();
    this.state.policy = { ...this.state.policy, [key]: value };
    this.tvBrowseController?.reset();
  }
  public async previewCleanup() {
    this.clearSelection();
    this.tvBrowseController?.reset();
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

  public async changeKeepDecision(
    request: KeepRequest,
    decision: string,
    reason: string,
  ): Promise<void> {
    if (!request.canChangeDecision) {
      throw new Error(
        'This keep request can no longer be changed. Refresh the requests and try again.',
      );
    }
    const updated = await api<KeepRequest>(`/keep-requests/${request.id}/decision`, 'POST', {
      decision,
      expectedVersion: request.decisionVersion,
      expectedPlanRevision: request.planRevision,
      reason,
    });
    this.state.keepRequests = this.state.keepRequests.map((item) =>
      item.id === updated.id ? updated : item,
    );
    this.keepListing.state.items = this.keepListing.state.items.map((item) =>
      item.id === updated.id ? updated : item,
    );
    this.workspace.notify(
      decision === 'accepted' ? 'Keep request accepted.' : 'Keep request declined.',
    );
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
        await this.keepListing.load();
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
      expectedRevision: this.state.actionBatch!.revision,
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

  private reviewFlow?: Promise<import('./cleanup-review-flow').CleanupReviewFlow>;

  private loadReviewFlow() {
    return (this.reviewFlow ??= import('./cleanup-review-flow').then(
      ({ CleanupReviewFlow }) => new CleanupReviewFlow(this.workspace, this.state),
    ));
  }

  async openExecutionReview(batch: Batch): Promise<void> {
    this.cancelReview();
    this.state.actionBatch = batch;
    this.state.reviewStatus = null;
    this.state.reviewItems = null;
    this.state.reviewItemCursors = [null];
    this.state.reviewItemPageIndex = 0;
    this.state.reviewActions = {};
    this.state.reviewEpisodes = {};
    this.state.reviewFiles = {};
    this.state.expandedReviewItem = null;
    this.state.executionConfirmation = '';
    await this.workspace.openModal('cleanupReview');
    if (this.workspace.modal === 'cleanupReview') {
      const flow = await this.loadReviewFlow();
      if (this.workspace.modal === 'cleanupReview') await flow.start(false);
    }
  }

  async refreshExecutionReview(): Promise<void> {
    if (
      this.state.reviewLoading ||
      this.state.reviewStatus?.status === 'queued' ||
      this.state.reviewStatus?.status === 'running'
    ) {
      return;
    }
    this.state.reviewLoading = true;
    this.state.executionConfirmation = '';
    try {
      await (await this.loadReviewFlow()).start(true);
    } catch (error) {
      this.workspace.error = (error as Error).message;
      this.state.reviewLoading = false;
    }
  }

  cancelReview(): void {
    void this.reviewFlow?.then((flow) => flow.cancel());
    this.state.reviewLoading = false;
    this.state.reviewItemsLoading = false;
  }

  previousReviewItems(): void {
    void this.loadReviewFlow().then((flow) => flow.previousItems());
  }

  nextReviewItems(): void {
    void this.loadReviewFlow().then((flow) => flow.nextItems());
  }

  toggleReviewItem(item: CleanupReviewItem): void {
    void this.loadReviewFlow().then((flow) => flow.toggleItem(item));
  }

  previousReviewActions(position: number): void {
    void this.loadReviewFlow().then((flow) => flow.previousActions(position));
  }

  nextReviewActions(position: number): void {
    void this.loadReviewFlow().then((flow) => flow.nextActions(position));
  }

  previousReviewEpisodes(position: number): void {
    void this.loadReviewFlow().then((flow) => flow.previousEpisodes(position));
  }

  nextReviewEpisodes(position: number): void {
    void this.loadReviewFlow().then((flow) => flow.nextEpisodes(position));
  }

  toggleReviewFiles(itemPosition: number, actionPosition: number): void {
    void this.loadReviewFlow().then((flow) => flow.toggleFiles(itemPosition, actionPosition));
  }

  previousReviewFiles(itemPosition: number, actionPosition: number): void {
    void this.loadReviewFlow().then((flow) => flow.previousFiles(itemPosition, actionPosition));
  }

  nextReviewFiles(itemPosition: number, actionPosition: number): void {
    void this.loadReviewFlow().then((flow) => flow.nextFiles(itemPosition, actionPosition));
  }

  get canConfirmReview(): boolean {
    const { actionBatch, reviewStatus: status, reviewItems: page } = this.state;
    return !!(
      actionBatch &&
      status?.canConfirm &&
      status.reviewId &&
      status.status === 'current' &&
      status.batchId === actionBatch.id &&
      status.batchRevision === actionBatch.revision &&
      status.completedGeneration === status.requestedGeneration &&
      status.eligibleCount > 0 &&
      !this.state.reviewLoading &&
      !this.state.reviewItemsLoading &&
      !status.stale &&
      page &&
      !page.stale &&
      page.batchRevision === status.batchRevision &&
      page.generation === status.completedGeneration
    );
  }

  async executeBatch(): Promise<void> {
    const status = this.state.reviewStatus;
    if (!status || !this.canConfirmReview || this.state.executionConfirmation !== 'DELETE MEDIA') {
      throw new Error('Wait for current checks to finish and type DELETE MEDIA to confirm.');
    }
    try {
      await api(`/cleanup/batches/${status.batchId}/execute`, 'POST', {
        confirmation: this.state.executionConfirmation,
        reviewId: status.reviewId,
      });
    } catch (error) {
      if (this.state.reviewStatus?.reviewId === status.reviewId) {
        this.state.executionConfirmation = '';
        this.state.reviewStatus = { ...status, canConfirm: false, stale: true };
      }
      throw error;
    }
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
    if (this.hasSelectionChecks || this.hasBlockedSelections)
      throw new Error('Review the selected scopes before creating a draft.');
    try {
      await api<Batch>('/cleanup/batches', 'POST', {
        name: '',
        policy: this.state.policy,
        itemKeys: [...this.state.selected],
        scopeFingerprints: Object.fromEntries(
          [...this.state.selected].map((key) => [
            key,
            this.tvSelections.get(key)?.fingerprint || '',
          ]),
        ),
      });
    } catch (error) {
      if (error instanceof ApiRequestError && error.status === 409 && error.cleanupPlans?.length) {
        this.state.ownershipConflicts = error.cleanupPlans;
        this.workspace.requestUpdate();
      }
      if (!(error instanceof ApiRequestError) || (error.status >= 500 && error.status !== 503))
        throw new Error(
          'Draft creation could not be confirmed. Check active plans before trying again. Your selection is preserved.',
          { cause: error },
        );
      throw error;
    }
    this.state.ownershipConflicts = [];
    this.batchListing.reset();
    this.state.tab = 'batches';
    this.clearSelection();
    try {
      await this.refreshBatches();
      if (this.batchListing.state.error) throw new Error(this.batchListing.state.error);
    } catch (error) {
      throw new Error(
        'Draft was created, but the plan list could not be refreshed. Reload active plans. Do not create the draft again.',
        { cause: error },
      );
    }
  }

  async refreshOwnershipCandidates(): Promise<void> {
    const keys = [...this.state.selected];
    if (keys.length === 0) {
      this.state.ownershipConflicts = [];
      return;
    }
    const refreshed = await api<{
      items: Array<{ item: { key: string }; activePlan: CleanupPlanConflict | null }>;
    }>('/cleanup/selections/preview', 'POST', { policy: this.state.policy, itemKeys: keys });
    const byKey = new Map(refreshed.items.map((item) => [item.item.key, item.activePlan]));
    this.state.ownershipConflicts = refreshed.items
      .map((item) => item.activePlan)
      .filter((item): item is CleanupPlanConflict => !!item);
    const browser = await this.ensureTvBrowse();
    for (const row of browser.listing.state.items) {
      if (byKey.has(row.key)) {
        row.activePlan = byKey.get(row.key) ?? null;
      }
    }
    for (const key of keys) {
      this.updateOwnershipIssue(key, byKey.get(key));
    }
    this.workspace.requestUpdate();
  }

  openActivePlan(owner: { name: string }): void {
    this.state.tab = 'batches';
    this.state.activeStatus = 'active';
    void this.batchListing.load(new URLSearchParams({ activity: 'active', search: owner.name }));
    if (location.hash !== '#cleanup') {
      location.hash = 'cleanup';
    }
    this.workspace.requestUpdate();
  }
}
