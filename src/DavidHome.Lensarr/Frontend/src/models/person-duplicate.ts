import type { DuplicatePersonProfile } from './duplicate-person-profile';
import type { PersonUsernameMatch } from './person-username-match';

export interface PersonDuplicate {
  email: string | null;
  username: PersonUsernameMatch | null;
  first: DuplicatePersonProfile;
  second: DuplicatePersonProfile;
}
