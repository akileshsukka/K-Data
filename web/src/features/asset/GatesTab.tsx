import { useState } from "react";
import { ApiError } from "../../api/client";
import { Perm, type AssetProfile, type FieldDef, type GateDoc, type Proposals, type StoredDocument } from "../../api/types";
import { useSession } from "../../app/session";
import { Button } from "../../components/Button";
import { SelectInput, TextInput } from "../../components/Field";
import { useInstrumentationSteps } from "../../app/useCatalog";
import { GateStatus, gatePrefix, isInstrumentationItr } from "../../components/GateStatus";
import { useToast } from "../../components/Toast";
import { formatDate, todayDubai } from "../../components/dates";
import { DocumentList } from "../documents/DocumentList";
import { UploadDocumentDialog } from "../documents/UploadDocumentDialog";
import { useAssetDocuments } from "../documents/useDocuments";
import { FieldInput } from "./FieldInput";
import { usePatchAsset, useSetGateDoc } from "./useAsset";

const docLabel: Record<GateDoc["status"], string> = { Pending: "Pending", Received: "Received", NotApplicable: "Not Applicable" };

/**
 * G1–G8 (E1–E8 for E&I items, the 10 named steps of Form Y3 for the instruments that have it) in one place: each gate's status, its details and comments, and next to it whether its
 * formal documentation arrived. A Completed gate always shows its documentation line, except on Form Y3: one signed
 * document covers all its steps, so it is asked for when all of them are closed (the server adds the lines).
 */
export function GatesTab({ asset, fields, options, onProposals }: {
  asset: AssetProfile;
  fields: FieldDef[];
  options: Record<string, string[]>;
  onProposals: (p: Proposals) => void;
}) {
  const session = useSession();
  const documents = useAssetDocuments(asset.id, session.can(Perm.documentsView));
  const itr = isInstrumentationItr(asset.steps);
  const names = useInstrumentationSteps(itr);
  return (
    <ol className="space-y-3">
      {Array.from({ length: asset.steps }, (_, i) => i + 1).map((gate) => (
        <GateRow
          key={gate}
          gate={gate}
          name={itr ? names?.[gate - 1] : undefined}
          asset={asset}
          fields={fields.filter((f) => f.gate === gate)}
          options={options}
          onProposals={onProposals}
          documents={documents.data ?? []}
        />
      ))}
    </ol>
  );
}

function GateRow({ gate, name, asset, fields, options, onProposals, documents }: {
  gate: number;
  /** What the step verifies (Form Y3 only). */
  name?: string;
  asset: AssetProfile;
  fields: FieldDef[];
  options: Record<string, string[]>;
  onProposals: (p: Proposals) => void;
  documents: StoredDocument[];
}) {
  const session = useSession();
  const toast = useToast();
  const patch = usePatchAsset(asset.id);
  const statusField = fields.find((f) => f.key === `G${gate}Status`)!;
  const commentField = fields.find((f) => f.key === `G${gate}Comments`)!;
  const step = `${gatePrefix(asset.type)}${gate}`;
  // The G1/G5/G6 details (bulk liquid drained, mechanical isolation, cleaning method) are process steps: not shown for E&I items.
  const details = asset.type === "ElectricalInstrument" ? [] : fields.filter((f) => f !== statusField && f !== commentField);
  const status = asset.values[statusField.key];
  const doc = asset.gateDocuments.find((d) => d.gate === gate);
  const canEdit = session.can(statusField.permission) && (asset.isActive || session.can("assets.manage"));
  const [editing, setEditing] = useState<Record<string, string> | null>(null);
  const [uploading, setUploading] = useState(false);
  const canUpload = session.can(Perm.documentsUpload) && (asset.isActive || session.can("assets.manage"));
  const gateDocs = documents.filter((d) => d.links.some((l) => l.assetId === asset.id && l.gate === gate));

  async function saveStatus(value: string) {
    try {
      const r = await patch.mutateAsync([{ field: statusField.key, from: status ?? null, to: value || null }]);
      toast(`${step} set to ${value || "empty"}`);
      onProposals(r.proposals);
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not save.", "error");
    }
  }

  async function saveDetails() {
    if (!editing) return;
    const changes = [commentField, ...details]
      .filter((f) => (editing[f.key] ?? "") !== (asset.values[f.key] ?? ""))
      .map((f) => ({ field: f.key, from: asset.values[f.key] ?? null, to: editing[f.key].trim() || null }));
    try {
      if (changes.length > 0) {
        const r = await patch.mutateAsync(changes);
        onProposals(r.proposals);
        toast(`${step} details saved`);
      }
      setEditing(null);
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not save.", "error");
    }
  }

  return (
    <li className="rounded-lg border border-line bg-panel">
      {name && <p className="px-4 pt-3 font-semibold text-ink">{name}</p>}
      <div className="flex flex-wrap items-center gap-3 px-4 py-3">
        <span className="min-w-10 font-display text-2xl font-bold text-ink">{step}</span>
        <div className="min-w-[11rem]">
          {canEdit ? (
            <SelectInput value={status ?? ""} disabled={patch.isPending} onChange={(e) => saveStatus(e.target.value)} aria-label={`${step} status`} className="mt-0">
              <option value="">Not set</option>
              {(options.GateStatus ?? []).map((o) => <option key={o}>{o}</option>)}
            </SelectInput>
          ) : (
            <GateStatus value={status} />
          )}
        </div>
        <DocumentCell asset={asset} gate={gate} doc={doc} completed={status === "Completed" && !isInstrumentationItr(asset.steps)} />
        {canUpload && (
          <Button variant="quiet" onClick={() => setUploading(true)}>Upload document</Button>
        )}
        {canEdit && !editing && (
          <Button variant="quiet" className="ml-auto" onClick={() => setEditing(Object.fromEntries([commentField, ...details].map((f) => [f.key, asset.values[f.key] ?? ""])))}>
            Edit details
          </Button>
        )}
      </div>

      {gate === 7 && !isInstrumentationItr(asset.steps) && status === "Completed" && asset.electricalTest?.required && !asset.electricalTest.complete && (
        <p className="border-t border-line bg-ongoing/8 px-4 py-2 text-sm text-ongoing" role="status">
          {step} is Completed but the electrical test is not complete ({asset.electricalTest.missing.length} required value{asset.electricalTest.missing.length === 1 ? "" : "s"} missing). Record it in the {step} test tab.
        </p>
      )}

      {(editing || details.some((f) => asset.values[f.key]) || asset.values[commentField.key]) && (
        <div className="space-y-3 border-t border-line px-4 py-3">
          {[...details, commentField].map((f) =>
            editing ? (
              <label key={f.key} className="block">
                <span className="text-sm text-muted">{f === commentField ? `${step} Comments` : f.label}</span>
                <FieldInput field={f} value={editing[f.key] ?? ""} onChange={(v) => setEditing({ ...editing, [f.key]: v })} options={options} />
              </label>
            ) : asset.values[f.key] ? (
              <div key={f.key}>
                <span className="text-sm text-muted">{f === commentField ? `${step} Comments` : f.label}</span>
                <p className="whitespace-pre-line">{asset.values[f.key]}</p>
              </div>
            ) : null,
          )}
          {editing && (
            <div className="flex justify-end gap-2">
              <Button variant="secondary" onClick={() => setEditing(null)}>Cancel</Button>
              <Button busy={patch.isPending} onClick={saveDetails}>Save</Button>
            </div>
          )}
        </div>
      )}

      {gateDocs.length > 0 && (
        <div className="border-t border-line px-4 py-2">
          <span className="text-sm text-muted">Signed documents</span>
          <DocumentList docs={gateDocs} assetId={asset.id} gate={gate} step={gatePrefix(asset.type)} />
        </div>
      )}
      {canUpload && <UploadDocumentDialog asset={asset} open={uploading} onClose={() => setUploading(false)} initialGates={[gate]} />}
    </li>
  );
}

