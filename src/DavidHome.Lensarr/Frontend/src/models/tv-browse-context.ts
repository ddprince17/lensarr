import type { Policy } from './policy';

export interface TvBrowseContext {
  titleKey?: string;
  kind?: string;
  season?: number | null;
  policy?: Policy;
  showBlocked?: boolean;
  days?: string;
}
