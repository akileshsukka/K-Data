import { useState } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import { ApiError } from "../../api/client";
import { Perm, type AssetProfile, type Proposals } from "../../api/types";
import { CustomFieldsCards } from "./CustomFieldsCard";
import { useFields, useOptions, useLineCodes, usePipeSpecs } from "../../app/useCatalog";
import { useSession } from "../../app/session";
import { Button } from "../../components/Button";
import { TextInput } from "../../components/Field";
import { CurrentGateChip, gatePrefix, gateText, isInstrumentationItr } from "../../components/GateStatus";
import { useToast } from "../../components/Toast";
import { formatDate, formatDateTime, todayDubai } from "../../components/dates";
import { FieldSection } from "./FieldSection";
import { GatesTab } from "./GatesTab";
import { HistoryList } from "./HistoryList";
import { ElectricalTestTab } from "./ElectricalTestTab";
import { ReadingsTab } from "./ReadingsTab";
import { CategoryCard } from "./CategoryCard";
import { EffectiveOnCard } from "./EffectiveOnCard";
import { DocumentsTab } from "../documents/DocumentsTab";
import { useAsset, useAssetHistory, useMarkPreserved, usePatchAsset, useSetActive, useSetCurrentGate } from "./useAsset";
import { NonStandardBadge } from "../lines/FormatCheckToggle";

const tabs = [
  { key: "overview", label: "Overview" },
  { key: "gates", label: "Gates" },
  { key: "electrical", label: "Electrical test" },
  { key: "readings", label: "Readings" },
  { key: "documents", label: "Documents", permission: Perm.documentsView },
  { key: "history", label: "History", permission: Perm.historyView },
] as const;

