import { useMemo } from "react";
import { useQuery } from "@tanstack/react-query";
import { api } from "../api/client";
import type { AssetType, CustomField, ElectricalBlock, Discipline, FieldDef, LineCode, LineCodeKind, Measurement, OptionSet, PipeSpec, Plant, Unit } from "../api/types";

const LONG = 30 * 60_000;

export function usePlants() {
  return useQuery({ queryKey: ["catalog", "plants"], queryFn: ({ signal }) => api<Plant[]>("/api/catalog/plants", { signal }), staleTime: LONG });
}

export function useFields() {
  return useQuery({ queryKey: ["catalog", "fields"], queryFn: ({ signal }) => api<FieldDef[]>("/api/catalog/fields", { signal }), staleTime: Infinity });
}

export function useOptions() {
  return useQuery({
    queryKey: ["catalog", "options"],
    queryFn: ({ signal }) => api<OptionSet[]>("/api/catalog/options", { signal }),
    staleTime: LONG,
    select: (sets) => Object.fromEntries(sets.map((s) => [s.key, s.values])) as Record<string, string[]>,
  });
}

export function useDisciplines() {
  return useQuery({ queryKey: ["catalog", "disciplines"], queryFn: ({ signal }) => api<Discipline[]>("/api/catalog/disciplines", { signal }), staleTime: LONG });
}

export function useMeasurements() {
  return useQuery({ queryKey: ["catalog", "measurements"], queryFn: ({ signal }) => api<Measurement[]>("/api/catalog/measurements", { signal }), staleTime: LONG });
}

export interface LineCodeBook {
  /** Meaning of a code for a unit (its exception, else the general meaning), or undefined when it is not in the list (or inactive). */
  describe: (kind: LineCodeKind, code: string | null | undefined, unitId: number | undefined) => string | undefined;
  all: LineCode[];
}

/** Service and insulation codes of the line numbers (admin-editable list). */
export function useLineCodes(): LineCodeBook {
  const q = useQuery({ queryKey: ["catalog", "line-codes"], queryFn: ({ signal }) => api<LineCode[]>("/api/catalog/line-codes", { signal }), staleTime: LONG });
  // The same book until the codes change: registers filter thousands of rows with it and must not redo it on every render.
  return useMemo(() => {
    const all = q.data ?? [];
    const map = new Map(all.filter((c) => c.isActive).map((c) => [`${c.kind}:${c.code}:${c.unitId ?? ""}`, c.description]));
    const describe = (kind: LineCodeKind, code: string | null | undefined, unitId: number | undefined) => {
      if (!code) return undefined;
      const key = `${kind}:${code.toUpperCase()}:`;
      return (unitId ? map.get(key + unitId) : undefined) ?? map.get(key);
    };
    return { describe, all };
  }, [q.data]);
}

/** Pipe spec catalogue: class and flange type of a spec code (active specs only). */
export function usePipeSpecs() {
  const q = useQuery({ queryKey: ["catalog", "pipe-specs"], queryFn: ({ signal }) => api<PipeSpec[]>("/api/catalog/pipe-specs", { signal }), staleTime: LONG });
  const all = q.data ?? [];
  const map = new Map(all.filter((s) => s.isActive).map((s) => [s.code.toUpperCase(), s]));
  return { all, isPending: q.isPending, find: (code: string | null | undefined) => (code ? map.get(code.toUpperCase()) : undefined) };
}

export function useUnit(unitId: number | undefined): { unit?: Unit; plantName?: string; isPending: boolean } {
  const plants = usePlants();
  for (const plant of plants.data ?? []) {
    const unit = plant.units.find((u) => u.id === unitId);
    if (unit) return { unit, plantName: plant.name, isPending: false };
  }
  return { isPending: plants.isPending };
}

const LAST_UNIT_KEY = "presapp.lastUnit";

/** Remembers the last unit on this device only (a convenience; nothing depends on it). */
export const lastUnit = {
  get(): number | undefined {
    try {
      const v = Number(localStorage.getItem(LAST_UNIT_KEY));
      return Number.isFinite(v) && v > 0 ? v : undefined;
    } catch {
      return undefined;
    }
  },
  set(id: number) {
    try {
      localStorage.setItem(LAST_UNIT_KEY, String(id));
    } catch {
      /* storage unavailable: ignore */
    }
  },
};

/** Active custom fields of one register (or all of them with <paramref name="all"/>). */
export function useCustomFields(type?: AssetType, all = false) {
  return useQuery({
    queryKey: ["catalog", "custom-fields", type ?? "any", all],
    queryFn: ({ signal }) => api<CustomField[]>(`/api/catalog/custom-fields?${type ? `type=${type}&` : ""}all=${all}`, { signal }),
    staleTime: LONG,
  });
}


/** Names of the 10 steps of the instruments with Form Y3 (step 1 first). Asked for only where one is shown. */
export function useInstrumentationSteps(enabled: boolean) {
  return useQuery({ queryKey: ["catalog", "instrumentation-steps"], queryFn: ({ signal }) => api<string[]>("/api/catalog/instrumentation-steps", { signal }), staleTime: Infinity, enabled }).data;
}

/** Layout of the E7 electrical test sheet (blocks, required values, ratios). */
export function useElectricalTestSpec() {
  return useQuery({ queryKey: ["catalog", "electrical-test"], queryFn: ({ signal }) => api<ElectricalBlock[]>("/api/catalog/electrical-test", { signal }), staleTime: Infinity });
}
