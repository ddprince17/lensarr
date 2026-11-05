import type { Policy } from './policy';

export interface TvBrowseContext {
  titleKey?: string;
  season?: number | null;
  policy?: Policy;
  days?: string;
}
