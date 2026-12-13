import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api } from "../../api/client";
import type { AssetProfile, EffectiveOn, HistoryEntry, Proposals, Reading } from "../../api/types";

export interface FieldChange {
  field: string;
  from: string | null;
  to: string | null;
}

export const assetKey = (id: string) => ["asset", id] as const;

export function useAsset(id: string) {
  return useQuery({ queryKey: assetKey(id), queryFn: ({ signal }) => api<AssetProfile>(`/api/assets/${id}`, { signal }) });
}

export function useAssetReadings(id: string) {
  return useQuery({ queryKey: ["asset", id, "readings"], queryFn: ({ signal }) => api<Reading[]>(`/api/assets/${id}/readings`, { signal }) });
}

export function useAssetHistory(id: string) {
  return useQuery({ queryKey: ["asset", id, "history"], queryFn: ({ signal }) => api<HistoryEntry[]>(`/api/assets/${id}/history`, { signal }) });
}

/**
 * Any change to an asset refreshes its profile, history, the registers that list it and the unit figures that count it
 * (Preserved, documentation pending, the register opened from a figure, the daily report).
 */
function useAssetMutation<TBody, TResult>(id: string, run: (body: TBody) => Promise<TResult>, pick: (r: TResult) => AssetProfile) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: run,
    onSuccess: (result) => {
      client.setQueryData(assetKey(id), pick(result));
      client.invalidateQueries({ queryKey: ["asset", id, "history"] });
      client.invalidateQueries({ queryKey: ["asset", id, "readings"] });
      client.invalidateQueries({ queryKey: ["asset", id, "effective-on"] });
      client.invalidateQueries({ queryKey: ["register"] });
      client.invalidateQueries({ queryKey: ["unit-summary"] });
      client.invalidateQueries({ queryKey: ["dashboard"] });
      client.invalidateQueries({ queryKey: ["dashboard-card"] });
      client.invalidateQueries({ queryKey: ["daily-report"] });
    },
  });
}

/** Effective on: the daily report day of the gate changes the asset had today. Only for roles with assets.effectiveOn. */
export function useEffectiveOn(id: string, enabled: boolean) {
  return useQuery({
    queryKey: ["asset", id, "effective-on"],
    queryFn: ({ signal }) => api<EffectiveOn>(`/api/assets/${id}/effective-on`, { signal }),
    enabled,
  });
}

export function useSetEffectiveOn(id: string) {
  const client = useQueryClient();
  return useMutation({
    mutationFn: (day: "Today" | "Yesterday") => api<EffectiveOn>(`/api/assets/${id}/effective-on`, { method: "PUT", body: { day } }),
    onSuccess: (result) => {
      client.setQueryData(["asset", id, "effective-on"], result);
      client.invalidateQueries({ queryKey: ["asset", id, "history"] });
      client.invalidateQueries({ queryKey: ["dashboard"] });
      client.invalidateQueries({ queryKey: ["daily-report"] });
    },
  });
}

export function usePatchAsset(id: string) {
  return useAssetMutation(
    id,
    (changes: FieldChange[]) => api<{ asset: AssetProfile; proposals: Proposals }>(`/api/assets/${id}`, { method: "PATCH", body: { changes } }),
    (r) => r.asset,
  );
}

export function useSetCurrentGate(id: string) {
  return useAssetMutation(
    id,
    (body: { value: string; expected: string }) => api<AssetProfile>(`/api/assets/${id}/current-gate`, { method: "POST", body }),
    (r) => r,
  );
}

export function useMarkPreserved(id: string) {
  return useAssetMutation(
    id,
    (preservedOn: string | null) => api<AssetProfile>(`/api/assets/${id}/preserved`, { method: "POST", body: { preservedOn } }),
    (r) => r,
  );
}

export function useSaveElectricalTest(id: string) {
  return useAssetMutation(
    id,
    (body: { required: boolean; testedOn: string | null; values: Record<string, number | null>; expected: string | null; tera: string[] }) =>
      api<AssetProfile>(`/api/assets/${id}/electrical-test`, { method: "PUT", body }),
    (r) => r,
  );
}

export function useSetGateDoc(id: string) {
  return useAssetMutation(
    id,
    ({ gate, ...body }: { gate: number; status: string; receivedOn: string | null; reference: string | null; note: string | null }) =>
      api<AssetProfile>(`/api/assets/${id}/gates/${gate}/documentation`, { method: "PUT", body }),
    (r) => r,
  );
}

export function useAddReadings(id: string) {
  return useAssetMutation(
    id,
    (body: { measuredAtUtc: string; note: string | null; values: { measurementTypeId: number; value: number }[] }) =>
      api<{ saved: number; proposals: Proposals; asset: AssetProfile }>(`/api/assets/${id}/readings`, { method: "POST", body }),
    (r) => r.asset,
  );
}

/** Correction of a reading (date and/or value) by a role with readings.correct; the reason stays in the history. */
export function useCorrectReading(id: string) {
  return useAssetMutation(
    id,
    ({ readingId, ...body }: { readingId: number; measuredAtUtc: string; value: number; reason: string; expected: { measuredAtUtc: string; value: number } }) =>
      api<AssetProfile>(`/api/assets/${id}/readings/${readingId}`, { method: "PUT", body }),
    (r) => r,
  );
}

/** Removal of a reading entered by mistake (readings.correct); the reading and the reason stay in the history. */
export function useRemoveReading(id: string) {
  return useAssetMutation(
    id,
    ({ readingId, ...body }: { readingId: number; reason: string; expected: { measuredAtUtc: string; value: number } }) =>
      api<AssetProfile>(`/api/assets/${id}/readings/${readingId}/remove`, { method: "POST", body }),
    (r) => r,
  );
}

export function useSetActive(id: string) {
  return useAssetMutation(id, (active: boolean) => api<AssetProfile>(`/api/assets/${id}/active?active=${active}`, { method: "POST" }), (r) => r);
}

/** Hold / N/A dashboard category of the asset. Expected = the category id the user saw (conflict check). */
export function useSetCategory(id: string) {
  return useAssetMutation(
    id,
    (body: { categoryId: number | null; expected: number | null }) =>
      api<AssetProfile>(`/api/assets/${id}/dashboard-category`, { method: "PUT", body }),
    (r) => r,
  );
}
