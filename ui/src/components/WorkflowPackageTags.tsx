interface WorkflowPackageTagsProps {
  category?: string | null;
  subcategory?: string | null;
  fallbackLabel?: string | null;
}

export function WorkflowPackageTags({
  category,
  subcategory,
  fallbackLabel,
}: WorkflowPackageTagsProps) {
  const labels = [category, subcategory].filter(
    (label): label is string => Boolean(label),
  );
  if (labels.length === 0 && fallbackLabel) {
    labels.push(fallbackLabel);
  }
  const uniqueLabels = [...new Set(labels)];
  if (uniqueLabels.length === 0) {
    return null;
  }
  return (
    <span className="package-tags">
      {uniqueLabels.map((label) => (
        <span key={label} className="tag">
          {label}
        </span>
      ))}
    </span>
  );
}
