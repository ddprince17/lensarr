import type { CursorPage } from './cursor-page';
import type { TvBrowseRow } from './tv-browse-row';

/** Totals describe matching metadata, never eligibility. */
export interface TvBrowsePage extends CursorPage<TvBrowseRow> {
  totalCount: number;
  revision: string;
}
