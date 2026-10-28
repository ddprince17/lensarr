import type { CursorPage } from './cursor-page';
import type { Person } from './person';

export interface PeoplePageResult extends CursorPage<Person> {
  platforms: string[];
}