function DocumentCell({ asset, gate, doc, completed }: { asset: AssetProfile; gate: number; doc?: GateDoc; completed: boolean }) {
  const session = useSession();
  const toast = useToast();
  const save = useSetGateDoc(asset.id);
  const [form, setForm] = useState<{ status: string; receivedOn: string; reference: string } | null>(null);
  if (!doc && !completed) return null;
  const canEdit = session.can("assets.edit");

  async function submit() {
    if (!form) return;
    try {
      await save.mutateAsync({
        gate,
        status: form.status,
        receivedOn: form.status === "Received" ? form.receivedOn || todayDubai() : null,
        reference: form.reference || null,
        note: doc?.note ?? null,
      });
      toast(`${gatePrefix(asset.type)}${gate} documentation saved`);
      setForm(null);
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not save.", "error");
    }
  }

  if (form) {
    return (
      <div className="flex flex-wrap items-center gap-2">
        <SelectInput value={form.status} onChange={(e) => setForm({ ...form, status: e.target.value })} aria-label="Documentation status" className="mt-0 w-36">
          <option value="Pending">Pending</option>
          <option value="Received">Received</option>
          <option value="NotApplicable">Not Applicable</option>
        </SelectInput>
        {form.status === "Received" && (
          <TextInput type="date" value={form.receivedOn} onChange={(e) => setForm({ ...form, receivedOn: e.target.value })} aria-label="Received on" className="mt-0 w-40" />
        )}
        <TextInput placeholder="Document reference" value={form.reference} onChange={(e) => setForm({ ...form, reference: e.target.value })} aria-label="Document reference" className="mt-0 w-48" />
        <Button busy={save.isPending} onClick={submit}>Save</Button>
        <Button variant="secondary" onClick={() => setForm(null)}>Cancel</Button>
      </div>
    );
  }

  const status = doc?.status ?? "Pending";
  return (
    <button
      type="button"
      disabled={!canEdit}
      onClick={() => setForm({ status, receivedOn: doc?.receivedOn ?? todayDubai(), reference: doc?.reference ?? "" })}
      className={`rounded-md border px-2.5 py-1 text-left text-sm ${status === "Pending" ? "border-ongoing/40 text-ongoing" : "border-line text-muted"} enabled:hover:border-violet`}
    >
      Documentation: <span className="font-semibold">{docLabel[status]}</span>
      {status === "Received" && doc?.receivedOn && ` · ${formatDate(doc.receivedOn)}`}
      {doc?.reference && ` · ${doc.reference}`}
    </button>
  );
}
