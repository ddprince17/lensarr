import type { Batch } from '../models/batch';
import type { Candidate } from '../models/candidate';
import type { CleanupState } from '../models/cleanup-state';
import type { KeepRequest } from '../models/keep-request';
import type { Policy } from '../models/policy';
import { defaultPolicy } from '../models/policy';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import type { PeopleController } from './people-controller';
import type { ReportsController } from './reports-controller';
export class CleanupController extends FeatureController<CleanupState> {
  readonly selectionLimit = 200;

  constructor(
    workspace: WorkspaceHost,
    readonly people: PeopleController,
    readonly reports: ReportsController,
  ) {
    super(workspace, {
      policy: defaultPolicy(),
      selected: new Set(),
      candidates: [],
      batches: [],
      keepRequests: [],
      showBlocked: false,
      search: '',
      page: 1,
      pageSize: 25,
      tab: 'candidates',
    });
  }
  async load() {
    [this.state.candidates, this.state.batches, this.state.keepRequests] = await Promise.all([
      api<Candidate[]>('/cleanup/preview', 'POST', this.state.policy),
      api<Batch[]>('/cleanup/batches'),
      api<KeepRequest[]>('/keep-requests'),
    ]);
    const eligibleKeys = new Set(
      this.state.candidates.filter((x) => x.eligible).map((x) => x.item.key),
    );
    this.state.selected = new Set([...this.state.selected].filter((key) => eligibleKeys.has(key)));
    await this.people.loadDirectory();
  }

  get candidatePage() {
    const search = this.state.search.trim().toLocaleLowerCase();
    const matches = this.state.candidates.filter(
      (candidate) =>
        (this.state.showBlocked || candidate.eligible) &&
        (!search ||
          `${candidate.item.title} ${candidate.item.year ?? ''} ${candidate.reasons.join(' ')} ${(candidate.warnings ?? []).join(' ')}`
            .toLocaleLowerCase()
            .includes(search)),
    );
    const total = matches.length;
    const pageCount = Math.max(1, Math.ceil(total / this.state.pageSize));
    const page = Math.max(1, Math.min(this.state.page, pageCount));
    const offset = (page - 1) * this.state.pageSize;
    return {
      items: matches.slice(offset, offset + this.state.pageSize),
      total,
      page,
      pageCount,
      start: total ? offset + 1 : 0,
      end: Math.min(offset + this.state.pageSize, total),
    };
  }

  searchCandidates(search: string) {
    this.state.search = search;
    this.state.page = 1;
  }

  showBlockedCandidates(show: boolean) {
    this.state.showBlocked = show;
    this.state.page = 1;
  }

  changePageSize(pageSize: number) {
    this.state.pageSize = pageSize;
    this.state.page = 1;
  }

  changePage(delta: number) {
    const current = this.candidatePage;
    this.state.page = Math.max(1, Math.min(current.page + delta, current.pageCount));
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
  }
  public async previewCleanup() {
    this.state.candidates = await api('/cleanup/preview', 'POST', this.state.policy);
    this.state.selected = new Set();
    this.state.page = 1;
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
    this.state.batches = await api<Batch[]>('/cleanup/batches');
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
    const batch = await api<Batch>('/cleanup/batches', 'POST', {
      name: '',
      policy: this.state.policy,
      itemKeys: [...this.state.selected],
    });
    this.state.batches = [batch, ...this.state.batches];
    this.state.tab = 'batches';
    this.state.selected = new Set();
  }
}
