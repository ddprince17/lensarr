import type { Person } from './person';
import type { LinkableAccount } from './linkable-account';
import type { PersonActivity } from './person-activity';
export interface PeopleState {
  people: Person[];
  results: Person[];
  platforms: string[];
  search: string;
  platform: string;
  activity: string;
  sort: string;
  directoryLoading: boolean;
  directoryError: string;
  activityPerson: Person | null;
  activityReport: PersonActivity | null;
  activityTab: string;
  activityDays: string;
  activityLoading: boolean;
  activityError: string;
  formPerson: Person | null;
  accountDirectory: LinkableAccount[];
  accountsLoading: boolean;
  accountsError: string;
}
