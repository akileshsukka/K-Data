import { useEffect, useState } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api } from "../../api/client";
import { Perm, type ActivityRow, type CategoryRow, type ClientView, type Dashboard, type DashboardScope, type EiPart, type EiSettings } from "../../api/types";
import { lastUnit, useUnit } from "../../app/useCatalog";
import { useSession } from "../../app/session";
import { PageHeader } from "../../components/PageHeader";
import { DownloadExcelButton } from "../excel/DownloadExcelButton";
import { PipingSummaryCards } from "../lines/PipingSummaryCards";
import { DailyReportPanel } from "./DailyReportPanel";
import { ExportPdfButton } from "./UnitDashboardPdf";

/** The two dashboards of a unit, as the switch at the top of the overview names them. */
export const scopeNames: Record<DashboardScope, { tab: string; title: string; register: string; path: string }> = {
  mechanical: { tab: "Mechanical equipment", title: "Mechanical equipment (static and rotating)", register: "Equipment Register", path: "equipment" },
  ei: { tab: "Electrical & Instrumentation", title: "Electrical & Instrumentation", register: "E&I Register", path: "ei" },
};

/** The parts of the E&I dashboard, as its switch names them (24-nov: instrument lists are far larger than electrical ones). */
export const eiPartNames: Record<EiPart, { tab: string; title: string; tags: string; detail: string }> = {
  electrical: { tab: "Electrical", title: "Electrical", tags: "Electrical tags", detail: "Electrical and mixed E&I items" },
  instrumentation: { tab: "Instrumentation", title: "Instrumentation", tags: "Instrument tags", detail: "Instrumentation discipline" },
  all: { tab: "Combined", title: "Electrical & Instrumentation", tags: "E&I tags", detail: "Electrical and instrumentation" },
};

/** Title of a dashboard: its scope, or for E&I the part shown. */
export const dashboardTitle = (d: Dashboard) => (d.scope === "ei" ? eiPartNames[d.part ?? "all"].title : scopeNames[d.scope].title);

/** Dashboard of one scope, shared by the overview and the PDF. */
/** Without grouped: the unit's default view of split items (by equipment or as the client). Without part: every E&I item. */
export const dashboardUrl = (unitId: number, scope: DashboardScope, grouped?: boolean, part?: EiPart) => {
  const q = new URLSearchParams();
  if (scope === "ei") q.set("scope", "ei");
  if (grouped !== undefined) q.set("grouped", String(grouped));
  if (scope === "ei" && part && part !== "all") q.set("part", part);
  return `/api/units/${unitId}/dashboard${q.size ? `?${q}` : ""}`;
};

/** E&I part of the page address (?part=instrumentation|all); Electrical when not given. */
const readPart = (v: string | null): EiPart => (v === "instrumentation" || v === "all" ? v : "electrical");

/**
 * Unit overview = the client dashboards, computed by the API exactly like the dashboard sheets of the unit Excel, so
 * both always show the same numbers: "Mechanical equipment" (sheet Dashboard: static and rotating, E&I excluded) and
 * "Electrical & Instrumentation" (sheet E&I Dashboard). The switch is kept in the address (?view=ei).
 */
