import type { MediaDiscoveryView } from '../models/media-discovery-view';
import { FeatureController } from './feature-controller';
import { PagedListing } from './paged-listing';
import type { WorkspaceHost } from '../models/workspace-host';
import type { TvBrowseContext } from '../models/tv-browse-context';
import type { TvBrowseState } from '../models/tv-browse-state';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { TvBrowsePage } from '../models/tv-browse-page';
import { ApiRequestError } from '../models/api-request-error';
import { browseTv } from '../services/tv-browse-api';

/** One bounded browse cursor; cleanup pages include prepared proofs before selection. */
export class TvBrowseController extends FeatureController<TvBrowseState> {
  readonly listing: PagedListing<MediaDiscoveryHit>;
  constructor(
    workspace: WorkspaceHost,
    private readonly context: () => TvBrowseContext,
    pageSize = 24,
    accepted?: (page: TvBrowsePage) => void,
  ) {
    super(workspace, {
      view: 'seasons',
      search: '',
      sort: 'title',
      revision: '',
      totalCount: 0,
      changed: false,
    });
    this.listing = new PagedListing<MediaDiscoveryHit>(
      workspace,
      async (query, signal) => {
        try {
          const policy = this.context().policy;
          const preparedPolicyKey = JSON.stringify(policy);
          const page = await browseTv(query, policy, signal);
          return { ...page, items: page.items.map((row) => ({ ...row, preparedPolicyKey })) };
        } catch (error) {
          if (!signal.aborted && error instanceof ApiRequestError && error.status === 409) {
            this.state.changed = true;
            throw new Error('The library changed. Reload this list.');
          }
          throw error;
        }
      },
      (page) => {
        const result = page as TvBrowsePage;
        this.state.revision = result.revision;
        this.state.totalCount = result.totalCount;
        this.state.changed = false;
        accepted?.(result);
      },
    );
    this.listing.state.pageSize = pageSize;
  }
  private query() {
    const context = this.context();
    const query = new URLSearchParams({
      view: this.state.view,
      search: this.state.search,
      sort: this.state.sort,
    });
    if (context.kind) query.set('kind', context.kind);
    if (context.titleKey) query.set('titleKey', context.titleKey);
    if (context.showBlocked !== undefined) query.set('showBlocked', String(context.showBlocked));
    if (context.season !== undefined)
      query.set('season', context.season === null ? 'unknown' : String(context.season));
    if (context.days && !context.policy) query.set('days', context.days);
    return query;
  }
  async load() {
    await this.listing.load(this.query());
  }
  search(term: string) {
    this.state.search = term;
    this.listing.queue(this.query());
  }
  sort(sort: string) {
    this.state.sort = sort;
    void this.load();
  }
  async view(view: MediaDiscoveryView) {
    if (view === this.state.view && this.listing.state.items.length) return;
    this.state.view = view;
    this.reset();
    await this.load();
  }
  reset() {
    this.listing.reset();
    this.state.revision = '';
    this.state.totalCount = 0;
    this.state.changed = false;
  }
  async reload() {
    this.reset();
    await this.load();
  }
  cancel() {
    this.listing.cancel();
  }
  override hostDisconnected() {
    this.cancel();
  }
}
