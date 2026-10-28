import type { PersonDuplicate } from './person-duplicate';

export interface PeopleDuplicatesState {
  review: PersonDuplicate | null;
  keepId: string;
}
