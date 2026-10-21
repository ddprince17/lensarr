import type { PagedResult } from './paged-result';
import type { Person } from './person';
import type { PersonActivitySource } from './person-activity-source';
import type { PersonWatchActivity } from './person-watch-activity';

export interface PersonActivity {
  person: Person;
  activity: PagedResult<PersonWatchActivity>;
  sources: PersonActivitySource[];
  requestCounts: Record<string, number>;
}
