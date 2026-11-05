import type { LibraryState } from '../models/library-state';
import type { Media } from '../models/media';
import type { CursorPage } from '../models/cursor-page';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import { PagedListing } from './paged-listing';
import type { MediaController } from './media-controller';
import type { PreservationController } from './preservation-controller';
import type { TvBrowseController } from './tv-browse-controller';
import type { TvViewMode } from '../models/tv-view-mode';

export class LibraryController extends FeatureController<LibraryState> {
  readonly listing: PagedListing<Media>;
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
        (this.tvBrowseController = new TvBrowseController(this.workspace, () => ({
          days: this.workspace.days,
        }))),
    ));
  }
  constructor(
    workspace: WorkspaceHost,
    readonly media: MediaController,
    readonly preservation: PreservationController,
  ) {
    super(workspace, { library: [], search: '', kind: '', sort: 'popular', view: 'grouped' });
    this.listing = new PagedListing(
      workspace,
      (query, signal) => api<CursorPage<Media>>(`/library?${query}`, 'GET', undefined, signal),
      (page) => {
        this.state.library = page.items;
      },
    );
  }
  override hostDisconnected() {
    this.listing.cancel();
    this.tvBrowseController?.cancel();
  }
  async load() {
    await this.loadLibrary();
  }
  private query() {
    const query = new URLSearchParams({
      search: this.state.search,
      kind: this.state.kind,
      sort: this.state.sort,
    });
    if (this.workspace.days) query.set('days', this.workspace.days);
    return query;
  }
  async loadLibrary() {
    if (this.state.view !== 'grouped') {
      await (await this.ensureTvBrowse()).load();
      return;
    }
    await this.listing.load(this.query());
  }
  searchLibrary(search: string) {
    this.state.search = search;
    if (this.state.view !== 'grouped') {
      this.tvBrowse.search(search);
      return;
    }
    this.listing.queue(this.query());
  }
  filterLibrary(key: 'kind' | 'sort', value: string) {
    if (key === 'kind') ++this.viewEpoch;
    if (key === 'sort' && this.state.view !== 'grouped') {
      this.tvBrowse.sort(value);
      return;
    }
    if (key === 'kind' && value !== 'series') {
      this.tvBrowseController?.cancel();
      this.state.view = 'grouped';
    }
    this.state[key] = value;
    void this.loadLibrary();
  }

  async setView(view: TvViewMode) {
    const epoch = ++this.viewEpoch;
    if (view === this.state.view) return;
    if (view !== 'grouped') await this.ensureTvBrowse();
    if (epoch !== this.viewEpoch) return;
    this.listing.cancel();
    this.tvBrowseController?.cancel();
    this.state.view = view;
    if (view === 'grouped') {
      this.listing.reset();
      await this.loadLibrary();
    } else {
      this.state.kind = 'series';
      this.tvBrowse.state.search = this.state.search;
      this.tvBrowseController?.reset();
      await this.tvBrowse.view(view);
    }
  }
}
