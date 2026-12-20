import { ASSIGNABLE_ROLES } from './roles';

export function RoleSelector({
  legend,
  roles,
  onChange,
}: {
  legend: string;
  roles: string[];
  onChange: (roles: string[]) => void;
}) {
  return (
    <fieldset className="field">
      <legend>{legend}</legend>
      <div className="role-options">
        {ASSIGNABLE_ROLES.map((role) => (
          <label key={role}>
            <input
              type="checkbox"
              checked={roles.includes(role)}
              onChange={() =>
                onChange(
                  roles.includes(role)
                    ? roles.filter((item) => item !== role)
                    : [...roles, role],
                )
              }
            />
            <span>{role}</span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}
