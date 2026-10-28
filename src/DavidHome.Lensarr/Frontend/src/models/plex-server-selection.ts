import type { DiscoveredLibrary } from './discovered-library';

export interface PlexServerSelection {
  baseUrl: string;
  libraries: DiscoveredLibrary[];
}