export function UnitHomePage() {
  const unitId = Number(useParams().unitId);
  const { unit, plantName, isPending } = useUnit(unitId);
  const session = useSession();
  const [params, setParams] = useSearchParams();
  const scope: DashboardScope = params.get("view") === "ei" ? "ei" : "mechanical";
  // E&I: Electrical, Instrumentation or both (Combined); Electrical by default, kept in the address (?part=).
  const part = readPart(params.get("part"));
  // Split items (P-101A, P-101B of the client's P-101A/B): counted by equipment or once, as the client Excel. Opens as the
  // unit's default; ?client=1/0 overrides it for this visit (the switch is only shown when the unit has split items).
  const clientView = useQuery({
    queryKey: ["client-view", unitId],
    queryFn: ({ signal }) => api<ClientView>(`/api/units/${unitId}/client-view`, { signal }),
    enabled: !!unit,
  });
  const asked = params.get("client");
  const grouped = asked === "1" ? true : asked === "0" ? false : clientView.data?.grouped;
  const dashboard = useQuery({
    queryKey: ["dashboard", unitId, scope, grouped, scope === "ei" ? part : null],
    queryFn: ({ signal }) => api<Dashboard>(dashboardUrl(unitId, scope, grouped, part), { signal }),
    enabled: !!unit && grouped !== undefined,
  });
  const setGrouped = (on: boolean) =>
    setParams((p) => {
      if (on === (clientView.data?.grouped ?? false)) p.delete("client");
      else p.set("client", on ? "1" : "0");
      return p;
    }, { replace: true });

  useEffect(() => {
    if (unit) lastUnit.set(unit.id);
  }, [unit]);

  if (isPending) return <p className="text-muted">Loading unit…</p>;
  if (!unit) {
    return (
      <div>
        <PageHeader title="Unit not found" description="The unit does not exist or was deactivated." />
        <Link to="/units" className="mt-6 inline-block font-semibold text-violet">Choose another unit</Link>
      </div>
    );
  }

  const d = dashboard.data?.scope === scope && (scope !== "ei" || dashboard.data.part === part) ? dashboard.data : undefined;
  const ei = scope === "ei";
  const setScope = (s: DashboardScope) =>
    setParams((p) => {
      if (s === "ei") p.set("view", "ei");
      else {
        p.delete("view");
        p.delete("part");
      }
      return p;
    }, { replace: true });
  const setPart = (v: EiPart) =>
    setParams((p) => {
      if (v === "electrical") p.delete("part");
      else p.set("part", v);
      return p;
    }, { replace: true });

  return (
    <div>
      <PageHeader
        title={unit.name}
        description={`${plantName} · preservation dashboard`}
        actions={
          <>
            <ExportPdfButton unitId={unit.id} unitName={unit.name} plantName={plantName ?? ""} grouped={grouped} eiPart={part} />
            {session.can(Perm.excelExport) && <DownloadExcelButton unitId={unit.id} variant="secondary" />}
            {session.can(Perm.assetsManage) && (
              <Link to={`/u/${unit.id}/new`} className="inline-flex min-h-10 items-center rounded-md bg-violet px-4 font-semibold text-white hover:bg-violet-dark">New equipment</Link>
            )}
          </>
        }
      />

      <div className="mt-5 flex w-fit max-w-full flex-wrap rounded-md border border-line bg-panel p-1" role="tablist" aria-label="Dashboard">
        {(["mechanical", "ei"] as const).map((s) => (
          <button key={s} type="button" role="tab" aria-selected={scope === s} onClick={() => setScope(s)}
            className={`min-h-9 rounded px-4 font-semibold ${scope === s ? "bg-violet text-white" : "text-ink hover:text-violet"}`}>
            {scopeNames[s].tab}
          </button>
        ))}
      </div>
      {(clientView.data?.splitItems ?? 0) > 0 && grouped !== undefined && (
        <label className="mt-3 inline-flex items-center gap-2 sm:ml-4"
          title="Split items (e.g. P-101A and P-101B of the client's P-101A/B) counted once, with the values the client Excel shows, so the figures match the client's dashboard.">
          <button type="button" role="switch" aria-checked={grouped} onClick={() => setGrouped(!grouped)}
            className={`relative inline-flex h-6 w-11 shrink-0 items-center rounded-full transition-colors ${grouped ? "bg-violet" : "bg-line"}`}>
            <span className={`inline-block size-5 rounded-full bg-white shadow transition-transform ${grouped ? "translate-x-5" : "translate-x-0.5"}`} />
          </button>
          As the client
          <span className="text-sm text-muted">
            {grouped ? `${clientView.data!.splitItems} split item${clientView.data!.splitItems === 1 ? "" : "s"} counted once, like the client Excel` : "each part of a split item counted"}
            {grouped === clientView.data!.grouped && " (unit default)"}
          </span>
        </label>
      )}

      {ei && (
        <div className="mt-3 flex w-fit max-w-full flex-wrap rounded-md border border-line bg-panel p-1" role="tablist" aria-label="E&I part">
          {(["electrical", "instrumentation", "all"] as const).map((v) => (
            <button key={v} type="button" role="tab" aria-selected={part === v} onClick={() => setPart(v)}
              className={`min-h-8 rounded px-3 text-sm font-semibold ${part === v ? "bg-violet text-white" : "text-ink hover:text-violet"}`}>
              {eiPartNames[v].tab}
            </button>
          ))}
        </div>
      )}

      <DailyReportPanel unitId={unit.id} />

      {dashboard.isPending && <p className="mt-6 text-muted">Loading dashboard…</p>}
      {dashboard.isError && <p className="mt-6 text-hold">{dashboard.error.message}</p>}

      {d && ei && d.parts && <EiPartsPanel d={d} unitId={unit.id} canEdit={session.can(Perm.assetsManage)} />}

      {d && d.totalTags === 0 && (
        <div className="mt-6 max-w-xl rounded-lg border border-dashed border-line bg-panel p-6">
          <h2 className="text-xl font-semibold">{ei ? `No ${part === "all" ? "E&I" : part} items in this unit yet` : "No equipment in this unit yet"}</h2>
          <p className="mt-2 text-muted">
            {ei
              ? "E&I items arrive with an Onboarding list on the Excel page (E&I list), or “New equipment” with an Electrical or Instrumentation discipline."
              : "Equipment arrives with the migration, an Onboarding list on the Excel page, or “New equipment”."}
          </p>
        </div>
      )}

      {d && d.totalTags > 0 && <ScopeDashboard d={d} unitId={unit.id} canEdit={session.can(Perm.categoriesManage)} />}

      {d && !ei && d.lineCount > 0 && <PipingSummaryCards unitId={unit.id} title="Pipelines" />}

      {d && (
        <section className="mt-6 grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
          <Tile to={`/u/${unit.id}/equipment`} title="Equipment Register" detail={d.scope === "mechanical" ? `${Object.values(d.byCurrentGate).reduce((a, b) => a + b, 0)} mechanical equipment` : "Static, rotating and package equipment"} />
          <Tile to={`/u/${unit.id}/lines`} title="Pipeline Register" detail={d.lineCount === 0 ? "No lines yet" : `${d.lineCount} lines · ${Math.round(d.lineLengthM).toLocaleString("en")} m · ${d.linesBlanketed} N2 blanketed`} />
          <Tile to={`/u/${unit.id}/ei`} title="E&I Register" detail={`${d.electricalInstrumentCount} electrical and instrumentation items`} />
          <Tile to={`/u/${unit.id}/monitoring`} title="Monitoring" detail="N2 blanket checks during and after preservation" />
          {session.can(Perm.groupsView) && <Tile to={`/u/${unit.id}/groups`} title="Workpacks" detail="Groups of equipment, lines and E&I items" />}
          {session.can(Perm.excelPage) && <Tile to={`/u/${unit.id}/excel`} title="Excel" detail="Download the unit file, upload it back" />}
          {session.can(Perm.historyView) && <Tile to={`/u/${unit.id}/history`} title="History" detail={`${d.documentsPending} gate documents pending`} />}
        </section>
      )}
    </div>
  );
}

