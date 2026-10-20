import type { Media } from '../models/media';
import type { MediaState } from '../models/media-state';
import type { WorkspaceHost } from '../models/workspace-host';
import type { Watcher } from '../models/watcher';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import type { PreservationController } from './preservation-controller';
export class MediaController extends FeatureController<MediaState> {
  private request?: AbortController;
  private epoch = 0;
  constructor(
    workspace: WorkspaceHost,
    readonly preservation: PreservationController,
  ) {
    super(workspace, {
      detailMedia: null,
      watchers: [],
      watchersLoading: false,
      watchersError: '',
    });
  }
  override hostDisconnected(): void {
    this.cancelWatchers();
  }

  public async showMedia(m: Media): Promise<void> {
    this.cancelWatchers();
    const epoch = this.epoch;
    this.state.detailMedia = m;
    this.state.watchers = [];
    this.state.watchersError = '';
    this.state.watchersLoading = this.workspace.admin;
    await this.workspace.openModal('media');
    if (epoch === this.epoch && this.workspace.admin && this.workspace.modal === 'media') {
      await this.loadWatchers(m);
    }
  }

  async retryWatchers(): Promise<void> {
    const media = this.state.detailMedia;
    if (media && this.workspace.admin && this.workspace.modal === 'media')
      await this.loadWatchers(media);
  }

  cancelWatchers(): void {
    ++this.epoch;
    this.request?.abort();
    this.request = undefined;
    this.state.watchersLoading = false;
  }

  private async loadWatchers(media: Media): Promise<void> {
    this.cancelWatchers();
    const epoch = this.epoch;
    const request = new AbortController();
    this.request = request;
    this.state.watchers = [];
    this.state.watchersError = '';
    this.state.watchersLoading = true;
    try {
      const watchers = await api<Watcher[]>(
        `/library/${encodeURIComponent(media.key)}/watchers${this.workspace.period}`,
        'GET',
        undefined,
        request.signal,
      );
      if (epoch === this.epoch && this.workspace.modal === 'media') this.state.watchers = watchers;
    } catch (error) {
      if (!request.signal.aborted && epoch === this.epoch && this.workspace.modal === 'media') {
        this.state.watchersError = (error as Error).message;
      }
    } finally {
      if (epoch === this.epoch) {
        this.state.watchersLoading = false;
        this.request = undefined;
      }
    }
  }
}
