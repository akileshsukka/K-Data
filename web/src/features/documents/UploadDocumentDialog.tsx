import { useState } from "react";
import { ApiError } from "../../api/client";
import type { AssetProfile, SearchHit } from "../../api/types";
import { AssetSearch } from "../../components/AssetSearch";
import { Button } from "../../components/Button";
import { gatePrefix, isInstrumentationItr } from "../../components/GateStatus";
import { Dialog } from "../../components/Dialog";
import { GatePicker } from "./GatePicker";
import { Field, TextInput } from "../../components/Field";
import { useToast } from "../../components/Toast";
import { MAX_FILE_MB, formatSize, useUploadDocument, type UploadInput } from "./useDocuments";

const ACCEPT = "application/pdf,.pdf,image/jpeg,image/png,image/heic,image/heif,image/webp,.jpg,.jpeg,.png,.heic,.heif,.webp";

/**
 * Upload a PDF or a photo: the signed ITR, which marks its gates as Received (an instrument: its 8 steps), or an
 * additional document, which never changes the documentation. Nothing is chosen beforehand, so nobody marks a gate by
 * mistake. It can also be for other assets (same gates).
 */
export function UploadDocumentDialog({ asset, open, onClose, initialGates = [] }: {
  asset: AssetProfile;
  open: boolean;
  onClose: () => void;
  initialGates?: number[];
}) {
  return (
    <Dialog open={open} title="Upload document" onClose={onClose}>
      {/* Mounted only while open, so every opening starts clean with the gate it was opened from. */}
      {open && <UploadForm asset={asset} initialGates={initialGates} onClose={onClose} />}
    </Dialog>
  );
}

function UploadForm({ asset, initialGates, onClose }: { asset: AssetProfile; initialGates: number[]; onClose: () => void }) {
  const toast = useToast();
  const upload = useUploadDocument();
  const [file, setFile] = useState<File | null>(null);
  const [gates, setGates] = useState<number[]>(initialGates);
  const [signedItr, setSignedItr] = useState<boolean | null>(null);
  const instrument = isInstrumentationItr(asset.discipline.name);
  const step = gatePrefix(asset.type);
  // The signed ITR of an instrument is one for its 8 steps.
  const whole = instrument && signedItr === true;
  const [others, setOthers] = useState<SearchHit[]>([]);
  const [note, setNote] = useState("");
  const [error, setError] = useState<string | null>(null);

  function pickFile(f: File | null) {
    setError(null);
    if (f && f.size > MAX_FILE_MB * 1024 * 1024) {
      setError(`The file is ${formatSize(f.size)}; the limit is ${MAX_FILE_MB} MB.`);
      setFile(null);
      return;
    }
    setFile(f);
  }

  async function submit() {
    if (!file) { setError("Choose a PDF or a photo."); return; }
    if (signedItr === null) { setError("Choose if it is the signed ITR or an additional document."); return; }
    if (signedItr && !whole && gates.length === 0) { setError("Choose the gates the signed ITR covers."); return; }
    const targets = [asset.id, ...others.map((o) => o.id)];
    const links = targets.flatMap((assetId): UploadInput["links"] =>
      gates.length && !whole ? gates.map((gate) => ({ assetId, gate, signedItr })) : [{ assetId, gate: null, signedItr }]);
    try {
      await upload.mutateAsync({ file, note: note.trim() || null, links });
      toast(signedItr ? `Uploaded. ${whole ? "E1–E8" : gates.map((g) => `${step}${g}`).join(", ")} documentation marked as Received.` : "Uploaded.");
      onClose();
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Could not upload the file.");
    }
  }

  return (
    <div className="space-y-4">
      <Field label="File" hint={`PDF or photo (JPG, PNG, HEIC), up to ${MAX_FILE_MB} MB. On a phone you can take the photo directly.`}>
        <input
          type="file"
          accept={ACCEPT}
          onChange={(e) => pickFile(e.target.files?.[0] ?? null)}
          className="mt-1 block w-full text-[15px] file:mr-3 file:min-h-10 file:rounded-md file:border file:border-line file:bg-panel file:px-4 file:font-semibold file:text-ink hover:file:border-violet"
        />
      </Field>

      <fieldset>
        <legend className="text-sm font-semibold text-ink">What is it?</legend>
        <div className="mt-1 grid gap-2 sm:grid-cols-2">
          {([
            [true, "Signed ITR", instrument ? "The signed form. Marks E1–E8 as documentation Received." : "The signed form. Marks its gates as documentation Received."],
            [false, "Additional document", "Photo, certificate, data sheet… Does not change the documentation status."],
          ] as const).map(([value, title, detail]) => (
            <label key={title} className={`flex cursor-pointer gap-2 rounded-md border px-3 py-2 ${signedItr === value ? "border-violet bg-violet-soft" : "border-line hover:border-violet"}`}>
              <input type="radio" name="document-type" className="mt-1 accent-violet" checked={signedItr === value} onChange={() => { setError(null); setSignedItr(value); }} />
              <span><span className="font-semibold text-ink">{title}</span><span className="block text-sm text-muted">{detail}</span></span>
            </label>
          ))}
        </div>
      </fieldset>

      {signedItr !== null && !whole && (
        <fieldset>
          <legend className="text-sm font-semibold text-ink">Gates of {asset.values.Tag ?? asset.code} {signedItr ? "it covers" : "it is about (optional)"}</legend>
          <GatePicker step={step} value={gates} onChange={setGates} />
          <p className="mt-1 text-sm text-muted">
            {signedItr ? "Each selected gate is marked as documentation Received (you can change it afterwards)."
              : gates.length ? "It is shown in the selected gates; their documentation status does not change." : "No gate selected: a general document of the asset."}
          </p>
        </fieldset>
      )}

      <div>
        <span className="text-sm font-semibold text-ink">Also covers other equipment (optional)</span>
        <div className="mt-1">
          <AssetSearch
            placeholder="Add another tag covered by this document"
            excludeIds={new Set([asset.id, ...others.map((o) => o.id)])}
            onPick={(h) => setOthers((cur) => [...cur, h])}
          />
        </div>
        {others.length > 0 && (
          <ul className="mt-2 flex flex-wrap gap-1.5">
            {others.map((o) => (
              <li key={o.id} className="inline-flex items-center gap-1 rounded-md border border-line px-2 py-1 text-sm">
                {o.tag ?? o.code}
                <button type="button" aria-label={`Remove ${o.tag ?? o.code}`} className="px-1 text-muted hover:text-hold" onClick={() => setOthers((cur) => cur.filter((x) => x.id !== o.id))}>×</button>
              </li>
            ))}
          </ul>
        )}
        {others.length > 0 && <p className="mt-1 text-sm text-muted">{whole ? "Only other instruments: their E1–E8 are marked as Received too." : "They get the same type and gates."}</p>}
      </div>

      <Field label="Note (optional)">
        <TextInput value={note} maxLength={1000} onChange={(e) => setNote(e.target.value)} placeholder="e.g. Signed by the client representative" />
      </Field>

      {error && <p className="text-sm text-hold" role="alert">{error}</p>}

      <div className="flex justify-end gap-2">
        <Button variant="secondary" onClick={onClose}>Cancel</Button>
        <Button busy={upload.isPending} disabled={!file} onClick={submit}>Upload</Button>
      </div>
    </div>
  );
}
