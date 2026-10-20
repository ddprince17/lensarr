import type { ExternalAccount } from './external-account';

export interface LinkableAccount extends ExternalAccount {
  connectionName: string;
  personId: string;
  personName: string | null;
}
