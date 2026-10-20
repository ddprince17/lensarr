import type { Person } from './person';
import type { LinkableAccount } from './linkable-account';
export interface PeopleState {
  people: Person[];
  formPerson: Person | null;
  mergeTarget: string;
  accountDirectory: LinkableAccount[];
  accountsLoading: boolean;
  accountsError: string;
}
