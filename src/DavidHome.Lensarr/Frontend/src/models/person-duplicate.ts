import type { DuplicatePersonProfile } from './duplicate-person-profile';

export interface PersonDuplicate {
  email: string;
  first: DuplicatePersonProfile;
  second: DuplicatePersonProfile;
}
