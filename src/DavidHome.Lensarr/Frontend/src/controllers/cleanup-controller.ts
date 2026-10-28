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
export class CleanupController extends FeatureController<CleanupState> {
  readonly selectionLimit = 200;
  readonly listing: PagedListing<Candidate>;
  readonly batchListing: PagedListing<Batch>;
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
    await this.batchListing.load();
  }

  async approveBatch(b: Batch): Promise<void> {
    await api(`/cleanup/batches/${b.id}/approve`, 'POST', {
      confirmation: 'APPROVE DELETION',
    });
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
  async confirmNotices(b: Batch): Promise<void> {
    await api(`/cleanup/batches/${b.id}/notices`, 'POST', {
      confirmation: 'NOTICES SENT',
    });
    this.workspace.modal = null;
    await this.workspace.loadPage();
  }
  async executeBatch(b: Batch): Promise<void> {
    await api(`/cleanup/batches/${b.id}/execute`, 'POST', {
      confirmation: 'DELETE MEDIA',
    });
    this.workspace.modal = null;
    this.workspace.notify('Execution queued. Results appear in this batch.');
    await this.workspace.poll();
  }
  async cancelBatch(b: Batch): Promise<void> {
    await api(`/cleanup/batches/${b.id}/cancel`, 'POST');
    await this.workspace.loadPage();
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
