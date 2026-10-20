export interface ExternalAccount {
  id: string;
  connectionId: string;
  externalId: string;
  name: string;
  email: string | null;
  identityResolved: boolean;
  isManaged: boolean;
  provider: string;
  joinedAt: string | null;
  expiresAt: string | null;
  membershipStatus: string | null;
}
