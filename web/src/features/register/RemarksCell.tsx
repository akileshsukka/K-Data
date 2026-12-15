import { useEffect, useId, useRef, useState, type ToggleEvent } from "react";

/** "Priority 1" → "P1": short enough for the register; the full value is in the tooltip. Other values are shown as they are. */
export function PriorityChip({ value }: { value: string | null | undefined }) {
  const v = value?.trim();
  if (!v) return null;
  const n = /^priority\s*(\d+)$/i.exec(v)?.[1];
  const tone = n === "1" ? "bg-hold/10 text-hold" : n === "2" ? "bg-ongoing/15 text-ink" : "bg-surface text-muted";
  return (
    <span title={v} className={`inline-block rounded px-1.5 py-0.5 text-[13px] leading-tight font-semibold whitespace-nowrap ${tone}`}>
      {n ? `P${n}` : v}
    </span>
  );
}

/**
 * Preservation remarks in a register cell: two lines at most, so a long remark never makes the row taller.
 * A click (or Enter) opens the whole text in a popover that scrolls when it is very long; outside click, Escape
 * or scrolling the page closes it. The popover is in the top layer, so the table's horizontal scroll does not clip it.
 */
export function RemarksCell({ text, tag }: { text: string | null | undefined; tag: string }) {
  const id = useId();
  const trigger = useRef<HTMLButtonElement>(null);
  const pop = useRef<HTMLDivElement>(null);
  const [open, setOpen] = useState(false);

  // Fixed next to the cell: it would stay behind while the page or the table scrolls, so it closes instead.
  useEffect(() => {
    if (!open) return;
    const close = (e: Event) => { if (!pop.current?.contains(e.target as Node)) pop.current?.hidePopover(); };
    window.addEventListener("scroll", close, true);
    window.addEventListener("resize", close);
    return () => { window.removeEventListener("scroll", close, true); window.removeEventListener("resize", close); };
  }, [open]);

  const value = text?.trim();
  if (!value) return null;

  const place = (e: ToggleEvent<HTMLDivElement>) => {
    if (e.newState !== "open" || !trigger.current) return;
    const el = e.currentTarget;
    const r = trigger.current.getBoundingClientRect();
    const width = Math.min(28 * 16, window.innerWidth - 16);
    el.style.width = `${width}px`;
    el.style.left = `${Math.max(8, Math.min(r.left, window.innerWidth - width - 8))}px`;
    const below = window.innerHeight - r.bottom;
    if (below >= 240 || below >= r.top) {
      el.style.top = `${r.bottom + 4}px`; el.style.bottom = "auto"; el.style.maxHeight = `${Math.max(below - 12, 120)}px`;
    } else {
      el.style.bottom = `${window.innerHeight - r.top + 4}px`; el.style.top = "auto"; el.style.maxHeight = `${Math.max(r.top - 12, 120)}px`;
    }
  };

  return (
    <>
      <button ref={trigger} type="button" popoverTarget={id} aria-expanded={open} aria-label={`Preservation remarks of ${tag}: show all`}
        className="block w-full cursor-pointer rounded text-left text-sm hover:text-violet focus-visible:outline-2 focus-visible:outline-violet">
        <span className="line-clamp-2 whitespace-pre-line">{value}</span>
      </button>
      <div ref={pop} id={id} popover="auto" role="dialog" aria-label={`Preservation remarks of ${tag}`}
        onBeforeToggle={place} onToggle={(e) => setOpen(e.newState === "open")}
        className="fixed inset-auto m-0 overflow-y-auto rounded-md border border-line bg-panel p-3 text-left text-sm text-ink shadow-lg">
        <p className="mb-1 font-display text-[13px] font-semibold text-muted">Preservation remarks · {tag}</p>
        <p className="break-words whitespace-pre-line">{value}</p>
      </div>
    </>
  );
}
