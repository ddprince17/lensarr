import type { Media } from './media';
export interface LibraryState {
  library: Media[];
  search: string;
  kind: string;
  sort: string;
  libraryPage: number;
  libraryTotal: number;
}
