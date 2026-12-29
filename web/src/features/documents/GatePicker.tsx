/** Toggle buttons for the gates a document is for (E1–E8 on E&I items). */
export function GatePicker({ step, value, onChange }: { step: string; value: number[]; onChange: (gates: number[]) => void }) {
  const toggle = (g: number) => onChange(value.includes(g) ? value.filter((x) => x !== g) : [...value, g].sort((a, b) => a - b));
  return (
    <div className="mt-1 flex flex-wrap gap-1.5">
      {Array.from({ length: 8 }, (_, i) => i + 1).map((g) => (
        <button
          key={g}
          type="button"
          aria-pressed={value.includes(g)}
          onClick={() => toggle(g)}
          className={`min-h-9 min-w-12 rounded-md border px-3 font-semibold ${value.includes(g) ? "border-violet bg-violet text-white" : "border-line bg-panel text-ink hover:border-violet"}`}
        >
          {step}{g}
        </button>
      ))}
    </div>
  );
}
