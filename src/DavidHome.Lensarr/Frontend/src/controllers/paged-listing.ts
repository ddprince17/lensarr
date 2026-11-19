import type { CursorPage } from '../models/cursor-page';
import type { ListingState } from '../models/listing-state';
import type { ReactiveControllerHost } from 'lit';
import { FeatureController } from './feature-controller';

/** Shared navigation, cancellation, filter resets and retry behavior for every listing. */
export class PagedListing<T> extends FeatureController<ListingState<T>, ReactiveControllerHost> {
  private request?: AbortController;
  private epoch = 0;
  private timer?: ReturnType<typeof setTimeout>;
  private filters = '';
  private parameters = new URLSearchParams();
  private cursors: (string | null)[] = [null];
  private retryPage?: number;
  private nextCursor: string | null = null;

  constructor(
    workspace: ReactiveControllerHost,
    private readonly fetchPage: (
      query: URLSearchParams,
      signal: AbortSignal,
    ) => Promise<CursorPage<T>>,
    private readonly received: (page: CursorPage<T>) => void = () => {},
  ) {
    super(workspace, {
      items: [],
      page: 1,
      pageSize: 24,
      hasMore: false,
      loading: false,
      error: '',
    });
  }

  override hostDisconnected(): void {
    this.cancel();
  }

  cancel(): void {
    clearTimeout(this.timer);
    ++this.epoch;
    this.request?.abort();
    this.state.loading = false;
  }

  reset(): void {
    this.cancel();
    this.cursors = [null];
    this.retryPage = undefined;
    this.nextCursor = null;
    this.state.items = [];
    this.state.page = 1;
    this.state.hasMore = false;
    this.filters = '';
  }

  queue(parameters: URLSearchParams): void {
    this.cancel();
    this.parameters = new URLSearchParams(parameters);
    if (parameters.toString() !== this.filters) {
      this.state.items = [];
      this.state.hasMore = false;
    }
    this.state.loading = true;
    this.timer = setTimeout(() => void this.load(parameters), 250);
  }

  get searchTerm(): string {
    return this.parameters.get('search') ?? '';
  }
  search(term: string): void {
    const parameters = new URLSearchParams(this.parameters);
    parameters.set('search', term);
    this.queue(parameters);
  }

  async load(parameters = this.parameters, targetPage?: number): Promise<void> {
    this.cancel();
    const fingerprint = parameters.toString();
    if (fingerprint !== this.filters) {
      this.cursors = [null];
      this.retryPage = undefined;
      this.nextCursor = null;
      this.state.items = [];
      this.state.hasMore = false;
      this.state.page = 1;
      this.filters = fingerprint;
    }
    this.parameters = new URLSearchParams(parameters);
    const page = targetPage ?? this.retryPage ?? this.state.page;
    const query = new URLSearchParams(parameters);
    query.set('pageSize', String(this.state.pageSize));
    const cursor = this.cursors[page - 1];
    if (cursor) query.set('cursor', cursor);
    const request = (this.request = new AbortController());
    const epoch = this.epoch;
    this.state.loading = true;
    this.state.error = '';
    try {
      const result = await this.fetchPage(query, request.signal);
      if (epoch !== this.epoch || request.signal.aborted) return;
      this.retryPage = undefined;
      this.state.items = result.items;
      this.state.hasMore = result.hasMore;
      this.nextCursor = result.nextCursor;
      this.state.page = page;
      this.received(result);
    } catch (error) {
      if (epoch === this.epoch && !request.signal.aborted) {
        this.retryPage = page;
        this.state.error =
          error instanceof Error ? error.message : 'This page could not be loaded.';
      }
    } finally {
      if (epoch === this.epoch) this.state.loading = false;
    }
  }

  async navigate(delta: number): Promise<void> {
    if (
      this.state.loading ||
      (delta > 0 && !this.nextCursor) ||
      (delta < 0 && this.state.page <= 1)
    )
      return;
    if (delta > 0) this.cursors[this.state.page] = this.nextCursor;
    await this.load(this.parameters, this.state.page + (delta > 0 ? 1 : -1));
  }

  async resize(size: number): Promise<void> {
    if (![12, 24, 48, 96].includes(size)) return;
    this.state.pageSize = size;
    this.reset();
    await this.load();
  }
}
