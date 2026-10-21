import type { PagedResult } from './paged-result';
import type { Person } from './person';

export interface PeoplePageResult extends PagedResult<Person> {
  totalPeople: number;
  platforms: string[];
}
