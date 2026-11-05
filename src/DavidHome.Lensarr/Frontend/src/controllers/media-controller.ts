import type { Media } from '../models/media';
import type { TvBrowseRow } from '../models/tv-browse-row';
import type { MediaState } from '../models/media-state';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Watcher } from '../models/watcher';
import type { CursorPage } from '../models/cursor-page';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import { PagedListing } from './paged-listing';
import type { PreservationController } from './preservation-controller';

export class MediaController extends FeatureController<MediaState> {
  readonly listing: PagedListing<Watcher>;
  private epoch = 0;
  constructor(
    workspace: WorkspaceHost,
    readonly preservation: PreservationController,
  ) {
    super(workspace, {
      detailMedia: null,
      detailScope: null,
      watchers: [],
      watchersLoading: false,
      watchersError: '',
    });
    this.listing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Watcher>>(
          `/library/${encodeURIComponent(this.state.detailMedia!.key)}/watchers?${query}`,
          'GET',
          undefined,
          signal,
        ),
      (page) => {
        this.state.watchers = page.items;
      },
    );
  }
  override hostDisconnected(): void {
    this.cancelWatchers();
  }
  async showMedia(media: Media, scope?: TvBrowseRow): Promise<void> {
    this.cancelWatchers();
    this.listing.reset();
    const epoch = this.epoch;
    this.state.detailMedia = media;
    this.state.detailScope = scope ?? null;
    this.state.watchers = [];
    this.state.watchersError = '';
    this.state.watchersLoading = this.workspace.admin;
    if (media.kind === 'series') await import('../components/tv-hierarchy');
    if (epoch !== this.epoch) return;
    await this.workspace.openModal('media');
    if (epoch === this.epoch && this.workspace.admin && this.workspace.modal === 'media')
      await this.retryWatchers();
  }
  cancelWatchers(): void {
    ++this.epoch;
    this.listing.cancel();
    this.state.watchersLoading = false;
  }
  async retryWatchers(): Promise<void> {
    if (!this.state.detailMedia || !this.workspace.admin || this.workspace.modal !== 'media')
      return;
    const epoch = this.epoch;
    const query = new URLSearchParams();
    if (this.workspace.days) query.set('days', this.workspace.days);
    this.state.watchersLoading = true;
    await this.listing.load(query);
    if (epoch === this.epoch) {
      this.state.watchersLoading = false;
      this.state.watchersError = this.listing.state.error;
    }
  }
}
