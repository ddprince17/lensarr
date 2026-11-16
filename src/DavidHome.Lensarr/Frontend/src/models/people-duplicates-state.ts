import type { PersonDuplicate } from './person-duplicate';

export interface PeopleDuplicatesState {
  open: boolean;
  checked: boolean;
  review: PersonDuplicate | null;
  keepId: string;
}
