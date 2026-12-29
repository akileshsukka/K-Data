import { useState } from "react";
import { ApiError } from "../../api/client";
import type { AssetProfile, StoredDocument } from "../../api/types";
import { Button } from "../../components/Button";
import { Dialog } from "../../components/Dialog";
import { gatePrefix, isInstrumentationItr } from "../../components/GateStatus";
import { useToast } from "../../components/Toast";
import { GatePicker } from "./GatePicker";
import { useSetDocumentType } from "./useDocuments";

/** Corrects what a document is for this asset: its signed ITR (documentation Received) or an additional document. */
export function DocumentTypeDialog({ asset, doc, onClose }: { asset: AssetProfile; doc: StoredDocument; onClose: () => void }) {
  const toast = useToast();
  const save = useSetDocumentType();
  const mine = doc.links.filter((l) => l.assetId === asset.id);
  const isItr = mine.some((l) => l.signedItr);
  const instrument = isInstrumentationItr(asset.discipline.name);
  const [gates, setGates] = useState<number[]>(mine.flatMap((l) => (l.gate ? [l.gate] : [])));
  const [error, setError] = useState<string | null>(null);

  async function submit() {
    if (!isItr && !instrument && gates.length === 0) { setError("Choose the gates the signed ITR covers."); return; }
    try {
      await save.mutateAsync({ documentId: doc.id, assetId: asset.id, signedItr: !isItr, gates: isItr || instrument ? [] : gates });
      toast(isItr ? "Changed to additional document" : "Changed to signed ITR");
      onClose();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Could not change the type.");
    }
  }

  return (
    <Dialog open title={isItr ? "Change to additional document" : "Change to signed ITR"} onClose={onClose}>
      <div className="space-y-4">
        <p className="font-semibold [overflow-wrap:anywhere]">{doc.fileName}</p>
        {isItr ? (
          <p>The file stays on {asset.values.Tag ?? asset.code}, but it no longer counts as its signed ITR: the documentation it covered goes back to Pending unless another signed ITR covers it.</p>
        ) : instrument ? (
          <p>The signed ITR of an instrument covers its 8 steps: the documentation of E1–E8 is marked as Received.</p>
        ) : (
          <fieldset>
            <legend className="text-sm font-semibold text-ink">Gates it covers</legend>
            <GatePicker step={gatePrefix(asset.type)} value={gates} onChange={setGates} />
            <p className="mt-1 text-sm text-muted">Each selected gate is marked as documentation Received.</p>
          </fieldset>
        )}
        {error && <p className="text-sm text-hold" role="alert">{error}</p>}
        <div className="flex justify-end gap-2">
          <Button variant="secondary" onClick={onClose}>Cancel</Button>
          <Button busy={save.isPending} onClick={submit}>Change type</Button>
        </div>
      </div>
    </Dialog>
  );
}
