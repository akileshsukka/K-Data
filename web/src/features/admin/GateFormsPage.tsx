import { useEffect, useRef, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api, download, upload } from "../../api/client";
import type { GateFormPlantSetting, GateFormTemplateSlot, GateFormTemplateVersion, GateFormUnitSetting, RecordNoCode, RecordNoSettings } from "../../api/types";
import { Button } from "../../components/Button";
import { TextInput } from "../../components/Field";
import { PageHeader } from "../../components/PageHeader";
import { formatDateTime } from "../../components/dates";
import { useToast } from "../../components/Toast";
import { AdminTabs } from "./AdminTabs";

const kindLabel = {
  Mechanical: "Mechanical (G1–G8) · Equipment and Pipeline registers",
  Electrical: "Electrical (E1–E8) · E&I register, motors and the instruments of the units without Form Y3",
  ShaftRotation: "Shaft rotation ITR (Form SR1) · Equipment register, disciplines with shaft rotation",
  Instrumentation: "Instrumentation ITR (Form Y3, E1–E10) · E&I register, instruments of the units shown",
} as const;

const markers: [string, string][] = [
  ["{{UNIT}}", "Unit number (header)"],
  ["{{SOURCE}}", "Source document of the unit (below)"],
  ["{{RECORD_NO}}", "Record No."],
  ["{{DATE}}", "Date, 25/11/2026"],
  ["{{SECTION}}", "Tag or line number (required)"],
  ["{{WORKPACK}}", "Work pack / P&ID rev."],
  ["{{DESCRIPTION}}", "Tag description (from the asset)"],
  ["{{DOCUMENTS_NO}}", "Documents number of the unit (below) · electrical and instrumentation forms only"],
  ["{{TAG}}", "Tag number (required) · shaft rotation ITR only"],
  ["{{PROJECT_NO}}", "Project number of the plant (below) · shaft rotation ITR only"],
  ["{{LOCATION}}", "Plant and unit, Habshan 5 / Unit 541 · shaft rotation ITR only"],
];

