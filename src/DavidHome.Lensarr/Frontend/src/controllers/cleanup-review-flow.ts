import type { WorkspaceHost } from '../models/workspace-host';
import type { CleanupState } from '../models/cleanup-state';
import type { Batch } from '../models/batch';
import type { CleanupReviewItem } from '../models/cleanup-review-item';
import type { CleanupAction } from '../models/cleanup-action';
import type { MediaFile } from '../models/media-file';
import type { CleanupReviewPage } from '../models/cleanup-review-page';
import type { CleanupReviewStatus } from '../models/cleanup-review-status';
import { api } from '../services/api-client';

/** Lazy background status and immutable result paging for the destructive review dialog. */
export class CleanupReviewFlow {
  private request?: AbortController;
  private pollTimer?: number;
  private pollDelay = 250;
  private sequence = 0;

  constructor(
    private readonly workspace: WorkspaceHost,
    private readonly state: CleanupState,
  ) {}

  start(refresh: boolean): Promise<void> {
    return this.requestReview(refresh);
  }

  cancel(): void {
    ++this.sequence;
    this.request?.abort();
    this.request = undefined;
    if (this.pollTimer !== undefined) window.clearTimeout(this.pollTimer);
    this.pollTimer = undefined;
    this.state.reviewLoading = false;
    this.state.reviewItemsLoading = false;
  }

  private async requestReview(refresh: boolean): Promise<void> {
    const batch = this.state.actionBatch;
    if (!batch || this.workspace.modal !== 'cleanupReview') return;
    if (
      refresh &&
      (this.state.reviewStatus?.status === 'queued' ||
        this.state.reviewStatus?.status === 'running')
    ) {
      return;
    }
    const sequence = ++this.sequence;
    this.pollDelay = 250;
    this.request?.abort();
    const request = (this.request = new AbortController());
    if (this.pollTimer !== undefined) window.clearTimeout(this.pollTimer);
    this.pollTimer = undefined;
    this.state.reviewLoading = true;
    this.workspace.error = '';
    const status = this.state.reviewStatus;
    const body = {
      expectedRevision: status?.batchRevision ?? batch.revision,
      ...(status ? { lastSeenGeneration: status.requestedGeneration } : {}),
      refresh,
    };
    try {
      const updated = await api<CleanupReviewStatus>(
        `/cleanup/batches/${batch.id}/review`,
        'POST',
        body,
        request.signal,
      );
      if (
        request.signal.aborted ||
        sequence !== this.sequence ||
        this.workspace.modal !== 'cleanupReview'
      )
        return;
      await this.applyStatus(updated, sequence);
      this.scheduleStatus(sequence);
    } catch (error) {
      if (!request.signal.aborted && sequence === this.sequence) {
        this.workspace.error = (error as Error).message;
        if (refresh && this.state.reviewStatus) {
          this.state.reviewStatus = { ...this.state.reviewStatus, stale: true, canConfirm: false };
          if (this.state.reviewItems)
            this.state.reviewItems = { ...this.state.reviewItems, stale: true };
        }
      }
    } finally {
      if (!request.signal.aborted && sequence === this.sequence) this.state.reviewLoading = false;
    }
  }

  private scheduleStatus(sequence: number): void {
    if (this.workspace.modal !== 'cleanupReview' || sequence !== this.sequence) return;
    const status = this.state.reviewStatus;
    if (!status || ['stale', 'failed', 'cancelled'].includes(status.status)) return;
    if (status.status === 'current') {
      const remaining = status.expiresAt ? Date.parse(status.expiresAt) - Date.now() : 0;
      if (remaining > 0 && status.canConfirm)
        this.pollTimer = window.setTimeout(() => void this.pollStatus(sequence), remaining + 100);
      return;
    }
    // Show fast checks promptly, then return to the normal cadence for slow servers.
    const delay = ['queued', 'running'].includes(status.status) ? this.pollDelay : 2000;
    this.pollTimer = window.setTimeout(() => void this.pollStatus(sequence), delay);
    this.pollDelay = Math.min(delay * 2, 2000);
  }

  private async pollStatus(sequence: number): Promise<void> {
    const batch = this.state.actionBatch;
    if (!batch || sequence !== this.sequence || this.workspace.modal !== 'cleanupReview') return;
    try {
      const updated = await api<CleanupReviewStatus>(`/cleanup/batches/${batch.id}/review/status`);
      if (sequence !== this.sequence || this.workspace.modal !== 'cleanupReview') return;
      await this.applyStatus(updated, sequence);
      this.scheduleStatus(sequence);
    } catch (error) {
      if (sequence === this.sequence && this.workspace.modal === 'cleanupReview') {
        this.workspace.error = (error as Error).message;
        this.scheduleStatus(sequence);
      }
    }
  }

