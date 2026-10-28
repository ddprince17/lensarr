import type { Rule } from '../models/rule';
import { emptyRule } from '../models/rule';
import type { RuleCondition } from '../models/rule-condition';
import type { RuleField } from '../models/rule-field';
import type { Vocabulary } from '../models/vocabulary';

export const condition = (field: RuleField, value: string): RuleCondition => ({
  field,
  value,
  match: null,
  conditions: [],
});
export const conditionGroup = (
  match: 'all' | 'any',
  conditions: RuleCondition[] = [],
): RuleCondition => ({ field: null, value: null, match, conditions });
export const ruleNodeCount = (node: RuleCondition): number =>
  1 + node.conditions.reduce((total, child) => total + ruleNodeCount(child), 0);
export const ruleDepth = (node: RuleCondition): number =>
  1 + Math.max(0, ...node.conditions.map(ruleDepth));
export const completeExpression = (node: RuleCondition): boolean =>
  node.field !== null
    ? !!node.value
    : node.conditions.length > 0 && node.conditions.every(completeExpression);

/** Retains OR inside each old metadata selection and the old media-type restriction. */
export function ruleExpression(rule: Rule): RuleCondition {
  if (rule.expression)
    return rule.expression.field === null
      ? rule.expression
      : conditionGroup('all', [rule.expression]);
  const groups: RuleCondition[] = [];
  const add = (field: RuleField, values: string[]) => {
    if (values.length)
      groups.push(
        values.length === 1
          ? condition(field, values[0]!)
          : conditionGroup(
              'any',
              values.map((value) => condition(field, value)),
            ),
      );
  };
  add('genre', rule.genres);
  add('tag', rule.tags);
  add('collection', rule.collections);
  add('rating', rule.ratings);
  add('library', rule.libraryIds);
  const metadata = conditionGroup(rule.match === 'all' ? 'all' : 'any', groups);
  const kinds = rule.kinds.map((kind) => condition('kind', kind));
  if (!kinds.length) return metadata;
  if (!groups.length) return conditionGroup('any', kinds);
  return conditionGroup('all', [
    metadata,
    kinds.length === 1 ? kinds[0]! : conditionGroup('any', kinds),
  ]);
}

export const editableRule = (rule: Rule): Rule => ({
  ...emptyRule(),
  expression: structuredClone(ruleExpression(rule)),
});

export function updateCondition(
  root: RuleCondition,
  path: number[],
  change: (node: RuleCondition) => RuleCondition,
): RuleCondition {
  if (!path.length) return change(root);
  const [index, ...rest] = path;
  if (index === undefined || !root.conditions[index])
    throw new RangeError('The selected condition no longer exists.');
  return {
    ...root,
    conditions: root.conditions.map((child, position) =>
      position === index ? updateCondition(child, rest, change) : child,
    ),
  };
}

export const fieldLabel = (field: RuleField): string =>
  ({
    genre: 'Genre',
    tag: 'Tag',
    collection: 'Collection',
    rating: 'Rating',
    library: 'Library',
    kind: 'Media type',
  })[field];
export function conditionLabel(node: RuleCondition, vocabulary: Vocabulary): string {
  if (!node.field) return 'Condition group';
  const value =
    node.field === 'library'
      ? (vocabulary.libraryNames?.[node.value ?? ''] ?? node.value)
      : node.field === 'kind'
        ? node.value === 'movie'
          ? 'Movie'
          : 'TV series'
        : node.value;
  return `${fieldLabel(node.field)}: ${value ?? ''}`;
}

export function expressionText(
  node: RuleCondition,
  vocabulary: Vocabulary,
  nested = false,
): string {
  if (node.field) return conditionLabel(node, vocabulary);
  if (!node.conditions.length) return 'No conditions yet';
  const text = node.conditions
    .map((child) => expressionText(child, vocabulary, true))
    .join(node.match === 'all' ? ' AND ' : ' OR ');
  return nested && node.conditions.length > 1 ? `(${text})` : text;
}