/** Everything about one asset: overview, gates with documentation, readings and history. */
export function AssetPage() {
  const id = useParams().id!;
  const [params, setParams] = useSearchParams();
  const session = useSession();
  const asset = useAsset(id);
  // The E7 electrical test: E&I items (where it is activated per motor) and any asset that already requires it.
  // Not the instruments: their step 7 is about alarm and trip set points.
  const electrical = (asset.data?.type === "ElectricalInstrument" && !isInstrumentationItr(asset.data.discipline.name)) || !!asset.data?.electricalTest?.required;
  const visibleTabs = tabs
    .filter((t) => !("permission" in t) || session.can(t.permission))
    .filter((t) => t.key !== "electrical" || electrical)
    .map((t) => (t.key === "electrical" ? { ...t, label: `${gatePrefix(asset.data?.type)}7 test` } : t));
  // A tab the role cannot see (e.g. ?tab=history in a shared link) falls back to the overview.
  const tab = visibleTabs.some((t) => t.key === params.get("tab")) ? params.get("tab")! : "overview";
  const fields = useFields();
  const options = useOptions();
  const [proposals, setProposals] = useState<Proposals | null>(null);

  if (asset.isPending || fields.isPending || options.isPending) return <p className="text-muted">Loading…</p>;
  if (asset.error) return <p className="text-hold">{asset.error.message}</p>;
  const a = asset.data;
  // Lines use their own lists (e.g. piping Current Activity, several values allowed).
  const defs = (fields.data ?? []).map((f) =>
    a.type === "Pipeline" && f.pipelineOptionSet ? { ...f, optionSet: f.pipelineOptionSet, multiple: !!f.pipelineMultiple } : f,
  );
  const opts = options.data ?? {};
  const section = (name: string) => defs.filter((f) => f.section === name && (!f.onlyFor || f.onlyFor === a.type));
  const registerPath = a.type === "ElectricalInstrument" ? "ei" : a.type === "Pipeline" ? "lines" : "equipment";

  return (
    <div>
      <Link to={`/u/${a.unit.id}/${registerPath}`} className="text-sm font-semibold text-violet">
        {a.unit.name} register
      </Link>
      <header className="mt-2 flex flex-wrap items-start justify-between gap-4 border-b border-line pb-5">
        <div className="min-w-0">
          <h1 className="text-[2rem] leading-tight font-semibold break-words">{a.values.Tag ?? a.code}</h1>
          <p className="text-muted">
            {a.code} — {a.discipline.name} — {a.unit.name}
            {!a.isActive && <span className="ml-2 rounded bg-hold/10 px-1.5 py-0.5 text-sm font-semibold text-hold">Inactive</span>}
            {a.lineNumberCheck?.nonStandard && <NonStandardBadge note={a.lineNumberCheck.note} className="ml-2 align-middle" />}
          </p>
          {a.clientTag && (
            <p className="mt-1 text-sm">
              <span className="rounded bg-violet-soft px-1.5 py-0.5 font-semibold text-violet">Client tag {a.clientTag}</span>
              <span className="ml-2 text-muted">This asset is one part of it.</span>
            </p>
          )}
          {a.values.Description && <p className="mt-1 max-w-2xl">{a.values.Description}</p>}
          {a.lineNumberCheck?.nonStandard && <p className="mt-1 text-sm text-ongoing">Non-standard line number (internal): {a.lineNumberCheck.note}. Complete size, spec or service by hand if you know them.</p>}
        </div>
        <div className="text-right">
          <span className="block text-sm text-muted">Current Gate</span>
          <CurrentGateChip value={a.currentGate} type={a.type} />
        </div>
      </header>

      <ProposalBanner asset={a} proposals={proposals} onDone={() => setProposals(null)} />

      <nav className="mt-5 flex gap-1 overflow-x-auto border-b border-line" aria-label="Asset sections">
        {visibleTabs.map((t) => (
          <button
            key={t.key}
            onClick={() => setParams(t.key === "overview" ? {} : { tab: t.key }, { replace: true })}
            className={`-mb-px border-b-2 px-4 py-2 font-semibold whitespace-nowrap ${tab === t.key ? "border-violet text-violet" : "border-transparent text-muted hover:text-ink"}`}
          >
            {t.label}
          </button>
        ))}
      </nav>

      <div className="mt-5">
        {tab === "overview" && (
          <div className="grid gap-5 xl:grid-cols-2">
            <div className="space-y-5">
              <FieldSection title="Identification" fields={section("Identification").filter((f) => f.key !== "NameplateData" || a.type !== "Pipeline").map((f) => (f.key === "Tag" && a.type === "Pipeline" ? { ...f, label: "Line number" } : f))} asset={a} options={opts} onProposals={setProposals} />
              {a.type === "Pipeline" && (
                <div>
                  <FieldSection title="Line" fields={section("Line")} asset={a} options={opts} onProposals={setProposals} />
                  <SpecDetails spec={a.values.PipeSpec} />
                  <LineMeaning service={a.values.Service} unitId={a.unit.id} />
                </div>
              )}
              <FieldSection title="Status" fields={section("Status")} asset={a} options={opts} onProposals={setProposals} />
              {a.type !== "Pipeline" && <CategoryCard asset={a} />}
              <CustomFieldsCards asset={a} />
            </div>
            <div className="space-y-5">
              <FieldSection title="Client tracking" fields={section("Client tracking")} asset={a} options={opts} onProposals={setProposals} />
              <FieldSection title="Latest readings" fields={section("Latest readings")} asset={a} options={opts} onProposals={setProposals} />
              <FieldSection title="Milestones" fields={section("Milestones").filter((f) => f.key !== "PreservedAtUtc")} asset={a} options={opts} onProposals={setProposals} />
              <EffectiveOnCard asset={a} />
              <PreservedCard asset={a} />
              {a.groups.length > 0 && session.can(Perm.groupsView) && (
                <section className="rounded-lg border border-line bg-panel p-4">
                  <h2 className="text-lg font-semibold">Workpacks and groups</h2>
                  <ul className="mt-2 flex flex-wrap gap-2">
                    {a.groups.map((g) => (
                      <li key={g.id}>
                        <Link to={`/groups/${g.id}`} className="inline-flex flex-col rounded-md border border-line px-3 py-1.5 hover:border-violet">
                          <span className="font-semibold text-ink">{g.code}</span>
                          <span className="text-sm text-muted">{g.type} · {g.name}</span>
                        </Link>
                      </li>
                    ))}
                  </ul>
                </section>
              )}
              <AdminCard asset={a} />
            </div>
          </div>
        )}
        {tab === "gates" && (
          <>
            <EffectiveOnCard asset={a} className="mb-4" />
            <GatesTab asset={a} fields={defs} options={opts} onProposals={setProposals} />
          </>
        )}
        {tab === "electrical" && <ElectricalTestTab asset={a} />}
        {tab === "readings" && <ReadingsTab asset={a} onProposals={setProposals} />}
        {tab === "documents" && <DocumentsTab asset={a} />}
        {tab === "history" && <AssetHistory id={a.id} type={a.type} />}
      </div>
    </div>
  );
}