  private async applyStatus(status: CleanupReviewStatus, sequence: number): Promise<void> {
    const previous = this.state.reviewStatus;
    if (previous?.reviewId !== status.reviewId || !status.canConfirm || status.stale) {
      this.state.executionConfirmation = '';
    }
    this.state.reviewStatus = status;
    if (status.completedGeneration === null) {
      this.state.reviewItems = null;
      return;
    }
    const page = this.state.reviewItems;
    if (
      page?.generation === status.completedGeneration &&
      page.batchRevision === status.batchRevision
    ) {
      this.state.reviewItems = { ...page, stale: status.stale };
      return;
    }
    if (previous?.completedGeneration !== status.completedGeneration || page === null) {
      this.state.reviewItemCursors = [null];
      this.state.reviewItemPageIndex = 0;
      this.state.expandedReviewItem = null;
      this.state.reviewActions = {};
      this.state.reviewEpisodes = {};
      this.state.reviewFiles = {};
      await this.loadItems(null, 0, sequence);
    }
  }

  private query(revision: number, generation: number, cursor: string | null): string {
    const query = new URLSearchParams({
      revision: String(revision),
      generation: String(generation),
      pageSize: '25',
    });
    if (cursor) query.set('cursor', cursor);
    return query.toString();
  }

  private async loadItems(
    cursor: string | null,
    index: number,
    sequence = this.sequence,
  ): Promise<void> {
    const batch = this.state.actionBatch;
    const status = this.state.reviewStatus;
    if (!batch || !status || status.completedGeneration === null || sequence !== this.sequence)
      return;
    this.state.reviewItemsLoading = true;
    try {
      const page = await api<CleanupReviewPage<CleanupReviewItem>>(
        `/cleanup/batches/${batch.id}/review/items?${this.query(status.batchRevision, status.completedGeneration, cursor)}`,
      );
      if (sequence !== this.sequence || this.workspace.modal !== 'cleanupReview') return;
      this.state.reviewItems = page;
      this.state.reviewItemPageIndex = index;
      this.state.reviewItemCursors = this.state.reviewItemCursors.slice(0, index + 1);
      if (page.nextCursor && index + 1 === this.state.reviewItemCursors.length) {
        this.state.reviewItemCursors = [...this.state.reviewItemCursors, page.nextCursor];
      }
    } catch (error) {
      if (sequence === this.sequence) this.workspace.error = (error as Error).message;
    } finally {
      if (sequence === this.sequence) this.state.reviewItemsLoading = false;
    }
  }

  previousItems(): void {
    const index = this.state.reviewItemPageIndex - 1;
    if (index >= 0) void this.loadItems(this.state.reviewItemCursors[index] ?? null, index);
  }

  nextItems(): void {
    const page = this.state.reviewItems;
    const index = this.state.reviewItemPageIndex + 1;
    if (page?.hasMore && this.state.reviewItemCursors[index]) {
      void this.loadItems(this.state.reviewItemCursors[index], index);
    }
  }

  toggleItem(item: CleanupReviewItem): void {
    if (this.state.expandedReviewItem === item.position) {
      this.state.expandedReviewItem = null;
      return;
    }
    this.state.expandedReviewItem = item.position;
    if (item.actionCount && !this.state.reviewActions[item.position]?.page)
      void this.loadActions(item.position, null, 0);
    if (item.episodeCount && !this.state.reviewEpisodes[item.position]?.page)
      void this.loadEpisodes(item.position, null, 0);
  }

  private binding(): {
    batch: Batch;
    revision: number;
    generation: number;
    sequence: number;
  } | null {
    const batch = this.state.actionBatch;
    const page = this.state.reviewItems;
    if (!batch || !page) return null;
    return {
      batch,
      revision: page.batchRevision,
      generation: page.generation,
      sequence: this.sequence,
    };
  }

  private async loadActions(position: number, cursor: string | null, index: number): Promise<void> {
    const binding = this.binding();
    if (!binding) return;
    const previous = this.state.reviewActions[position] ?? {
      page: null,
      cursors: [null],
      index: 0,
      loading: false,
    };
    this.state.reviewActions = {
      ...this.state.reviewActions,
      [position]: { ...previous, loading: true },
    };
    try {
      const page = await api<CleanupReviewPage<CleanupAction>>(
        `/cleanup/batches/${binding.batch.id}/review/items/${position}/actions?${this.query(binding.revision, binding.generation, cursor)}`,
      );
      if (binding.sequence !== this.sequence || this.workspace.modal !== 'cleanupReview') return;
      const cursors = previous.cursors.slice(0, index + 1);
      if (page.nextCursor && cursors.length === index + 1) cursors.push(page.nextCursor);
      this.state.reviewActions = {
        ...this.state.reviewActions,
        [position]: { page, cursors, index, loading: false },
      };
    } catch (error) {
      if (binding.sequence === this.sequence) this.workspace.error = (error as Error).message;
      this.state.reviewActions = {
        ...this.state.reviewActions,
        [position]: { ...previous, loading: false },
      };
    }
  }