/** Key figures, activity bars, discipline table and the two category panels of one dashboard. */
function ScopeDashboard({ d, unitId, canEdit }: { d: Dashboard; unitId: number; canEdit: boolean }) {
  const byKeyword = d.categorySource === "Keywords";
  const prefix = d.scope === "ei" ? "ei-" : "";
  return (
    <>
      <section className={`mt-6 grid grid-cols-2 gap-3 md:grid-cols-3 ${d.scope === "ei" ? "xl:grid-cols-5" : "xl:grid-cols-6"}`} aria-label="Key figures">
        <KeyFigures d={d} unitId={unitId} />
      </section>

      <section className="mt-6 rounded-lg border border-line bg-panel p-5">
        <div className="flex flex-wrap items-baseline justify-between gap-2">
          <h2 className="text-xl font-semibold">{d.scope === "ei" ? "Step progress" : "Activity progress"}</h2>
          <Legend scope={d.scope} />
        </div>
        <ul className="mt-4 space-y-4">
          {d.activities.map((a) => <ActivityBar key={a.code} row={a} scope={d.scope} />)}
        </ul>
      </section>

      <section className="mt-6 rounded-lg border border-line bg-panel">
        <h2 className="px-5 pt-5 text-xl font-semibold">Discipline-wise status</h2>
        <div className="mt-3 overflow-x-auto">
          <DisciplineTable rows={d.disciplines} activities={d.activities} className={d.scope === "ei" ? "min-w-[56rem]" : "min-w-[40rem]"} />
        </div>
      </section>

      <div className="mt-6 grid gap-6 xl:grid-cols-2">
        <CategoryPanel title="Hold categories" card={`${prefix}hold`} rows={d.hold} total={d.totalHold} unitId={unitId} scope={d.scope} canEdit={canEdit} byKeyword={byKeyword} grouped={d.grouped} part={d.part} />
        <CategoryPanel title="Not applicable categories" card={`${prefix}na`} rows={d.notApplicable} total={d.totalNotApplicable} unitId={unitId} scope={d.scope} canEdit={canEdit} byKeyword={byKeyword} grouped={d.grouped} part={d.part} />
      </div>
    </>
  );
}

