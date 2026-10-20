import type { LibraryState } from '../models/library-state';
import type { Media } from '../models/media';
import type { WorkspaceHost } from '../models/workspace-host';
import { api } from '../services/api-client';
import { FeatureController } from './feature-controller';
import type { MediaController } from './media-controller';
import type { PreservationController } from './preservation-controller';
export class LibraryController extends FeatureController<LibraryState> {
  constructor(
    workspace: WorkspaceHost,
    readonly media: MediaController,
    readonly preservation: PreservationController,
  ) {
    super(workspace, {
      library: [],
      search: '',
      kind: '',
      sort: 'popular',
      libraryPage: 1,
      libraryTotal: 0,
    });
  }
  searchTimer?: number;
  override hostDisconnected() {
    clearTimeout(this.searchTimer);
  }
  async load() {
    await this.loadLibrary();
  }
  public async loadLibrary() {
    const query = new URLSearchParams({
      search: this.state.search,
      kind: this.state.kind,
      sort: this.state.sort,
      page: String(this.state.libraryPage),
      pageSize: '25',
    });
    if (this.workspace.days) query.set('days', this.workspace.days);
    const result = await api<{ items: Media[]; total: number }>(`/library?${query}`);
    this.state.library = result.items;
    this.state.libraryTotal = result.total;
  }
}
