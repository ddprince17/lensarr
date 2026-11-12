import type { LibraryState } from '../models/library-state';
import type { WorkspaceHost } from '../models/workspace-host';
import { FeatureController } from './feature-controller';
import type { MediaController } from './media-controller';
import type { PreservationController } from './preservation-controller';
import type { TvBrowseController } from './tv-browse-controller';
import type { TvViewMode } from '../models/tv-view-mode';

export class LibraryController extends FeatureController<LibraryState> {
  private browser?: TvBrowseController;
  private module?: Promise<TvBrowseController>;
  private viewEpoch = 0;
  get tvBrowse() {
    return this.browser!;
  }
  // The shell's reporting-period reset stays independent of lazy route loading.
  readonly listing = { reset: () => this.browser?.reset() };
  private async ensureBrowser() {
    return (
      this.browser ??
      (this.module ??= import('./tv-browse-controller').then(
        ({ TvBrowseController }) =>
          (this.browser = new TvBrowseController(this.workspace, () => ({
            days: this.workspace.days,
            kind: this.state.kind,
          }))),
      ))
    );
  }
  constructor(
    workspace: WorkspaceHost,
    readonly media: MediaController,
    readonly preservation: PreservationController,
  ) {
    super(workspace, { search: '', kind: '', view: 'grouped' });
  }
  override hostDisconnected() {
    ++this.viewEpoch;
    this.browser?.cancel();
  }
  async load() {
    await this.loadLibrary();
  }
  async loadLibrary() {
    const browser = await this.ensureBrowser();
    browser.state.view = this.state.view;
    browser.state.search = this.state.search;
    await browser.load();
  }
  searchLibrary(search: string) {
    this.state.search = search;
    void this.ensureBrowser().then((browser) => {
      browser.state.view = this.state.view;
      browser.search(this.state.search);
    });
  }
  filterLibrary(key: 'kind' | 'sort', value: string) {
    if (key === 'sort') {
      this.browser?.sort(value);
      return;
    }
    ++this.viewEpoch;
    this.browser?.cancel();
    this.state.kind = value;
    if (value !== 'series') this.state.view = 'grouped';
    void this.loadLibrary();
  }
  async setView(view: TvViewMode) {
    const epoch = ++this.viewEpoch;
    const browser = await this.ensureBrowser();
    if (epoch !== this.viewEpoch) return;
    this.state.view = view;
    if (view !== 'grouped') this.state.kind = 'series';
    browser.state.search = this.state.search;
    await browser.view(view);
  }
}
