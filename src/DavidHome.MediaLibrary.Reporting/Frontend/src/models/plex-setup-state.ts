import type { PlexSetupChallenge } from './plex-setup-challenge';
import type { PlexServerChoice } from './plex-server-choice';

export interface PlexSetupState {
  challenge: PlexSetupChallenge | null;
  phase: 'idle' | 'waiting' | 'ready' | 'error';
  servers: PlexServerChoice[];
  busy: boolean;
  error: string;
}
