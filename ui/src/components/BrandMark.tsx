export type BrandMarkVariant = 'emblem' | 'hammer';

const sources: Record<BrandMarkVariant, string> = {
  emblem: '/brand/storyforge-emblem.svg',
  hammer: '/brand/storyforge-hammer.svg',
};

type BrandMarkBaseProps = {
  variant?: BrandMarkVariant;
  label?: string;
};

type BrandMarkProps = BrandMarkBaseProps &
  (
    | { framed: 'sm' | 'lg'; size?: never }
    | { framed?: undefined; size?: number }
  );

function BrandMarkImage({
  variant,
  label,
  size,
}: {
  variant: BrandMarkVariant;
  label?: string;
  size?: number;
}) {
  return (
    <img
      className="brand-mark"
      src={sources[variant]}
      width={size}
      height={size}
      alt={label ?? ''}
      aria-hidden={label ? undefined : true}
      draggable={false}
    />
  );
}

export function BrandMark(props: BrandMarkProps) {
  const { variant = 'emblem', label } = props;

  if (props.framed) {
    return (
      <span
        className={`brand-mark-tile brand-mark-tile-${props.framed}`}
        aria-hidden={label ? undefined : true}
      >
        <BrandMarkImage variant={variant} label={label} />
      </span>
    );
  }

  return <BrandMarkImage variant={variant} label={label} size={props.size ?? 32} />;
}

export function BrandHeading({
  title,
  variant = 'hammer',
}: {
  title: string;
  variant?: BrandMarkVariant;
}) {
  return (
    <div className="auth-brand">
      <BrandMark variant={variant} framed="lg" />
      <h1>{title}</h1>
    </div>
  );
}