/** Derived values the user approves: Current Gate and Last Field Action Date. */
function ProposalBanner({ asset, proposals, onDone }: { asset: AssetProfile; proposals: Proposals | null; onDone: () => void }) {
  const setGate = useSetCurrentGate(asset.id);
  const patch = usePatchAsset(asset.id);
  const toast = useToast();
  if (!proposals || (!proposals.currentGate && !proposals.lastFieldActionDate)) return null;

  async function apply() {
    try {
      if (proposals!.currentGate) await setGate.mutateAsync({ value: proposals!.currentGate, expected: asset.currentGate });
      if (proposals!.lastFieldActionDate) {
        await patch.mutateAsync([{ field: "LastFieldActionDate", from: asset.values.LastFieldActionDate ?? null, to: proposals!.lastFieldActionDate }]);
      }
      toast("Updated");
      onDone();
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not update.", "error");
    }
  }

  return (
    <div className="mt-4 flex flex-wrap items-center gap-3 rounded-lg border border-violet/40 bg-violet-soft px-4 py-3" role="status">
      <p className="flex-1">
        {proposals.currentGate && (
          <>Current Gate should be <strong>{gateText(proposals.currentGate, asset.type)}</strong> (now {gateText(asset.currentGate, asset.type)}). </>
        )}
        {proposals.lastFieldActionDate && (
          <>Last Field Action Date can move to <strong>{formatDate(proposals.lastFieldActionDate)}</strong>.</>
        )}
      </p>
      <Button busy={setGate.isPending || patch.isPending} onClick={apply}>Apply</Button>
      <Button variant="secondary" onClick={onDone}>Keep as is</Button>
    </div>
  );
}

/** The engineer marks the official start of POST monitoring. Never automatic. */
function PreservedCard({ asset }: { asset: AssetProfile }) {
  const session = useSession();
  const mark = useMarkPreserved(asset.id);
  const toast = useToast();
  const [day, setDay] = useState<string | null>(null);
  const canMark = session.can("assets.markPreserved") && asset.isActive;

  async function save(value: string | null) {
    try {
      await mark.mutateAsync(value);
      toast(value ? `Marked as preserved from ${formatDate(value)}` : "Preserved mark removed");
      setDay(null);
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not save.", "error");
    }
  }

  return (
    <section className="rounded-lg border border-line bg-panel p-4">
      <h2 className="text-lg font-semibold">Preserved</h2>
      {asset.preservedAtUtc ? (
        <p className="mt-1">Preserved since <strong>{formatDateTime(asset.preservedAtUtc)}</strong> — marked by {asset.preservedBy}. Readings from then on are POST monitoring.</p>
      ) : (
        <p className="mt-1 text-muted">Not marked yet. Mark it when all gates are done and periodic monitoring starts.</p>
      )}
      {canMark && day === null && (
        <div className="mt-3 flex gap-2">
          <Button variant="secondary" onClick={() => setDay(todayDubai())}>{asset.preservedAtUtc ? "Change date" : "Mark as preserved"}</Button>
          {asset.preservedAtUtc && <Button variant="danger" busy={mark.isPending} onClick={() => save(null)}>Remove mark</Button>}
        </div>
      )}
      {day !== null && (
        <div className="mt-3 flex flex-wrap items-center gap-2">
          <TextInput type="date" value={day} max={todayDubai()} onChange={(e) => setDay(e.target.value)} aria-label="Preserved from" className="mt-0 w-44" />
          <Button busy={mark.isPending} onClick={() => save(day)}>Save</Button>
          <Button variant="secondary" onClick={() => setDay(null)}>Cancel</Button>
        </div>
      )}
    </section>
  );
}

