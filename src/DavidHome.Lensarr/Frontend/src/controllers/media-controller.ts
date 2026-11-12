import type { Media } from '../models/media';
import type { MediaDiscoveryHit } from '../models/media-discovery-hit';
import type { MediaPathContext } from '../models/media-path-context';
import type { MediaState } from '../models/media-state';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Watcher } from '../models/watcher';
import type { CursorPage } from '../models/cursor-page';
import { api } from '../services/api-client';
import { readMediaOverview, mediaScopeRoute } from '../services/media-overview-api';
import { FeatureController } from './feature-controller';
import { PagedListing } from './paged-listing';
import type { PreservationController } from './preservation-controller';

/** One overview identity; no child can receive parent metrics or parent mutation actions. */
export class MediaController extends FeatureController<MediaState> {
  readonly listing: PagedListing<Watcher>;
  private epoch = 0;
  private overviewRequest?: AbortController;
  constructor(
    workspace: WorkspaceHost,
    readonly preservation: PreservationController,
  ) {
    super(workspace, {
      detailMedia: null,
      detailScope: null,
      detailRoot: null,
      detailArtwork: null,
      detailDays: '',
      overview: null,
      overviewLoading: false,
      overviewError: '',
      watchers: [],
      watchersLoading: false,
      watchersError: '',
    });
    this.listing = new PagedListing(
      workspace,
      (query, signal) =>
        api<CursorPage<Watcher>>(
          `${mediaScopeRoute(this.state.detailScope!)}/viewers?${query}`,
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

  async showMedia(media: Media, hit?: MediaDiscoveryHit): Promise<void> {
    const scope: MediaPathContext = hit
      ? {
          key: hit.key,
          rootKey: hit.rootKey,
          kind: hit.kind,
          title: hit.displayTitle,
          seasonNumber: hit.seasonNumber,
          episodeNumber: hit.episodeNumber,
        }
      : {
          key: media.key,
          rootKey: media.parentTitleKey ?? media.key,
          kind:
            media.scopeKind === 'season' || media.scopeKind === 'episode'
              ? media.scopeKind
              : media.kind,
          title: media.title,
          seasonNumber: media.seasonNumber ?? null,
          episodeNumber: media.episodeNumber ?? null,
        };
    this.state.detailRoot = {
      key: scope.rootKey,
      title: hit?.root.title ?? media.title,
      kind: hit?.root.kind ?? media.kind,
    };
    this.state.detailArtwork = hit?.artwork ?? null;
    await this.openScope(scope);
  }

  async showScope(scope: MediaPathContext): Promise<void> {
    const root = this.state.detailRoot;
    this.state.detailArtwork = null;
    await this.openScope({
      ...scope,
      title: scope.kind === 'season' && root ? `${root.title} — ${scope.title}` : scope.title,
    });
  }

  private async openScope(scope: MediaPathContext): Promise<void> {
    this.cancelWatchers();
    this.listing.reset();
    this.state.detailScope = scope;
    this.state.detailMedia = { title: scope.title };
    this.state.detailDays = this.workspace.days;
    this.state.overview = null;
    this.state.overviewError = '';
    this.state.watchers = [];
    this.state.watchersError = '';
    const epoch = this.epoch;
    if (this.workspace.modal !== 'media') await this.workspace.openModal('media');
    if (epoch === this.epoch && this.workspace.modal === 'media') await this.retryOverview();
  }

  async retryOverview(): Promise<void> {
    const scope = this.state.detailScope;
    if (!scope || this.workspace.modal !== 'media') return;
    this.overviewRequest?.abort();
    const request = (this.overviewRequest = new AbortController()),
      epoch = this.epoch;
    this.state.overviewLoading = true;
    this.state.overviewError = '';
    this.state.overview = null;
    try {
      const overview = await readMediaOverview(scope, this.state.detailDays, request.signal);
      if (request.signal.aborted || epoch !== this.epoch) return;
      if (
        overview.scope.key !== scope.key ||
        overview.scope.rootKey !== scope.rootKey ||
        overview.scope.kind !== scope.kind ||
        overview.item.key !== scope.key
      ) {
        throw new Error('This overview no longer matches the selected item. Reload its details.');
      }
      this.state.overview = overview;
      this.state.detailArtwork = overview.artwork;
    } catch (error) {
      if (!request.signal.aborted && epoch === this.epoch)
        this.state.overviewError =
          error instanceof Error ? error.message : 'This overview could not be loaded.';
    } finally {
      if (this.overviewRequest === request) {
        this.overviewRequest = undefined;
        this.state.overviewLoading = false;
      }
    }
  }

  cancelWatchers(): void {
    ++this.epoch;
    this.overviewRequest?.abort();
    this.overviewRequest = undefined;
    this.listing.cancel();
    this.state.watchersLoading = false;
  }

  async retryWatchers(): Promise<void> {
    if (
      !this.state.overview?.capabilities.viewers ||
      !this.workspace.admin ||
      this.workspace.modal !== 'media'
    )
      return;
    const epoch = this.epoch,
      query = new URLSearchParams();
    if (this.state.detailDays) query.set('days', this.state.detailDays);
    this.state.watchersLoading = true;
    await this.listing.load(query);
    if (epoch === this.epoch) {
      this.state.watchersLoading = false;
      this.state.watchersError = this.listing.state.error;
    }
  }
}