  nextActions(position: number): void {
    const child = this.state.reviewActions[position];
    if (child?.page?.nextCursor)
      void this.loadActions(position, child.page.nextCursor, child.index + 1);
  }

  previousActions(position: number): void {
    const child = this.state.reviewActions[position];
    if (child && child.index > 0)
      void this.loadActions(position, child.cursors[child.index - 1] ?? null, child.index - 1);
  }

  private async loadEpisodes(
    position: number,
    cursor: string | null,
    index: number,
  ): Promise<void> {
    const binding = this.binding();
    if (!binding) return;
    const previous = this.state.reviewEpisodes[position] ?? {
      page: null,
      cursors: [null],
      index: 0,
      loading: false,
    };
    this.state.reviewEpisodes = {
      ...this.state.reviewEpisodes,
      [position]: { ...previous, loading: true },
    };
    try {
      const page = await api<CleanupReviewPage<string>>(
        `/cleanup/batches/${binding.batch.id}/review/items/${position}/episodes?${this.query(binding.revision, binding.generation, cursor)}`,
      );
      if (binding.sequence !== this.sequence || this.workspace.modal !== 'cleanupReview') return;
      const cursors = previous.cursors.slice(0, index + 1);
      if (page.nextCursor && cursors.length === index + 1) cursors.push(page.nextCursor);
      this.state.reviewEpisodes = {
        ...this.state.reviewEpisodes,
        [position]: { page, cursors, index, loading: false },
      };
    } catch (error) {
      if (binding.sequence === this.sequence) this.workspace.error = (error as Error).message;
      this.state.reviewEpisodes = {
        ...this.state.reviewEpisodes,
        [position]: { ...previous, loading: false },
      };
    }
  }

  nextEpisodes(position: number): void {
    const child = this.state.reviewEpisodes[position];
    if (child?.page?.nextCursor)
      void this.loadEpisodes(position, child.page.nextCursor, child.index + 1);
  }

  previousEpisodes(position: number): void {
    const child = this.state.reviewEpisodes[position];
    if (child && child.index > 0)
      void this.loadEpisodes(position, child.cursors[child.index - 1] ?? null, child.index - 1);
  }

  private async loadFiles(
    itemPosition: number,
    actionPosition: number,
    cursor: string | null,
    index: number,
  ): Promise<void> {
    const binding = this.binding();
    if (!binding) return;
    const key = `${itemPosition}:${actionPosition}`;
    const previous = this.state.reviewFiles[key] ?? {
      page: null,
      cursors: [null],
      index: 0,
      loading: false,
    };
    this.state.reviewFiles = { ...this.state.reviewFiles, [key]: { ...previous, loading: true } };
    try {
      const page = await api<CleanupReviewPage<MediaFile>>(
        `/cleanup/batches/${binding.batch.id}/review/items/${itemPosition}/actions/${actionPosition}/files?${this.query(binding.revision, binding.generation, cursor)}`,
      );
      if (binding.sequence !== this.sequence || this.workspace.modal !== 'cleanupReview') return;
      const cursors = previous.cursors.slice(0, index + 1);
      if (page.nextCursor && cursors.length === index + 1) cursors.push(page.nextCursor);
      this.state.reviewFiles = {
        ...this.state.reviewFiles,
        [key]: { page, cursors, index, loading: false },
      };
    } catch (error) {
      if (binding.sequence === this.sequence) this.workspace.error = (error as Error).message;
      this.state.reviewFiles = {
        ...this.state.reviewFiles,
        [key]: { ...previous, loading: false },
      };
    }
  }

  toggleFiles(itemPosition: number, actionPosition: number): void {
    const key = `${itemPosition}:${actionPosition}`;
    if (this.state.reviewFiles[key]?.loading) return;
    if (this.state.reviewFiles[key]?.page) {
      const files = { ...this.state.reviewFiles };
      delete files[key];
      this.state.reviewFiles = files;
    } else void this.loadFiles(itemPosition, actionPosition, null, 0);
  }

  nextFiles(itemPosition: number, actionPosition: number): void {
    const child = this.state.reviewFiles[`${itemPosition}:${actionPosition}`];
    if (child?.page?.nextCursor)
      void this.loadFiles(itemPosition, actionPosition, child.page.nextCursor, child.index + 1);
  }

  previousFiles(itemPosition: number, actionPosition: number): void {
    const child = this.state.reviewFiles[`${itemPosition}:${actionPosition}`];
    if (child && child.index > 0)
      void this.loadFiles(
        itemPosition,
        actionPosition,
        child.cursors[child.index - 1] ?? null,
        child.index - 1,
      );
  }
}