/** Printable gate forms: values of each unit and the Word templates of each plant (versions, sample, built-in). */
export function GateFormsPage() {
  const settings = useQuery({ queryKey: ["gate-form-settings"], queryFn: ({ signal }) => api<GateFormUnitSetting[]>("/api/gate-forms/settings", { signal }) });
  const templates = useQuery({ queryKey: ["gate-form-templates"], queryFn: ({ signal }) => api<GateFormTemplateSlot[]>("/api/gate-forms/templates", { signal }) });
  // The client's Form Y3 has no documents number: its box appears once a template with that field is uploaded.
  const instrumentDocs = templates.data?.some((t) => t.kind === "Instrumentation" && [t.fields, ...t.versions.map((v) => v.fields)].some((f) => f.includes("DOCUMENTS_NO"))) ?? false;
  const plants = useQuery({ queryKey: ["gate-form-plants"], queryFn: ({ signal }) => api<GateFormPlantSetting[]>("/api/gate-forms/plants", { signal }) });

  return (
    <div>
      <AdminTabs />
      <PageHeader title="Gate forms" description="Printable section acceptance gate forms and shaft rotation ITRs (Word), generated from the registers with one page per selected asset." />

      <section className="mt-6 rounded-lg border border-line bg-panel">
        <h2 className="px-5 pt-5 text-xl font-semibold">Values of each plant</h2>
        <p className="px-5 pt-1 text-muted">Printed on the shaft rotation ITR of every equipment of the plant. Left empty, it prints blank after a warning.</p>
        <div className="mt-3 overflow-x-auto">
          <table className="w-full min-w-[36rem] text-left">
            <thead className="text-sm text-muted">
              <tr>{["Plant", "Project No.", ""].map((h) => <th key={h} className="border-y border-line px-4 py-2.5 font-semibold">{h}</th>)}</tr>
            </thead>
            <tbody>{plants.data?.map((p) => <PlantRow key={p.plantId} p={p} />)}</tbody>
          </table>
        </div>
      </section>

      <section className="mt-6 rounded-lg border border-line bg-panel">
        <h2 className="px-5 pt-5 text-xl font-semibold">Values of each unit</h2>
        <p className="px-5 pt-1 text-muted">Printed on every form of the unit. The mechanical source is also the DNV doc. of the shaft rotation ITR. The electrical and instrumentation sources left empty use the mechanical one (the same source document). The instrumentation source is only for the units whose instruments have Form Y3 (10 steps). The documents number is the same for every motor of the unit. A unit without a source or documents number can still print its forms, with them left empty, after a warning.</p>
        <div className="mt-3 overflow-x-auto">
          <table className="w-full min-w-[64rem] text-left">
            <thead className="text-sm text-muted">
              <tr>{["Unit", "Source – mechanical form", "Source – electrical form (empty: the mechanical one)", "Documents number – electrical form", "Source – instrumentation ITR (empty: the mechanical one)", ...(instrumentDocs ? ["Documents number – instrumentation ITR"] : []), ""].map((h) => <th key={h} className="border-y border-line px-4 py-2.5 font-semibold">{h}</th>)}</tr>
            </thead>
            <tbody>{settings.data?.map((s) => <SettingRow key={s.unitId} s={s} instrumentDocs={instrumentDocs} />)}</tbody>
          </table>
        </div>
      </section>

      <RecordNumbersSection />

      <section className="mt-6 rounded-lg border border-line bg-panel p-5">
        <h2 className="text-xl font-semibold">Templates</h2>
        <p className="mt-1 max-w-4xl text-muted">
          A template is the client's Word form with markers where the app writes the values; everything else (fonts, colours, tables, logo) is printed as it is.
          To change one, download the template in use, edit it in Word, keep the markers and upload it. It is checked and kept as a new version:
          download its sample, then activate it. Headers and footers can only hold <code>{"{{UNIT}}"}</code>, <code>{"{{SOURCE}}"}</code>, on the electrical and instrumentation forms <code>{"{{DOCUMENTS_NO}}"}</code>
          and on the shaft rotation ITR <code>{"{{PROJECT_NO}}"}</code> and <code>{"{{LOCATION}}"}</code>.
        </p>
        <dl className="mt-3 grid max-w-3xl grid-cols-[auto_1fr] gap-x-4 gap-y-0.5 text-sm">
          {markers.map(([m, d]) => <div key={m} className="contents"><dt><code>{m}</code></dt><dd className="text-muted">{d}</dd></div>)}
        </dl>
        <div className="mt-5 space-y-4">{templates.data?.map((t) => <TemplateSlot key={`${t.plantId}-${t.kind}`} t={t} />)}</div>
      </section>
    </div>
  );
}

const registerLabel: Record<string, string> = { Equipment: "Equipment", Pipeline: "Pipeline", ElectricalInstrument: "E&I" };

