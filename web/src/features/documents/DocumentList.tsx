import { useState } from "react";
import { ApiError } from "../../api/client";
import { Perm, type AssetProfile, type StoredDocument } from "../../api/types";
import { useSession } from "../../app/session";
import { useToast } from "../../components/Toast";
import { formatDateTime } from "../../components/dates";
import { gatePrefix, isInstrumentationItr } from "../../components/GateStatus";
import { DocumentTypeDialog } from "./DocumentTypeDialog";
import { documentUrl, formatSize, useDeleteDocument, useUnlinkDocument } from "./useDocuments";

const gateText = (gate: number | null, step = "G") => (gate ? `${step}${gate}` : "General");

/**
 * Documents of one asset (optionally one gate), each marked as Signed ITR or Additional. The name opens the file in a new tab
 * (PDF and photos show in the browser); "Download" saves it. Links to other gates or assets are shown so
 * nobody uploads the same certificate twice.
 */
export function DocumentList({ docs, asset, gate, signedItr }: {
  docs: StoredDocument[];
  asset: AssetProfile;
  /** Only documents of this gate (undefined = all of the asset). */
  gate?: number | null;
  /** Only signed ITRs or only additional documents (undefined = both). */
  signedItr?: boolean;
}) {
  const session = useSession();
  const assetId = asset.id;
  // Gates of other assets keep G.
  const step = gatePrefix(asset.type);
  const instrument = isInstrumentationItr(asset.discipline.name);
  const [changing, setChanging] = useState<StoredDocument | null>(null);
  const toast = useToast();
  const unlink = useUnlinkDocument();
  const remove = useDeleteDocument();
  const mine = (d: StoredDocument) => d.links.filter((l) => l.assetId === assetId && (gate === undefined || l.gate === gate) && (signedItr === undefined || l.signedItr === signedItr));
  const shown = docs.filter((d) => mine(d).length > 0);
  if (shown.length === 0) return null;

  async function takeOff(d: StoredDocument) {
    // The signed ITR of an instrument is on its 8 steps: it is taken off all of them (the server does it from any link).
    const whole = instrument && mine(d)[0].signedItr;
    const links = whole ? d.links.filter((l) => l.assetId === assetId) : mine(d);
    const isItr = links.some((l) => l.signedItr);
    const where = whole || gate === undefined ? "this asset" : gateText(gate ?? null, step);
    const last = d.links.length === links.length;
    if (!window.confirm(`Remove "${d.fileName}" from ${where}?${last ? " It is not linked anywhere else, so the document is removed (an administrator can recover the file)." : ""}${isItr ? "\nIt is the signed ITR: its documentation goes back to Pending unless another signed ITR covers it." : "\nThe documentation status does not change."}`)) return;
    try {
      for (const l of whole ? links.slice(0, 1) : links) await unlink.mutateAsync({ documentId: d.id, linkId: l.linkId });
      toast("Document removed");
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not remove it.", "error");
    }
  }

  async function deleteEverywhere(d: StoredDocument) {
    if (!window.confirm(`Delete "${d.fileName}" from every gate and asset it is linked to?\nWhere it is the signed ITR, the documentation goes back to Pending unless another signed ITR covers it.`)) return;
    try {
      await remove.mutateAsync(d.id);
      toast("Document deleted");
    } catch (err) {
      toast(err instanceof ApiError ? err.message : "Could not delete it.", "error");
    }
  }

  return (
    <>
    <ul className="divide-y divide-line/70">
      {shown.map((d) => {
        const isItr = mine(d)[0].signedItr;
        const elsewhere = d.links.filter((l) => !mine(d).includes(l) && !(instrument && isItr && l.assetId === assetId));
        return (
          <li key={d.id} className="flex flex-wrap items-start gap-x-4 gap-y-1 py-2">
            <span className={`mt-0.5 rounded px-1.5 py-0.5 text-xs font-bold ${d.contentType === "application/pdf" ? "bg-hold/10 text-hold" : "bg-violet-soft text-violet"}`}>
              {d.contentType === "application/pdf" ? "PDF" : "PHOTO"}
            </span>
            <span className={`mt-0.5 rounded border px-1.5 py-0.5 text-xs font-bold ${isItr ? "border-done/30 bg-done/12 text-done" : "border-line text-muted"}`}>
              {isItr ? "SIGNED ITR" : "ADDITIONAL"}
            </span>
            <div className="min-w-0 flex-1">
              <a href={documentUrl(d.id)} target="_blank" rel="noopener" className="font-semibold [overflow-wrap:anywhere] text-violet hover:underline">
                {d.fileName}
              </a>
              <p className="text-sm text-muted">
                {formatSize(d.sizeBytes)} · {d.uploadedBy} · {formatDateTime(d.uploadedAtUtc)}
              </p>
              {d.note && <p className="text-sm">{d.note}</p>}
              {elsewhere.length > 0 && (
                <p className="text-sm text-muted">
                  Also for: {elsewhere.map((l) => `${l.assetId === assetId ? "" : `${l.assetTag ?? l.assetCode} `}${gateText(l.gate, l.assetId === assetId ? step : "G")}`).join(" · ")}
                </p>
              )}
            </div>
            <div className="flex items-center gap-3 text-sm font-semibold">
              <a href={documentUrl(d.id, true)} download className="text-violet hover:underline">Download</a>
              {session.can(Perm.documentsUpload) && (asset.isActive || session.can("assets.manage")) && (
                <button type="button" className="text-muted hover:text-violet" onClick={() => setChanging(d)}>Change type</button>
              )}
              {session.can(Perm.documentsUpload) && (
                <button type="button" className="text-muted hover:text-hold" disabled={unlink.isPending} onClick={() => takeOff(d)}>Remove</button>
              )}
              {session.can(Perm.documentsDelete) && elsewhere.length > 0 && (
                <button type="button" className="text-muted hover:text-hold" disabled={remove.isPending} onClick={() => deleteEverywhere(d)}>Delete everywhere</button>
              )}
            </div>
          </li>
        );
      })}
    </ul>
    {changing && <DocumentTypeDialog asset={asset} doc={changing} onClose={() => setChanging(null)} />}
    </>
  );
}