/** Register (Equipment or E&I) showing exactly the equipment behind one dashboard figure. */
export const cardLink = (unitId: number, card: string, scope: DashboardScope = "mechanical", grouped?: boolean, part?: EiPart) =>
  `/u/${unitId}/${scopeNames[scope].path}?card=${encodeURIComponent(card)}${grouped === undefined ? "" : `&client=${grouped ? 1 : 0}`}` +
  (scope === "ei" && part && part !== "all" ? `&part=${part}` : "");

/** Category editor of one catalogue. */
export const categoriesLink = (unitId: number, scope: DashboardScope) => `/u/${unitId}/categories${scope === "ei" ? "?scope=ei" : ""}`;

/**
 * The key figures (six mechanical, five E&I); the caller sets the grid. With a unit, each figure opens the register filtered on its
 * equipment. Also used by the PDF export (no unit: plain figures).
 */
export function KeyFigures({ d, unitId }: { d: Dashboard; unitId?: number }) {
  const register = scopeNames[d.scope].register;
  const to = (card: string) => (unitId ? cardLink(unitId, card, d.scope, d.grouped, d.part) : undefined);
  if (d.scope === "ei") {
    const names = eiPartNames[d.part ?? "all"];
    return (
      <>
        <Stat label={names.tags} value={d.totalTags} detail={names.detail} to={to("ei-tags")} register={register} />
        <Stat label="Preserved" value={d.preserved} detail={preservedDetail(d)} emphasis to={to("ei-preserved")} register={register} />
        <Stat label="On hold" value={d.totalHold} detail="By hold category" to={to("ei-hold")} register={register} />
        <Stat label="Not applicable" value={d.totalNotApplicable} detail="By N/A category" to={to("ei-na")} register={register} />
        <Stat label="Available" value={d.availableForPreservation} detail="Tags minus categories" to={to("ei-available")} register={register} />
      </>
    );
  }
  return (
    <>
      <Stat label="Equipment tags" value={d.totalTags} detail="Static and rotating" to={to("tags")} register={register} />
      <Stat label="Preserved" value={d.preserved} detail="G4 N2 blanketing completed" emphasis to={to("preserved")} register={register} />
      <Stat label="Ready for preservation" value={d.readyForPreservation} detail="Ready For Preservation = Yes" to={to("ready")} register={register} />
      <Stat label="On hold" value={d.totalHold} detail="By hold category" to={to("hold")} register={register} />
      <Stat label="Not applicable" value={d.totalNotApplicable} detail="By N/A category" to={to("na")} register={register} />
      <Stat label="Available" value={d.availableForPreservation} detail="Tags minus categories" to={to("available")} register={register} />
    </>
  );
}

