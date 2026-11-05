export interface TvBrowseState {
  view: 'seasons' | 'episodes';
  search: string;
  sort: string;
  revision: string;
  totalCount: number;
  changed: boolean;
}
