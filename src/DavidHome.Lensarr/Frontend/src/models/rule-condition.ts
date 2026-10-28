import type { RuleField } from './rule-field';

export interface RuleCondition {
  field: RuleField | null;
  value: string | null;
  match: 'all' | 'any' | null;
  conditions: RuleCondition[];
}