function AdminCard({ asset }: { asset: AssetProfile }) {
  const session = useSession();
  const setActive = useSetActive(asset.id);
  const toast = useToast();
  if (!session.can("assets.manage")) return null;

  async function toggle() {
    if (asset.isActive && !window.confirm("Deactivate this asset? It disappears from the registers and the Excel. It is never deleted.")) return;
    try {
      await setActive.mutateAsync(!asset.isActive);
      toast(asset.isActive ? "Asset deactivated" : "Asset reactivated");
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not change it.", "error");
    }
  }

  return (
    <section className="rounded-lg border border-line bg-panel p-4">
      <h2 className="text-lg font-semibold">Administration</h2>
      <p className="mt-1 text-sm text-muted">
        {asset.simproFlangeId ? "In Simpro." : "Not in Simpro yet: it is created by the next sync."} Last change by {asset.updatedBy} on {formatDateTime(asset.updatedAtUtc)}.
      </p>
      <div className="mt-3 flex flex-wrap gap-2">
        {asset.isActive && asset.type !== "Pipeline" && asset.clientTag && (
          <Link to={`/assets/${asset.id}/split?add=1`} className="inline-flex min-h-10 items-center rounded-md border border-line bg-panel px-4 text-[15px] font-semibold hover:border-violet hover:text-violet">
            Add part to {asset.clientTag}
          </Link>
        )}
        {asset.isActive && asset.type !== "Pipeline" && (
          <Link to={`/assets/${asset.id}/split`} className="inline-flex min-h-10 items-center rounded-md border border-line bg-panel px-4 text-[15px] font-semibold hover:border-violet hover:text-violet">
            {asset.clientTag ? "Split this part" : "Split equipment"}
          </Link>
        )}
        <Button variant={asset.isActive ? "danger" : "secondary"} busy={setActive.isPending} onClick={toggle}>
          {asset.isActive ? "Deactivate asset" : "Reactivate asset"}
        </Button>
      </div>
      {asset.isActive && asset.type !== "Pipeline" && (
        <p className="mt-2 text-sm text-muted">
          Split: when the client lists it under one tag (e.g. P-101A/B) but each part is worked on separately.
          {asset.clientTag && ` Add part: a new part of ${asset.clientTag} next to the existing ones (it may be called ${asset.clientTag} too); this part stays as it is.`}
        </p>
      )}
    </section>
  );
}

function AssetHistory({ id, type }: { id: string; type: string }) {
  const history = useAssetHistory(id);
  if (history.isPending) return <p className="text-muted">Loading…</p>;
  return <HistoryList entries={history.data ?? []} type={type} />;
}

/** Rating, face and gasket of the line, from the pipe spec list (Admin → Pipe specs). */
function SpecDetails({ spec }: { spec: string | null | undefined }) {
  const specs = usePipeSpecs();
  if (!spec) return null;
  const s = specs.find(spec);
  const rows: [string, string | null | undefined][] = [["Rating", s?.pressureClass], ["Face", s?.flangeType], ["Gasket", s?.gasket]];
  return (
    <section className="mt-3 rounded-lg border border-line bg-panel">
      <header className="border-b border-line px-4 py-2.5">
        <h2 className="text-lg font-semibold">Pipe spec {spec}</h2>
        {!s && <p className="text-sm text-ongoing">Not in the pipe spec list: add it in Admin → Pipe specs to get its rating, face and gasket.</p>}
      </header>
      <dl className="grid gap-x-6 sm:grid-cols-3">
        {rows.map(([label, value]) => (
          <div key={label} className="border-b border-line/70 px-4 py-2.5 last:border-b-0 sm:border-b-0">
            <dt className="text-sm text-muted">{label}</dt>
            <dd className={`mt-0.5 ${value ? "text-text" : "text-muted/60"}`}>{value || "—"}</dd>
          </div>
        ))}
      </dl>
    </section>
  );
}

/** Meaning of the service code (Admin → Line codes). */
function LineMeaning({ service, unitId }: { service: string | null | undefined; unitId: number }) {
  const codes = useLineCodes();
  if (!service) return null;
  return (
    <p className="mt-2 px-1 text-sm text-muted">
      <strong className="text-ink">{service}</strong>: {codes.describe("Service", service, unitId) ?? "not in the line codes"}
    </p>
  );
}
