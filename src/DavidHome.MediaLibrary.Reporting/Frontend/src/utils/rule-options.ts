import type { RuleField } from '../models/rule-field';
import type { RuleOption } from '../models/rule-option';
import type { Vocabulary } from '../models/vocabulary';
import { fieldLabel } from './rule-expression';

/** Searches category and value prefixes together, for example "Genre Ani". */
export function searchRuleOptions(options: RuleOption[], query: string): RuleOption[] {
  const terms = query.trim().toLocaleLowerCase().split(/\s+/).filter(Boolean);
  return options.filter((option) =>
    terms.every((term) => option.search.split(/\s+/).some((word) => word.startsWith(term))),
  );
}

export function ruleOptions(vocabulary: Vocabulary): RuleOption[] {
  const options: RuleOption[] = [];
  const add = (field: RuleField, values: string[], aliases: string) => {
    for (const value of values) {
      const label =
        field === 'library'
          ? (vocabulary.libraryNames?.[value] ?? value)
          : field === 'kind'
            ? value === 'movie'
              ? 'Movie'
              : 'TV series'
            : value;
      const category = fieldLabel(field);
      options.push({
        field,
        value,
        category,
        label,
        search: `${category} ${aliases} ${label}`.toLocaleLowerCase(),
      });
    }
  };
  add('genre', vocabulary.genres, 'genres');
  add('tag', vocabulary.tags, 'tags label labels');
  add('collection', vocabulary.collections, 'collections');
  add('rating', vocabulary.ratings, 'ratings certification');
  add('library', vocabulary.libraryIds, 'libraries');
  add('kind', ['movie', 'series'], 'type kind kinds');
  return options;
}