/** When an E&I item counts as preserved. The instruments with Form Y3 (steps E9 and E10) need their 10 steps. */
function preservedDetail(d: Dashboard) {
  if (!d.activities.some((a) => a.code === "E10")) return "Steps E1–E7 completed (E8 not needed)";
  return d.part === "instrumentation" ? "The 10 steps of Form Y3 closed" : "Electrical: E1–E7. Instruments: the 10 steps of Form Y3";
}

/** Discipline-wise status table, one column per activity (Walkdown, G1–G4, E1–E8 or E1–E10). Also used by the PDF export. */
export function DisciplineTable({ rows, activities, className = "" }: { rows: Dashboard["disciplines"]; activities: ActivityRow[]; className?: string }) {
  const headers = ["Discipline", "Total tags", ...activities.map((a) => a.code), "EU preserved", "Overall progress"];
  return (
    <table className={`w-full text-left ${className}`}>
      <thead className="text-sm text-muted">
        <tr>
          {headers.map((h, i) => (
            <th key={h} className={`border-b border-line px-3 py-2 font-semibold ${i > 0 ? "text-right" : ""}`} title={activities.find((a) => a.code === h)?.label}>{h}</th>
          ))}
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => (
          <tr key={r.discipline} className="border-b border-line last:border-0">
            <td className="px-3 py-2.5 font-semibold text-ink">{r.discipline}</td>
            {[r.total, ...r.done, r.euPreserved].map((n, i) => (
              <td key={i} className="px-3 py-2.5 text-right tabular-nums">{n ?? <span className="text-muted" title="This discipline does not have this step">—</span>}</td>
            ))}
            <td className="px-3 py-2.5">
              <div className="flex items-center justify-end gap-2">
                <span className="h-2 w-16 rounded-full bg-surface">
                  <span className="block h-2 rounded-full bg-violet" style={{ width: `${Math.min(100, r.progressPct)}%` }} />
                </span>
                <span className="w-12 text-right tabular-nums">{r.progressPct}%</span>
              </div>
            </td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** The line under a category name (action by, e-mail action, recommendation, note, or its keywords). */
export function categoryDetail(c: CategoryRow, byKeyword: boolean) {
  return [c.actionBy && `Action by ${c.actionBy}`, c.emailAction, c.recommendation, c.note].filter(Boolean).join(" · ") ||
    (byKeyword && c.keywords.length > 0 ? `Keywords: ${c.keywords.join(", ")}` : "");
}

function Stat({ label, value, detail, emphasis = false, to, register }: { label: string; value: number; detail: string; emphasis?: boolean; to?: string; register: string }) {
  const body = (
    <>
      <p className="text-sm font-semibold text-muted">{label}</p>
      <p className="font-display text-[2.25rem] leading-none font-bold text-ink tabular-nums">{value}</p>
      <p className="mt-1 text-sm text-muted">{detail}</p>
    </>
  );
  const look = `rounded-lg border p-4 ${emphasis ? "border-violet/30 bg-violet-soft" : "border-line bg-panel"}`;
  if (!to) return <div className={look}>{body}</div>;
  return (
    <Link to={to} title={`Open these ${value} in the ${register}`} className={`${look} block transition hover:border-violet hover:shadow-sm focus-visible:outline-2 focus-visible:outline-violet`}>
      {body}
    </Link>
  );
}

type SegmentKey = "completed" | "pending" | "hold" | "notApplicable" | "other";

/**
 * Bar segments. The mechanical dashboard keeps N/A inside "N/A or other" like its Excel sheet; the E&I one shows
 * Not Applicable apart, because those steps are left out of its completion %.
 */
const segmentsOf = (scope: DashboardScope): { key: SegmentKey; label: string; color: string }[] => [
  { key: "completed", label: "Completed", color: "bg-done" },
  { key: "pending", label: "Pending", color: "bg-ongoing" },
  { key: "hold", label: "Hold", color: "bg-hold" },
  ...(scope === "ei"
    ? [{ key: "notApplicable" as const, label: "Not applicable", color: "bg-na/25" }, { key: "other" as const, label: "Not started", color: "bg-na/55" }]
    : [{ key: "other" as const, label: "N/A or other", color: "bg-na/45" }]),
];

export function Legend({ scope = "mechanical" }: { scope?: DashboardScope }) {
  return (
    <ul className="flex flex-wrap gap-x-4 gap-y-1 text-sm text-muted">
      {segmentsOf(scope).map((s) => (
        <li key={s.key} className="flex items-center gap-1.5"><span className={`size-2.5 rounded-sm ${s.color}`} aria-hidden />{s.label}</li>
      ))}
    </ul>
  );
}

/** One stacked bar per activity; the numbers are always written next to it, so colour never carries meaning alone. */
export function ActivityBar({ row, scope = "mechanical" }: { row: ActivityRow; scope?: DashboardScope }) {
  const segments = segmentsOf(scope);
  const visible = segments.filter((s) => row[s.key] > 0);
  const ei = scope === "ei";
  const counts = ei
    ? `${row.completed} done · ${row.pending} pending · ${row.hold} hold · ${row.notApplicable} N/A · ${row.other} not started`
    : `${row.completed} done · ${row.pending} pending · ${row.hold} hold · ${row.other} N/A or other`;
  return (
    <li>
      <div className="flex flex-wrap items-baseline justify-between gap-x-4">
        <span className="font-display text-lg font-semibold text-ink">{row.label}</span>
        <span className="text-sm text-muted tabular-nums">
          <strong className="text-text">{row.completionPct}%</strong> completed{ei && row.notApplicable > 0 ? " (of applicable)" : ""} · {counts}
        </span>
      </div>
      <div className="mt-1.5 flex h-3 gap-0.5" role="img" aria-label={`${row.label}: ${counts}, of ${row.total}`}>
        {visible.map((s, i) => (
          <span
            key={s.key}
            title={`${s.label}: ${row[s.key]}`}
            className={`${s.color} h-3 ${i === 0 ? "rounded-l" : ""} ${i === visible.length - 1 ? "rounded-r" : ""}`}
            style={{ width: `${(row[s.key] / Math.max(1, row.total)) * 100}%` }}
          />
        ))}
      </div>
    </li>
  );
}

function CategoryPanel({ title, card, rows, total, unitId, scope, canEdit, byKeyword, grouped, part }: {
  title: string; card: string; rows: CategoryRow[]; total: number; unitId: number; scope: DashboardScope; canEdit: boolean; byKeyword: boolean;
  /** Counted as the client: the register opens the same way. */
  grouped?: boolean;
  /** E&I part counted: the register shows the same items. */
  part?: EiPart;
}) {
  const [open, setOpen] = useState<number | null>(null);
  const register = scopeNames[scope].register;
  return (
    <section className="rounded-lg border border-line bg-panel">
      <div className="flex items-baseline justify-between gap-3 px-5 pt-5">
        <h2 className="text-xl font-semibold">{title}</h2>
        {canEdit && <Link to={categoriesLink(unitId, scope)} className="text-sm font-semibold text-violet">Edit categories</Link>}
      </div>
      {rows.length === 0 ? (
        <p className="px-5 pt-2 pb-5 text-muted">No categories yet.{canEdit ? " Add them under Edit categories." : ""}</p>
      ) : (
        <ul className="mt-3">
          {rows.map((c) => (
            <li key={c.id} className="border-t border-line">
              <button
                type="button"
                onClick={() => setOpen(open === c.id ? null : c.id)}
                className="grid w-full grid-cols-[1fr_auto] items-center gap-3 px-5 py-3 text-left hover:bg-surface"
                aria-expanded={open === c.id}
              >
                <span>
                  <span className="block font-semibold text-ink">
                    {c.code && <span className="mr-2 text-hold">{c.code}</span>}
                    {c.label}
                  </span>
                  <span className="block text-sm text-muted">
                    {categoryDetail(c, byKeyword)}
                  </span>
                </span>
                <span className="font-display text-2xl font-bold text-ink tabular-nums">{c.count}</span>
              </button>
              {open === c.id && (
                <div className="px-5 pb-4">
                  {c.assets.length > 0 && (
                    <Link to={cardLink(unitId, `category-${c.id}`, scope, grouped, part)} className="mb-2 inline-block text-sm font-semibold text-violet">
                      Open these {c.count} in the {register} →
                    </Link>
                  )}
                  {c.assets.length === 0 ? (
                    <p className="text-sm text-muted">
                      {scope === "ei" ? "No E&I item in this category." : "No equipment in this category."}
                      {byKeyword ? ` Keywords searched in Preservation Remarks: ${c.keywords.join(", ") || "none"}.` : ` Assign it from the ${scope === "ei" ? "item" : "equipment"} page.`}
                    </p>
                  ) : (
                    <ul className="flex flex-wrap gap-1.5">
                      {c.assets.map((a) => (
                        <li key={a.id}>
                          <Link to={`/assets/${a.id}`} className="inline-block rounded-md border border-line px-2 py-0.5 text-sm font-semibold text-ink hover:border-violet hover:text-violet">{a.tag ?? a.code}</Link>
                        </li>
                      ))}
                    </ul>
                  )}
                </div>
              )}
            </li>
          ))}
          <li className="border-t border-line">
            <Link to={cardLink(unitId, card, scope, grouped, part)} className="flex justify-between px-5 py-3 font-semibold hover:bg-surface hover:text-violet" title={`Open in the ${register}`}>
              <span>Total</span>
              <span className="tabular-nums">{total}</span>
            </Link>
          </li>
        </ul>
      )}
    </section>
  );
}

/**
 * The two parts of the E&I items side by side (each its own preserved %), and their % weighted by the unit's weights.
 * With assets.manage: the weights and whether the daily report counts the instruments (off: electrical only).
 */
function EiPartsPanel({ d, unitId, canEdit }: { d: Dashboard; unitId: number; canEdit: boolean }) {
  const queryClient = useQueryClient();
  const settings = useQuery({
    queryKey: ["ei-settings", unitId],
    queryFn: ({ signal }) => api<EiSettings>(`/api/units/${unitId}/ei-settings`, { signal }),
  });
  const [editing, setEditing] = useState(false);
  const [weight, setWeight] = useState("");
  const save = useMutation({
    mutationFn: (body: { electricalWeight: number; instrumentationInReport: boolean }) =>
      api<EiSettings>(`/api/units/${unitId}/ei-settings`, { method: "PUT", body }),
    onSuccess: (s) => {
      queryClient.setQueryData(["ei-settings", unitId], s);
      queryClient.invalidateQueries({ queryKey: ["dashboard", unitId] });
      queryClient.invalidateQueries({ queryKey: ["daily-report"] });
      queryClient.invalidateQueries({ queryKey: ["daily-card"] });
      setEditing(false);
    },
  });
  const s = settings.data;
  const parts = d.parts ?? [];
  const typed = Number(weight);
  const valid = weight.trim() !== "" && Number.isInteger(typed) && typed >= 0 && typed <= 100;

  return (
    <section className="mt-4 rounded-lg border border-line bg-panel p-4" aria-label="E&I parts">
      <div className="flex flex-wrap items-stretch gap-3">
        {parts.map((p) => (
          <div key={p.part} className={`min-w-44 flex-1 rounded-md border px-3 py-2 ${d.part === p.part ? "border-violet/40 bg-violet-soft" : "border-line"}`}>
            <p className="text-sm font-semibold text-muted">{p.label} <span className="font-normal">· weight {p.weight}%</span></p>
            <p className="font-display text-2xl font-bold text-ink tabular-nums">{p.tags > p.notApplicable ? `${p.preservedPct}%` : "—"}</p>
            <p className="text-sm text-muted tabular-nums">{p.preserved} preserved of {p.tags - p.notApplicable} ({p.tags} tags, {p.notApplicable} N/A)</p>
          </div>
        ))}
        <div className="min-w-44 flex-1 rounded-md border border-line px-3 py-2">
          <p className="text-sm font-semibold text-muted">Weighted E&I</p>
          <p className="font-display text-2xl font-bold text-ink tabular-nums">{d.weightedPreservedPct === null ? "—" : `${d.weightedPreservedPct}%`}</p>
          <p className="text-sm text-muted">Each part's % × its weight; a part without tags is left out</p>
        </div>
      </div>
      {s && (
        <div className="mt-3 flex flex-wrap items-center gap-x-5 gap-y-2 text-sm">
          {editing ? (
            <form className="flex flex-wrap items-center gap-2" onSubmit={(e) => {
              e.preventDefault();
              if (valid) save.mutate({ electricalWeight: typed, instrumentationInReport: s.instrumentationInReport });
            }}>
              <label className="flex items-center gap-2">Electrical weight
                <input type="number" min={0} max={100} step={1} value={weight} onChange={(e) => setWeight(e.target.value)} autoFocus
                  className="w-20 rounded-md border border-line bg-panel px-2 py-1 tabular-nums" />
                %
              </label>
              <span className="text-muted">Instrumentation {valid ? 100 - typed : "—"}%</span>
              <button type="submit" disabled={!valid || save.isPending} className="font-semibold text-violet disabled:opacity-50">Save</button>
              <button type="button" onClick={() => setEditing(false)} className="text-muted hover:text-ink">Cancel</button>
            </form>
          ) : (
            <span className="text-muted">
              Weights: electrical {s.electricalWeight}% · instrumentation {s.instrumentationWeight}%
              {canEdit && <button type="button" onClick={() => { setWeight(String(s.electricalWeight)); setEditing(true); }} className="ml-2 font-semibold text-violet">Change</button>}
            </span>
          )}
          <label className="inline-flex items-center gap-2" title="Off: the daily report counts the electrical items only. On: the instruments too.">
            <button type="button" role="switch" aria-checked={s.instrumentationInReport} disabled={!canEdit || save.isPending}
              onClick={() => save.mutate({ electricalWeight: s.electricalWeight, instrumentationInReport: !s.instrumentationInReport })}
              className={`relative inline-flex h-6 w-11 shrink-0 items-center rounded-full transition-colors disabled:opacity-60 ${s.instrumentationInReport ? "bg-violet" : "bg-line"}`}>
              <span className={`inline-block size-5 rounded-full bg-white shadow transition-transform ${s.instrumentationInReport ? "translate-x-5" : "translate-x-0.5"}`} />
            </button>
            Instrumentation in the daily report
            <span className="text-muted">{s.instrumentationInReport ? "(counted)" : "(electrical only)"}</span>
          </label>
          {save.isError && <span className="text-hold">{save.error.message}</span>}
        </div>
      )}
    </section>
  );
}

function Tile({ to, title, detail }: { to: string; title: string; detail: string }) {
  return (
    <Link to={to} className="block rounded-lg border border-line bg-panel px-4 py-3 hover:border-violet">
      <span className="block font-display text-lg font-semibold text-ink">{title}</span>
      <span className="text-sm text-muted">{detail}</span>
    </Link>
  );
}
