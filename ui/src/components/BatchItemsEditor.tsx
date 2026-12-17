import type { Dispatch, SetStateAction } from 'react';
import type { WorkflowDetail } from '../api/client';
import { BusyButton } from './Feedback';
import { WorkflowInputEditor } from './WorkflowInputEditor';
import {
  createInputDraft,
  findInputModel,
  type InputDraft,
  type WorkflowInput,
} from '../lib/workflowInputs';
import {
  MAX_BATCH_ITEMS,
  createItemDraft,
  errorsForInput,
  errorsWithoutInput,
  toFormDraft,
  toJsonDraft,
  type BatchItemDraft,
} from '../lib/batchCreate';

interface BatchItemsEditorProps {
  workflow: WorkflowDetail;
  items: BatchItemDraft[];
  activeKey: number | null;
  busy: boolean;
  createKey: () => number;
  onItemsChange: Dispatch<SetStateAction<BatchItemDraft[]>>;
  onActiveKeyChange: Dispatch<SetStateAction<number | null>>;
}

export function BatchItemsEditor({
  workflow,
  items,
  activeKey,
  busy,
  createKey,
  onItemsChange,
  onActiveKeyChange,
}: BatchItemsEditorProps) {
  const activeItem =
    items.find((item) => item.key === activeKey) ?? items[0] ?? null;
  const activeIndex = activeItem
    ? items.findIndex((item) => item.key === activeItem.key)
    : -1;

  const updateItem = (
    itemKey: number,
    updater: (item: BatchItemDraft) => BatchItemDraft,
  ) => {
    onItemsChange((current) =>
      current.map((item) => (item.key === itemKey ? updater(item) : item)),
    );
  };

  const updateDraft = (inputName: string, draft: InputDraft) => {
    if (!activeItem) {
      return;
    }
    updateItem(activeItem.key, (item) => ({
      ...item,
      drafts: { ...item.drafts, [inputName]: draft },
      errors: errorsWithoutInput(item.errors, inputName),
    }));
  };

  const clearInputErrors = (inputName: string) => {
    if (!activeItem) {
      return;
    }
    updateItem(activeItem.key, (item) => ({
      ...item,
      errors: errorsWithoutInput(item.errors, inputName),
    }));
  };

  const switchToJson = (input: WorkflowInput) => {
    if (!activeItem) {
      return;
    }
    const next = toJsonDraft(workflow, input, activeItem.drafts[input.name]);
    if (next) {
      updateDraft(input.name, next);
    }
  };

  const switchToForm = (input: WorkflowInput) => {
    if (!activeItem) {
      return;
    }
    const { draft, error } = toFormDraft(
      workflow,
      input,
      activeItem.drafts[input.name],
    );
    if (error) {
      updateItem(activeItem.key, (item) => ({
        ...item,
        errors: { ...item.errors, [input.name]: error },
      }));
      return;
    }
    if (draft) {
      updateDraft(input.name, draft);
    }
  };

  const addItem = () => {
    if (items.length >= MAX_BATCH_ITEMS) {
      return;
    }
    const item = createItemDraft(workflow, createKey());
    onItemsChange((current) => [...current, item]);
    onActiveKeyChange(item.key);
  };

  const removeActiveItem = () => {
    if (!activeItem || items.length <= 1) {
      return;
    }
    const next = items.filter((item) => item.key !== activeItem.key);
    const nextIndex = Math.min(Math.max(activeIndex, 0), next.length - 1);
    onItemsChange(next);
    onActiveKeyChange(next[nextIndex]?.key ?? null);
  };

  return (
    <div
      className="batch-items"
      role="group"
      aria-labelledby="batch-items-heading"
    >
      <h3 id="batch-items-heading">Batch items</h3>
      <p className="muted small">
        Add one item per child run. The batch holds at most{' '}
        {MAX_BATCH_ITEMS} items.
      </p>
      <div className="actions" role="group" aria-label="Batch item controls">
        {items.map((item, index) => (
          <button
            key={item.key}
            type="button"
            aria-pressed={item.key === activeItem?.key}
            disabled={busy}
            onClick={() => onActiveKeyChange(item.key)}
          >
            Item {index + 1}
          </button>
        ))}
        <BusyButton
          disabled={busy || items.length >= MAX_BATCH_ITEMS}
          onClick={addItem}
        >
          Add item
        </BusyButton>
        <BusyButton
          disabled={busy || items.length <= 1}
          onClick={removeActiveItem}
        >
          Remove item {activeIndex + 1}
        </BusyButton>
      </div>

      {activeItem && (
        <>
          <h3>Item {activeIndex + 1} inputs</h3>
          {workflow.inputs.length === 0 ? (
            <p className="muted">
              This workflow takes no inputs. Each item starts one child run
              with no inputs.
            </p>
          ) : (
            <div className="inputs">
              {workflow.inputs.map((input) => {
                const inputModel = findInputModel(workflow, input.name);
                const draft =
                  activeItem.drafts[input.name] ??
                  createInputDraft(inputModel);
                return (
                  <WorkflowInputEditor
                    key={input.name}
                    input={input}
                    model={inputModel}
                    draft={draft}
                    errors={errorsForInput(activeItem.errors, input.name)}
                    disabled={busy}
                    onDraftChange={(next) => updateDraft(input.name, next)}
                    onErrorClear={() => clearInputErrors(input.name)}
                    onSwitchToJson={() => switchToJson(input)}
                    onSwitchToForm={() => switchToForm(input)}
                  />
                );
              })}
            </div>
          )}
        </>
      )}
    </div>
  );
}
