import { useEffect, useRef, useState } from 'react';
import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type { WorkflowStep } from '../../lib/workflowBuilder';
import { applyConditionToDraft, parseCondition } from './stepEditorHelpers';

interface UseStepConditionParams {
  draft: BuilderDraft;
  step: WorkflowStep;
  stepIndex: number;
  onChange: (draft: BuilderDraft) => void;
}

export function useStepCondition({
  draft,
  step,
  stepIndex,
  onChange,
}: UseStepConditionParams) {
  const [conditionPath, setConditionPath] = useState(
    () => parseCondition(step.when).path,
  );
  const [conditionOperator, setConditionOperator] = useState(
    () => parseCondition(step.when).operator,
  );
  const [conditionValue, setConditionValue] = useState(
    () => parseCondition(step.when).value,
  );
  const lastConditionWhen = useRef<string | null | undefined>(step.when);

  useEffect(() => {
    if (step.when === lastConditionWhen.current) {
      return;
    }
    lastConditionWhen.current = step.when;
    const parsed = parseCondition(step.when);
    setConditionPath(parsed.path);
    setConditionOperator(parsed.operator);
    setConditionValue(parsed.value);
  }, [step.when]);

  const setCondition = (path: string, operator: string, value: string) => {
    setConditionPath(path);
    setConditionOperator(operator);
    setConditionValue(value);
    const nextWhen =
      path.trim() && value.trim()
        ? `${path.trim()} ${operator} ${value.trim()}`
        : null;
    lastConditionWhen.current = nextWhen;
    onChange(applyConditionToDraft(draft, stepIndex, nextWhen));
  };

  return { conditionPath, conditionOperator, conditionValue, setCondition };
}
