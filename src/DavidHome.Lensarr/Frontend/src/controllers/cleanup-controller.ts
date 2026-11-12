import { cleanupPolicyBlock } from '../utils/cleanup-policy-block';
import type { TvNode } from '../models/tv-node';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import { certifyTvScope } from '../services/tv-browse-api';
import { ApiRequestError } from '../models/api-request-error';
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
import type { CleanupExecutionReview } from '../models/cleanup-execution-review';
export class CleanupController extends FeatureController<CleanupState> {
  readonly selectionLimit = 200;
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
  private reviewRequest?: AbortController;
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
      executionReview: null,
      reviewLoading: false,
      executionConfirmation: '',
      keepRequests: [],
      showBlocked: false,
      view: 'grouped',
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
    await Promise.all([this.loadCandidates(), this.refreshBatches(), this.loadKeepRequests()]);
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
        candidate.eligibility?.policyEligible === false ||
        candidate.eligibility?.ancestorPolicyEligible === false)
    )
      return;
    const next = new Set(this.state.selected);
    for (const key of next)
      if (key === candidate.item.key || key.startsWith(candidate.item.key + '~tv~'))
        next.delete(key);
    if (selected && next.size < this.selectionLimit) next.add(candidate.item.key);
    this.state.selected = next;
    if (selected) this.selectionNames.set(candidate.item.key, candidate.item.title);
    this.pruneSelectionProofs();
  }

  get partialEpisodeCount() {
    return [...this.state.selected]
      .filter((key) => key.includes('~tv~'))
      .reduce((sum, key) => sum + (this.tvSelections.get(key)?.episodeCount ?? 1), 0);
  }

  tvSelected(key: string) {
    return (
      this.state.selected.has(key) ||
      this.state.selected.has(key.split('~tv~')[0]) ||
      [...this.state.selected].some((parent) =>
        this.tvSelections.get(parent)?.episodeKeys.includes(key),
      )
    );
  }

  selectedEpisodes(rootKey: string, season?: number | null) {
    return [...this.state.selected].reduce((count, key) => {
      const proof = this.tvSelections.get(key);
      return (
        count +
        (key.startsWith(rootKey + '~tv~') &&
        proof &&
        (season === undefined || proof.seasonNumber === season)
          ? proof.episodeCount
          : 0)
      );
    }, 0);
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
  }

  async checkPageSelections(rows: MediaDiscoveryHit[], revision: string, selected: boolean) {
    const reviewable = rows.filter((row) => row.canReview && !this.policyBlocked(row));
    if (!selected) {
      for (const row of rows) await this.checkTvSelection(row, false, revision);
      return;
    }
    const additions = reviewable.filter((row) => !this.tvSelected(row.key));
    const finite = additions.reduce(
      (count, row) => count + (row.kind === 'episode' ? row.episodeCount : 0),
      0,
    );
    if (
      this.partialEpisodeCount + finite > this.selectionLimit ||
      this.state.selected.size + additions.length > this.selectionLimit
    ) {
      this.workspace.notify(
        'This page exceeds the 200-item selection limit. Choose fewer items. No items from this page were added.',
      );
      return;
    }
    for (const row of additions) await this.checkTvSelection(row, true, revision);
  }

  policyBlocked(row: MediaDiscoveryHit): boolean {
    if (
      row.eligibility?.policyEligible === false ||
      row.eligibility?.ancestorPolicyEligible === false
    )
      return true;
    return [...this.policyDecisions.values()].some((decision) => cleanupPolicyBlock(row, decision));
  }
  observeDiscovery(rows: MediaDiscoveryHit[]) {
    let changed = false;
    for (const row of rows) {
      if (!row.eligibility) continue;
      const blocked =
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
        if (cleanupPolicyBlock(target, row)) {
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

  async checkTvSelection(row: MediaDiscoveryHit, selected: boolean, revision: string) {
    this.selectionRequests.get(row.key)?.abort();
    this.selectionRequests.delete(row.key);
    this.selectionIssues.delete(row.key);
    if (!selected && (row.kind === 'movie' || row.kind === 'series')) {
      this.selectCandidate({ item: row.item, eligible: false, reasons: [], warnings: [] }, false);
      return;
    }
    if (!selected) {
      const proof = this.tvSelections.get(row.key);
      this.selectTv(
        proof ??
          ({
            key: row.key,
            episodeKeys:
              row.kind === 'season'
                ? [...this.state.selected].filter((key) => key.startsWith(row.key + ':'))
                : [row.key],
            episodeCount: row.episodeCount,
            seasonNumber: row.seasonNumber,
            episodeNumber: row.episodeNumber,
            item: row.item,
          } as TvNode),
        false,
      );
      return;
    }
    if (!row.canReview || !revision || this.policyBlocked(row)) return;
    const request = new AbortController(),
      epoch = this.selectionEpoch;
    this.selectionRequests.set(row.key, request);
    this.selectionRows.set(row.key, row);
    this.workspace.requestUpdate();
    try {
      if (row.kind === 'series' || row.kind === 'movie') {
        const response = await api<{ items: Candidate[] }>(
          '/cleanup/selections/preview',
          'POST',
          { policy: this.state.policy, itemKeys: [row.key] },
          request.signal,
        );
        if (request.signal.aborted || epoch !== this.selectionEpoch || this.policyBlocked(row))
          return;
        const candidate = response.items.find((item) => item.item.key === row.key);
        if (!candidate)
          throw new Error('The selected title is no longer available. Reload the list.');
        if (
          !candidate.eligible ||
          candidate.eligibility?.policyEligible === false ||
          candidate.eligibility?.ancestorPolicyEligible === false
        ) {
          this.selectionIssues.set(
            row.key,
            candidate.reasons.length ? candidate.reasons : ['This title is excluded from cleanup.'],
          );
          return;
        }
        this.selectCandidate(candidate, true);
        return;
      }
      const proof = await certifyTvScope(row, revision, this.state.policy, request.signal);
      if (request.signal.aborted || epoch !== this.selectionEpoch || this.policyBlocked(row))
        return;
      if (!proof.eligible || !proof.complete) {
        this.selectionIssues.set(
          row.key,
          proof.reasons.length ? proof.reasons : ['This scope cannot be verified for cleanup.'],
        );
        return;
      }
      this.selectTv(proof, true);
    } catch (error) {
      if (!request.signal.aborted && epoch === this.selectionEpoch) {
        this.selectionIssues.set(row.key, [
          error instanceof ApiRequestError && error.status === 409
            ? 'The library changed or this scope cannot be certified. Reload this list and review the selection.'
            : error instanceof Error
              ? error.message
              : 'This selection could not be checked.',
        ]);
      }
    } finally {
      if (this.selectionRequests.get(row.key) === request) {
        this.selectionRequests.delete(row.key);
        this.selectionRows.delete(row.key);
      }
      this.workspace.requestUpdate();
    }
  }

  private pruneSelectionProofs() {
    for (const key of this.tvSelections.keys())
      if (!this.state.selected.has(key)) this.tvSelections.delete(key);
    for (const key of this.selectionNames.keys())
      if (!this.state.selected.has(key)) this.selectionNames.delete(key);
  }

  selectTv(node: TvNode, selected: boolean) {
    if (selected && (!node.complete || !node.eligible)) return;
    this.tvSelections.set(node.key, node);
    const next = new Set(this.state.selected);
    const root = node.key.split('~tv~')[0];
    const broad = next.delete(root);
    for (const key of [...next]) {
      const parent = this.tvSelections.get(key);
      if (parent?.episodeKeys.includes(node.key) && key !== node.key) {
        next.delete(key);
        for (const child of parent.episodeKeys)
          if (child !== node.key) {
            next.add(child);
            if (!this.tvSelections.has(child))
              this.tvSelections.set(child, {
                ...parent,
                key: child,
                episodeCount: 1,
                episodeKeys: [child],
                fingerprint: parent.episodeFingerprints[child],
                assetKeys: parent.episodeAssets[child] || [],
              });
          }
      }
    }
    if (selected) {
      if (!node.complete || !node.eligible) return;
      for (const child of node.episodeKeys) next.delete(child);
      next.add(node.key);
    } else {
      next.delete(node.key);
      for (const child of node.episodeKeys) next.delete(child);
    }
    const count = [...next]
      .filter((key) => key.includes('~tv~'))
      .reduce((sum, key) => sum + (this.tvSelections.get(key)?.episodeCount ?? 1), 0);
    if (count > 200 || next.size > this.selectionLimit) {
      this.pruneSelectionProofs();
      this.workspace.notify('Choose at most 200 finite episodes. This selection was not added.');
      return;
    }
    this.state.selected = next;
    this.pruneSelectionProofs();
    if (broad)
      this.workspace.notify(
        'Whole-series selection cleared. Only your explicit finite selections remain.',
      );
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
    if (this.hasSelectionChecks || this.hasBlockedSelections)
      throw new Error('Review the selected scopes before creating a draft.');
    await api<Batch>('/cleanup/batches', 'POST', {
      name: '',
      policy: this.state.policy,
      itemKeys: [...this.state.selected],
      scopeFingerprints: Object.fromEntries(
        [...this.state.selected]
          .filter((key) => key.includes('~tv~'))
          .map((key) => [key, this.tvSelections.get(key)?.fingerprint || '']),
      ),
    });
    this.batchListing.reset();
    await this.refreshBatches();
    this.state.tab = 'batches';
    this.clearSelection();
  }
}
