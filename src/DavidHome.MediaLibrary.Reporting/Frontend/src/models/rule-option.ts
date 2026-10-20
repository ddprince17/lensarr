import type { RuleField } from './rule-field';

export interface RuleOption {
  field: RuleField;
  value: string;
  category: string;
  label: string;
  search: string;
}
