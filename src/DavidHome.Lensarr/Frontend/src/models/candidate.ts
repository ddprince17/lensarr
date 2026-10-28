import type { Media } from './media';
export interface Candidate {
  item: Media;
  eligible: boolean;
  reasons: string[];
  warnings: string[];
}
