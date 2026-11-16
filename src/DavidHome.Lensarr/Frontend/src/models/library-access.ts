import type { AccessLibrary } from './access-library';
import type { LibraryAccessSource } from './library-access-source';
export interface LibraryAccess {
  revision: string;
  mode: 'automatic' | 'manual';
  status: 'verified' | 'denied' | 'unknown';
  libraryIds: string[];
  legacyAllLibraries: boolean;
  reviewRequired: boolean;
  selectionEditable: boolean;
  selectedCount: number;
  libraries: AccessLibrary[];
  sources: LibraryAccessSource[];
}
