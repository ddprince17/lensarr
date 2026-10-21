import type { LibraryState } from '../models/library-state';
import type { Media } from '../models/media';
import type { CursorPage } from '../models/cursor-page';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import { PagedListing } from './paged-listing';
import type { MediaController } from './media-controller';
import type { PreservationController } from './preservation-controller';

export class LibraryController extends FeatureController<LibraryState> {
  readonly listing: PagedListing<Media>;
  constructor(
    workspace: WorkspaceHost,
    readonly media: MediaController,
    readonly preservation: PreservationController,
  ) {
    super(workspace, { library: [], search: '', kind: '', sort: 'popular' });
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
    await this.listing.load(this.query());
  }
  searchLibrary(search: string) {
    this.state.search = search;
    this.listing.queue(this.query());
  }
  filterLibrary(key: 'kind' | 'sort', value: string) {
    this.state[key] = value;
    void this.loadLibrary();
  }
}
