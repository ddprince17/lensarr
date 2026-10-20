import type { RuleCondition } from './rule-condition';

export interface Rule {
  expression?: RuleCondition | null;
  match: string;
  genres: string[];
  tags: string[];
  collections: string[];
  ratings: string[];
  libraryIds: string[];
  kinds: string[];
}

export const emptyRule = (): Rule => ({
  match: 'all',
  genres: [],
  tags: [],
  collections: [],
  ratings: [],
  libraryIds: [],
  kinds: [],
});
