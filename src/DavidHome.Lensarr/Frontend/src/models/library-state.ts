import type { Media } from './media';
import type { TvViewMode } from './tv-view-mode';
export interface LibraryState {
  library: Media[];
  search: string;
  kind: string;
  sort: string;
  view: TvViewMode;
}
