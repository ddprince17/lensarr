import type { Audit } from './audit';
import type { Connection } from './connection';
import type { DiscoveredLibrary } from './discovered-library';
import type { LocalAccount } from './local-account';
import type { Settings } from './settings';
export interface SettingsState {
  settings: Settings | null;
  smtpTestRecipient: string;
  smtpTesting: boolean;
  smtpTestError: string;
  smtpTestMessage: string;
  connections: Connection[];
  accounts: LocalAccount[];
  audit: Audit[];
  formConnection: Connection | null;
  probeLibraries: DiscoveredLibrary[];
  formAccount: LocalAccount | null;
  tab: string;
}