/** Record No. (ITR) of the forms: code of each discipline and where each counter is. */
function RecordNumbersSection() {
  const data = useQuery({ queryKey: ["record-numbers"], queryFn: ({ signal }) => api<RecordNoSettings>("/api/gate-forms/record-numbers", { signal }) });
  return (
    <section className="mt-6 rounded-lg border border-line bg-panel p-5">
      <h2 className="text-xl font-semibold">Record No. (ITR)</h2>
      <p className="mt-1 max-w-4xl text-muted">
        An asset printed with the Record No. empty gets the next one of its discipline and unit: <code>ITR-541-STAT-001</code>, <code>ITR-541-STAT-002</code>…
        Reprints keep it. It can always be typed by hand in the form dialog (with “Save without printing” for forms made outside the app);
        a typed number above the counter moves the counter up. A discipline without a code has its Record No. typed by hand.
      </p>
      <p className="mt-2 max-w-4xl text-muted">
        The shaft rotation ITR has its own code, of the form and not of the discipline, so a rotating equipment keeps its gate form number (RTM) and its
        SR1 number (ROT) apart. Each rotation prints the ITR No. with its number after it: <code>ITR-541-ROT-001-01</code>, <code>-02</code>…
        Tick <span className="font-semibold text-ink">Shaft rotation</span> for the disciplines whose equipment has it.
      </p>
      {data.data && <RotationCode code={data.data.shaftRotationCode} />}
      <div className="mt-4 grid gap-6 lg:grid-cols-2">
        <table className="w-full text-left">
          <thead className="text-sm text-muted">
            <tr>{["Discipline", "Register", "Code", "Shaft rotation", ""].map((h) => <th key={h} className="border-b border-line py-2 pr-3 font-semibold">{h}</th>)}</tr>
          </thead>
          <tbody>{data.data?.codes.map((c) => <CodeRow key={c.disciplineId} c={c} />)}</tbody>
        </table>
        <div>
          <table className="w-full text-left">
            <thead className="text-sm text-muted">
              <tr>{["Unit", "Code", "Last used", "Next"].map((h) => <th key={h} className="border-b border-line py-2 pr-3 font-semibold">{h}</th>)}</tr>
            </thead>
            <tbody>
              {data.data?.counters.map((c) => (
                <tr key={`${c.code}-${c.unitNumber}`} className="border-b border-line last:border-0">
                  <td className="py-2 pr-3">{c.unitNumber}</td>
                  <td className="py-2 pr-3">{c.code}</td>
                  <td className="py-2 pr-3">{String(c.lastNumber).padStart(3, "0")}</td>
                  <td className="py-2 pr-3 font-semibold text-ink">{c.next}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data.data?.counters.length === 0 && <p className="mt-2 text-muted">No Record No. given yet: each code and unit starts at 001.</p>}
        </div>
      </div>
    </section>
  );
}

function CodeRow({ c }: { c: RecordNoCode }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const [code, setCode] = useState(c.code ?? "");
  const [rotation, setRotation] = useState(c.hasShaftRotation);
  useEffect(() => {
    setCode(c.code ?? "");
    setRotation(c.hasShaftRotation);
  }, [c]);
  const save = useMutation({
    mutationFn: () => api<RecordNoCode>(`/api/gate-forms/record-numbers/disciplines/${c.disciplineId}`, { method: "PUT", body: { code, hasShaftRotation: rotation } }),
    onSuccess: () => { queryClient.invalidateQueries({ queryKey: ["record-numbers"] }); toast(`${c.discipline} saved`); },
    onError: (e) => toast(e.message, "error"),
  });
  return (
    <tr className="border-b border-line last:border-0">
      <td className="py-2 pr-3 font-semibold text-ink">{c.discipline}</td>
      <td className="py-2 pr-3 text-muted">{registerLabel[c.register] ?? c.register}</td>
      <td className="py-2 pr-3"><TextInput value={code} className="w-28 uppercase" maxLength={10} placeholder="By hand" onChange={(e) => setCode(e.target.value.toUpperCase())} /></td>
      <td className="py-2 pr-3">
        {c.register === "Equipment" && (
          <input type="checkbox" checked={rotation} onChange={(e) => setRotation(e.target.checked)} aria-label={`${c.discipline} has the shaft rotation ITR`}
            title="Its equipment has the shaft rotation ITR (Form SR1)" />
        )}
      </td>
      <td className="py-2 text-right"><Button variant="secondary" busy={save.isPending} disabled={code.trim() === (c.code ?? "") && rotation === c.hasShaftRotation} onClick={() => save.mutate()}>Save</Button></td>
    </tr>
  );
}

/** Code of the shaft rotation ITR (ROT). */
function RotationCode({ code: saved }: { code: string | null }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const [code, setCode] = useState(saved ?? "");
  useEffect(() => setCode(saved ?? ""), [saved]);
  const save = useMutation({
    mutationFn: () => api<{ code: string | null }>("/api/gate-forms/record-numbers/shaft-rotation", { method: "PUT", body: { code } }),
    onSuccess: () => { queryClient.invalidateQueries({ queryKey: ["record-numbers"] }); toast("Shaft rotation ITR code saved"); },
    onError: (e) => toast(e.message, "error"),
  });
  return (
    <div className="mt-3 flex flex-wrap items-end gap-2">
      <label className="block">
        <span className="text-sm font-semibold text-ink">Shaft rotation ITR code</span>
        <TextInput value={code} className="w-28 uppercase" maxLength={10} placeholder="By hand" onChange={(e) => setCode(e.target.value.toUpperCase())} />
      </label>
      <Button variant="secondary" busy={save.isPending} disabled={code.trim() === (saved ?? "")} onClick={() => save.mutate()}>Save</Button>
    </div>
  );
}

function PlantRow({ p }: { p: GateFormPlantSetting }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const [projectNo, setProjectNo] = useState(p.projectNo ?? "");
  useEffect(() => setProjectNo(p.projectNo ?? ""), [p]);
  const save = useMutation({
    mutationFn: () => api<GateFormPlantSetting>(`/api/gate-forms/plants/${p.plantId}`, { method: "PUT", body: { projectNo } }),
    onSuccess: () => { queryClient.invalidateQueries({ queryKey: ["gate-form-plants"] }); toast(`${p.plantName} saved`); },
    onError: (e) => toast(e.message, "error"),
  });
  return (
    <tr className="border-b border-line last:border-0">
      <td className="px-4 py-2.5 font-semibold text-ink">{p.plantName}</td>
      <td className="px-4 py-2.5"><TextInput value={projectNo} placeholder="Not set" maxLength={50} onChange={(e) => setProjectNo(e.target.value)} /></td>
      <td className="px-4 py-2.5 text-right"><Button variant="secondary" busy={save.isPending} disabled={projectNo.trim() === (p.projectNo ?? "")} onClick={() => save.mutate()}>Save</Button></td>
    </tr>
  );
}

const unitValues = (s: GateFormUnitSetting) => ({
  mechanicalSource: s.mechanicalSource ?? "",
  electricalSource: s.electricalSource ?? "",
  electricalDocumentsNo: s.electricalDocumentsNo ?? "",
  instrumentationSource: s.instrumentationSource ?? "",
  instrumentationDocumentsNo: s.instrumentationDocumentsNo ?? "",
});

function SettingRow({ s, instrumentDocs }: { s: GateFormUnitSetting; instrumentDocs: boolean }) {
  const toast = useToast();
  const queryClient = useQueryClient();
  const initial = unitValues(s);
  const [v, setV] = useState(initial);
  useEffect(() => setV(unitValues(s)), [s]);
  const dirty = (Object.keys(initial) as (keyof typeof initial)[]).some((k) => v[k] !== initial[k]);
  const save = useMutation({
    mutationFn: () => api<GateFormUnitSetting>(`/api/gate-forms/settings/${s.unitId}`, { method: "PUT", body: v }),
    onSuccess: () => { queryClient.invalidateQueries({ queryKey: ["gate-form-settings"] }); toast(`${s.unitName} saved`); },
    onError: (e) => toast(e.message, "error"),
  });
  return (
    <tr className="border-b border-line last:border-0">
      <td className="px-4 py-2.5"><span className="font-semibold text-ink">{s.unitName}</span><span className="block text-sm text-muted">{s.plantName}</span></td>
      <td className="px-4 py-2.5"><TextInput value={v.mechanicalSource} placeholder="Not set" onChange={(e) => setV({ ...v, mechanicalSource: e.target.value })} /></td>
      <td className="px-4 py-2.5"><TextInput value={v.electricalSource} placeholder={v.mechanicalSource.trim() ? `Mechanical: ${v.mechanicalSource.trim()}` : "Not set"} title="Left empty, the electrical form prints the mechanical source" onChange={(e) => setV({ ...v, electricalSource: e.target.value })} /></td>
      <td className="px-4 py-2.5"><TextInput value={v.electricalDocumentsNo} placeholder="Not set" title="Printed on every electrical form of the unit; the mechanical form has no documents number" onChange={(e) => setV({ ...v, electricalDocumentsNo: e.target.value })} /></td>
      <td className="px-4 py-2.5">
        {s.hasInstrumentationItr
          ? <TextInput value={v.instrumentationSource} placeholder={v.mechanicalSource.trim() ? `Mechanical: ${v.mechanicalSource.trim()}` : "Not set"} title="Left empty, the instrumentation ITR prints the mechanical source" onChange={(e) => setV({ ...v, instrumentationSource: e.target.value })} />
          : <span className="text-sm text-muted" title="The instruments of this unit have 8 steps and no Form Y3">—</span>}
      </td>
      {instrumentDocs && (
        <td className="px-4 py-2.5">
          {s.hasInstrumentationItr && <TextInput value={v.instrumentationDocumentsNo} placeholder="Not set" onChange={(e) => setV({ ...v, instrumentationDocumentsNo: e.target.value })} />}
        </td>
      )}
      <td className="px-4 py-2.5 text-right"><Button variant="secondary" busy={save.isPending} disabled={!dirty} onClick={() => save.mutate()}>Save</Button></td>
    </tr>
  );
}

function TemplateSlot({ t }: { t: GateFormTemplateSlot }) {
  const input = useRef<HTMLInputElement>(null);
  const toast = useToast();
  const queryClient = useQueryClient();
  const [notes, setNotes] = useState<string[]>([]);
  const base = `/api/gate-forms/templates/${t.plantId}/${t.kind}`;
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["gate-form-templates"] });
  const fail = (e: Error) => toast(e.message, "error");

  const send = useMutation({
    mutationFn: (file: File) => upload<{ version: GateFormTemplateVersion; notes: string[] }>(base, file),
    onSuccess: (r) => { refresh(); setNotes(r.notes); toast(`${r.version.fileName} checked and kept. Download its sample, then activate it.`); },
    onError: fail,
  });
  const action = useMutation({
    mutationFn: ({ path, method = "POST" }: { path: string; method?: string }) => api<void>(`${base}${path}`, { method }),
    onSuccess: () => { refresh(); setNotes([]); },
    onError: fail,
  });
  const get = (path: string) => download(`${base}${path}`).catch(fail);

  return (
    <div className="rounded-md border border-line p-4">
      <div className="flex flex-wrap items-start gap-3">
        <div className="min-w-0 flex-1">
          <h3 className="font-semibold text-ink">{t.plantName} <span className="font-normal text-muted">· units {t.units}</span></h3>
          <p className="text-sm text-muted">{kindLabel[t.kind]}</p>
          <p className="mt-1">
            In use: <button type="button" className="font-semibold text-violet hover:underline" onClick={() => get("/file")}>{t.fileName}</button>
            {t.isBuiltIn && <span className="text-muted"> (built-in)</span>}
            <span className="block text-sm text-muted">Fields: {t.fields.join(", ")}</span>
          </p>
        </div>
        <Button variant="secondary" onClick={() => get("/sample")}>Sample</Button>
        <Button variant="secondary" busy={send.isPending} onClick={() => input.current?.click()}>Upload new version</Button>
        {!t.isBuiltIn && (
          <Button variant="secondary" disabled={action.isPending} onClick={() => window.confirm("Go back to the built-in template? The uploaded versions stay in the list.") && action.mutate({ path: "/built-in" })}>
            Use built-in
          </Button>
        )}
        <input ref={input} type="file" accept=".docx" className="hidden" onChange={(e) => { const f = e.target.files?.[0]; if (f) send.mutate(f); e.target.value = ""; }} />
      </div>
      {notes.length > 0 && (
        <ul className="mt-3 list-disc space-y-1 pl-5 text-sm text-ongoing">{notes.map((n) => <li key={n}>{n}</li>)}</ul>
      )}
      {t.versions.length > 0 && (
        <table className="mt-3 w-full text-left text-sm">
          <tbody>
            {t.versions.map((v) => (
              <tr key={v.id} className="border-t border-line">
                <td className="py-2 pr-3">
                  <button type="button" className="font-semibold text-violet hover:underline" onClick={() => get(`/file?version=${v.id}`)}>{v.fileName}</button>
                  {v.isActive && <span className="ml-2 rounded bg-violet px-1.5 py-0.5 text-xs font-semibold text-white">In use</span>}
                  <span className="block text-muted">{formatDateTime(v.uploadedAtUtc)} by {v.uploadedBy} · {v.fields.join(", ")}</span>
                </td>
                <td className="py-2 text-right whitespace-nowrap">
                  <Button variant="quiet" onClick={() => get(`/sample?version=${v.id}`)}>Sample</Button>
                  {!v.isActive && (
                    <>
                      <Button variant="quiet" disabled={action.isPending} onClick={() => action.mutate({ path: `/versions/${v.id}/activate` })}>Activate</Button>
                      <Button variant="quiet" disabled={action.isPending} onClick={() => window.confirm(`Delete ${v.fileName}?`) && action.mutate({ path: `/versions/${v.id}`, method: "DELETE" })}>Delete</Button>
                    </>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </div>
  );
}
