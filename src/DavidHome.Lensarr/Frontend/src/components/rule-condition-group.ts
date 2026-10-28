import { html, nothing, type PropertyValues } from 'lit';
import { live } from 'lit/directives/live.js';
import { ControllerView } from './controller-view';
import type { PreservationController } from '../controllers/preservation-controller';
import type { RuleCondition } from '../models/rule-condition';
import type { RuleOption } from '../models/rule-option';
import {
  conditionGroup,
  conditionLabel,
  ruleExpression,
  ruleNodeCount,
  ruleDepth,
} from '../utils/rule-expression';
import { ruleOptions } from '../utils/rule-options';
import { icon } from '../templates/icon';

/** Each outlined group is evaluated as a parenthesized unit. */
export class RuleConditionGroup extends ControllerView<PreservationController> {
  static properties = {
    ...ControllerView.properties,
    node: { attribute: false },
    path: { attribute: false },
    selected: { state: true },
  };
  node: RuleCondition = conditionGroup('all');
  path: number[] = [];
  private selected: number[] = [];

  protected override willUpdate(changed: PropertyValues): void {
    if (changed.has('node')) this.selected = [];
  }

  render() {
    const { vocabulary, rule } = this.controller.state;
    const root = ruleExpression(rule);
    const count = ruleNodeCount(root);
    const limit = count >= 100;
    const options = ruleOptions(vocabulary).filter(
      (option) =>
        !this.node.conditions.some(
          (child) => child.field === option.field && child.value === option.value,
        ),
    );
    const canGroup =
      this.selected.length > 1 &&
      !limit &&
      this.selected.every(
        (index) => this.path.length + 2 + ruleDepth(this.node.conditions[index]!) <= 6,
      );
    const canAddGroup = this.path.length < 4 && count < 99;
    return html`<section
      class="rule-group"
      aria-label=${this.path.length ? 'Nested condition group' : 'Preservation conditions'}
    >
      <div class="rule-group-header">
        ${
          this.node.conditions.length > 1
            ? html`<label class="rule-operator"
                >Combine these conditions
                <select
                  aria-label="Group operator"
                  .value=${this.node.match ?? 'all'}
                  @change=${(event: Event) => this.controller.changeCondition(this.path, (node) => ({ ...node, match: (event.target as HTMLSelectElement).value as 'all' | 'any' }))}
                >
                  <option value="all">AND · All must match</option>
                  <option value="any">OR · Any can match</option>
                </select></label
              >`
            : html`<span class="field-help"
                >${this.node.conditions.length ? 'Add another condition to choose AND or OR.' : 'Add a condition to start this group.'}</span
              >`
        }
        ${
          this.path.length
            ? html`<div class="rule-group-actions">
                <button
                  type="button"
                  class="button small"
                  @click=${() => this.controller.ungroupConditions(this.path)}
                  title="Move these conditions into the parent group"
                >
                  Ungroup
                </button>
                <button
                  type="button"
                  class="icon-button"
                  aria-label="Remove group and its conditions"
                  @click=${() => this.controller.removeCondition(this.path)}
                >
                  ${icon('close')}
                </button>
              </div>`
            : nothing
        }
      </div>
      <ol class="rule-condition-list">
        ${this.node.conditions.map(
          (child, index) =>
            html`<li class="rule-condition-row">
              ${
                this.node.conditions.length > 1
                  ? html`<input
                      type="checkbox"
                      aria-label=${`Select ${child.field ? conditionLabel(child, vocabulary) : 'group ' + (index + 1)} for grouping`}
                      .checked=${live(this.selected.includes(index))}
                      @change=${(event: Event) => {
                        this.selected = (event.target as HTMLInputElement).checked
                          ? [...this.selected, index]
                          : this.selected.filter((value) => value !== index);
                      }}
                    />`
                  : nothing
              }
              ${
                child.field
                  ? html`<div class="rule-condition-value">
                      <span>${conditionLabel(child, vocabulary)}</span
                      ><button
                        type="button"
                        class="icon-button"
                        aria-label=${`Remove ${conditionLabel(child, vocabulary)}`}
                        @click=${() => this.controller.removeCondition([...this.path, index])}
                      >
                        ${icon('close')}
                      </button>
                    </div>`
                  : html`<rule-condition-group
                      .controller=${this.controller}
                      .node=${child}
                      .path=${[...this.path, index]}
                      .revision=${this.revision}
                    ></rule-condition-group>`
              }
            </li>`,
        )}
      </ol>
      ${
        this.node.conditions.length > 1
          ? html`<div class="rule-group-selection">
              <span class="field-help">Select conditions to group together.</span>
              <button
                type="button"
                class="button small"
                ?disabled=${!canGroup}
                @click=${() => this.controller.groupConditions(this.path, this.selected, 'any')}
              >
                Group with OR
              </button>
              <button
                type="button"
                class="button small"
                ?disabled=${!canGroup}
                @click=${() => this.controller.groupConditions(this.path, this.selected, 'all')}
              >
                Group with AND
              </button>
            </div>`
          : nothing
      }
      <rule-condition-picker
        .options=${options}
        .disabled=${limit || this.workspace.busy}
        @condition-add=${(event: CustomEvent<RuleOption>) => {
          event.stopPropagation();
          this.controller.addCondition(this.path, event.detail);
        }}
      ></rule-condition-picker>
      <div class="rule-group-footer">
        <button
          type="button"
          class="button small"
          ?disabled=${!canAddGroup || this.workspace.busy}
          @click=${() => this.controller.addConditionGroup(this.path)}
        >
          ${icon('plus')}Add group
        </button>
        ${this.path.length ? html`<span class="field-help">This group is evaluated together, like parentheses.</span>` : html`<span class="field-help">${count} of 100 conditions and groups · Up to 6 levels</span>`}
      </div>
    </section>`;
  }
}
customElements.define('rule-condition-group', RuleConditionGroup);
