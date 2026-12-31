export interface Me {
  email: string;
  displayName: string;
  role: string;
  permissions: string[];
  authMethod: string;
}

export interface Unit {
  id: number;
  name: string;
  number: number;
}

export interface Plant {
  id: number;
  name: string;
  units: Unit[];
}

export interface CloudflareResult {
  configured: boolean;
  success: boolean;
  message: string;
}

export interface AppUser {
  id: number;
  email: string;
  displayName: string;
  roleId: number;
  role: string;
  isActive: boolean;
  createdAtUtc: string;
  lastLoginAtUtc: string | null;
  hasEmergencyPassword: boolean;
}

export interface Role {
  id: number;
  name: string;
  description: string | null;
  isSystem: boolean;
  permissions: string[];
  userCount: number;
}

export interface PermissionInfo {
  key: string;
  description: string;
}

export interface LoginRecord {
  atUtc: string;
  email: string;
  success: boolean;
  method: string;
  ipAddress: string | null;
  detail: string | null;
}

/** Permission keys checked by the API (must match PresApp.Domain.Security.Permissions). */
export const Perm = {
  assetsView: "assets.view",
  historyView: "history.view",
  groupsView: "groups.view",
  documentsView: "documents.view",
  documentsUpload: "documents.upload",
  documentsDelete: "documents.delete",
  excelExport: "excel.export",
  excelPage: "excel.page",
  historySource: "history.source",
  readingsWrite: "readings.write",
  readingsCorrect: "readings.correct",
  readingsCorrectionsView: "readings.correctionsView",
  gatesEdit: "gates.edit",
  assetsEdit: "assets.edit",
  assetsMarkPreserved: "assets.markPreserved",
  bulkEdit: "bulk.edit",
  assetsManage: "assets.manage",
  assetsDelete: "assets.delete",
  excelImport: "excel.import",
  groupsManage: "groups.manage",
  categoriesManage: "categories.manage",
  simproSync: "simpro.sync",
  catalogManage: "catalog.manage",
  usersManage: "users.manage",
  linesNonStandard: "lines.nonStandard",
  reportHighlights: "report.highlights",
  assetsEffectiveOn: "assets.effectiveOn",
} as const;

export type AssetType = "Equipment" | "Pipeline" | "ElectricalInstrument";

export interface FieldDef {
  key: string;
  label: string;
  section: string;
  kind: "Text" | "LongText" | "Choice" | "Date" | "Number" | "ReadOnly";
  optionSet: string | null;
  maxLength: number;
  permission: string;
  gate: number | null;
  bulkEditable: boolean;
  onlyFor: AssetType | null;
  /** List used for lines instead of optionSet (e.g. piping Current Activity). */
  pipelineOptionSet?: string | null;
  /** Lines can hold several values of the list, one per line. */
  pipelineMultiple?: boolean;
  /** Set by the asset page for the asset shown: several values allowed. */
  multiple?: boolean;
}

export interface OptionSet {
  key: string;
  label: string;
  values: string[];
}

export interface Discipline {
  id: number;
  name: string;
  assetType: AssetType;
  prefix: string | null;
  /** Its equipment has the Shaft Rotation ITR (Form SR1). */
  hasShaftRotation: boolean;
}

export interface Measurement {
  id: number;
  key: string;
  label: string;
  unitOfMeasure: string | null;
  gate: number | null;
  evidenceForGate: number | null;
  minValue: number | null;
  maxValue: number | null;
}

export interface RegisterRow {
  id: string;
  code: string;
  tag: string | null;
  description: string | null;
  discipline: string;
  priority: string | null;
  currentGate: string;
  /** One status per gate the asset has: 8, or 10 for the instruments with Form Y3. */
  gates: (string | null)[];
  assetAvailability: string | null;
  preservationStatus: string | null;
  thirdPartyInspection: string | null;
  emWalkdown: string | null;
  preservedByEu: string | null;
  actionBy: string | null;
  n2BlanketStatus: string | null;
  currentActivity: string | null;
  preservationRemarks: string | null;
  lastFieldActionDate: string | null;
  preservedAtUtc: string | null;
  documentsPending: number;
  isActive: boolean;
  updatedAtUtc: string;
  line: LineInfo | null;
  groups: string[] | null;
  circuit: string | null;
  custom: Record<string, string | null> | null;
  bulkLiquidDrained?: string | null;
  readyForPreservation?: string | null;
  /** Gate documents already received or marked not applicable. */
  documentsDone?: number;
  /** E&I register only: the item has a complete E7 IR / winding test sheet. */
  e7Tested?: boolean | null;
  /** Documentation of each gate (as many as gates); null = no documentation row for that gate. */
  gateDocuments?: (GateDocStatus | null)[] | null;
  /** The client's tag when this asset is one part of a split item (e.g. P-101A/B). */
  clientTag?: string | null;
}

export type GateDocStatus = "Pending" | "Received" | "NotApplicable";

export type CustomFieldType = "Text" | "Number" | "Date" | "List" | "YesNo";

export interface CustomField {
  id: number;
  assetType: AssetType;
  key: string;
  label: string;
  dataType: CustomFieldType;
  options: string[];
  section: string | null;
  sortOrder: number;
  showInRegister: boolean;
  isActive: boolean;
  values: number;
}

export interface CustomValue {
  key: string;
  label: string;
  dataType: CustomFieldType;
  options: string[];
  section: string | null;
  value: string | null;
}

export interface LineNumberCheck {
  nonStandard: boolean;
  note: string | null;
}

export interface LineInfo {
  sizeIn: number | null;
  pipeSpec: string | null;
  pressureClass: string | null;
  flangeType: string | null;
  gasket: string | null;
  service: string | null;
  pidNumber: string | null;
  lengthM: number | null;
  /** Internal mark of a non-standard line number; only sent to roles with lines.nonStandard. */
  numberCheck?: LineNumberCheck | null;
  /** Line group: sections with the same unit, sequence and service share it (grouped view). Null: the line is on its own. */
  groupKey?: string | null;
}

export interface PipeSpec {
  id: number;
  code: string;
  pressureClass: string | null;
  flangeType: string | null;
  gasket: string | null;
  description: string | null;
  isActive: boolean;
  lines: number;
}

export interface PipeSpecImportRow {
  row: number;
  code: string;
  pressureClass: string | null;
  flangeType: string | null;
  gasket: string | null;
  description: string | null;
  outcome: "New" | "Added" | "Update" | "Updated" | "Unchanged" | "Invalid";
  reason: string | null;
  before: string | null;
}

export interface PipeSpecImportResult {
  sheet: string | null;
  columns: string[];
  new: number;
  updated: number;
  unchanged: number;
  invalid: number;
  rows: PipeSpecImportRow[];
}

export interface BulkLineRow {
  row: number;
  lineNumber: string;
  sizeIn: number | null;
  pipeSpec: string | null;
  pressureClass: string | null;
  flangeType: string | null;
  service: string | null;
  lengthM: number | null;
  outcome: "New" | "Created" | "Exists" | "Invalid" | "Possible match";
  reason: string | null;
  assetId: string | null;
  code: string | null;
  warning: string | null;
  nonStandard?: boolean | null;
  numberNote?: string | null;
}

export type LineCodeKind = "Service" | "Insulation";

export interface LineCode {
  id: number;
  kind: LineCodeKind;
  code: string;
  description: string;
  isActive: boolean;
  /** Null for the general meaning; a unit for an exception that applies only to the lines of that unit. */
  unitId: number | null;
  unitName: string | null;
}

export interface BulkLinesResult {
  toCreate: number;
  existing: number;
  invalid: number;
  rows: BulkLineRow[];
}

export interface GateDoc {
  gate: number;
  status: "Pending" | "Received" | "NotApplicable";
  receivedOn: string | null;
  reference: string | null;
  note: string | null;
  updatedBy: string;
  updatedAtUtc: string;
}

/** Where a document applies: one asset and gate (null = the asset in general). */
export interface DocumentLink {
  linkId: number;
  assetId: string;
  assetCode: string;
  assetTag: string | null;
  gate: number | null;
  /** The signed ITR of the gate (its documentation is Received); false = an additional document. */
  signedItr: boolean;
}

/** A document (PDF or photo): signed ITR or additional. The file is on the server; open it with /api/documents/{id}/file. */
export interface StoredDocument {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  note: string | null;
  uploadedBy: string;
  uploadedAtUtc: string;
  links: DocumentLink[];
}

export interface AssetProfile {
  id: string;
  code: string;
  type: AssetType;
  discipline: { id: number; name: string };
  unit: { id: number; name: string; number: number; plant: string };
  isActive: boolean;
  simproFlangeId: string | null;
  currentGate: string;
  suggestedCurrentGate: string;
  values: Record<string, string | null>;
  gateDocuments: GateDoc[];
  groups: { id: number; code: string; name: string; type: string }[];
  preservedAtUtc: string | null;
  preservedBy: string | null;
  updatedBy: string;
  updatedAtUtc: string;
  dashboardCategory: { id: number; code: string | null; label: string; section: CategorySection } | null;
  lineNumberCheck?: LineNumberCheck | null;
  electricalTest?: ElectricalTest | null;
  /** The client's tag when this asset is one part of a split item (e.g. P-101A/B). */
  clientTag?: string | null;
  /** How many gates it has (8). */
  steps: number;
}

/** E7 electrical test of an asset (motors). Values by measure key; ratios (DAR, PI) calculated by the server per block key. */
export interface ElectricalTest {
  required: boolean;
  testedOn: string | null;
  values: Record<string, number | null>;
  ratios: Record<string, number | null>;
  complete: boolean;
  missing: string[];
  updatedBy: string;
  updatedAtUtc: string;
  /** Keys of the values recorded in TΩ instead of the sheet unit (IR and DAR only). */
  tera: string[];
}

export interface ElectricalMeasure { key: string; label: string; block: string; required: boolean }

/**
 * A block of the client E7 sheet (one colour). The ratio, when there is one, is the second value ÷ the first.
 * altUnit: second unit each value can be recorded in (IR and DAR: "TΩ", for the very high values).
 */
export interface ElectricalBlock { key: string; title: string; unit: string | null; required: boolean; measures: ElectricalMeasure[]; ratioLabel: string | null; altUnit?: string | null }

export interface Proposals {
  currentGate: string | null;
  lastFieldActionDate: string | null;
}

export interface Reading {
  id: number;
  measurement: string;
  label: string;
  value: number;
  unitOfMeasure: string | null;
  measuredAtUtc: string;
  recordedAtUtc: string;
  recordedBy: string;
  source: string;
  phase: "During" | "Post";
  note: string | null;
}

export interface HistoryEntry {
  atUtc: string;
  assetId: string | null;
  assetCode: string | null;
  assetTag: string | null;
  field: string;
  label: string;
  oldValue: string | null;
  newValue: string | null;
  by: string;
  source: string | null;
}

export interface SearchHit {
  id: string;
  code: string;
  tag: string | null;
  description: string | null;
  unit: string;
  type: AssetType;
  isActive: boolean;
}

export interface BulkRow {
  assetId: string;
  code: string;
  tag: string | null;
  current: string | null;
  new: string | null;
  outcome: "Change" | "No change" | "Skipped";
  reason: string | null;
}

/** Effective on of one asset: the daily report day of the gate changes it had today ("Today" / "Yesterday"; null = none today). */
export interface EffectiveOn {
  today: string;
  yesterday: string;
  changes: number;
  moved: number;
  effectiveOn: "Today" | "Yesterday" | null;
}

export interface BulkResult {
  changed: number;
  unchanged: number;
  skipped: number;
  rows: BulkRow[];
}

export interface UnitSummary {
  equipment: number;
  electricalInstrument: number;
  pipelines: number;
  inactive: number;
  equipmentByCurrentGate: Record<string, number>;
  documentsPending: number;
}

// ---------------------------------------------------------------- Excel, imports, dashboard

export interface ImportCounts {
  applied: number;
  derived: number;
  noChange: number;
  invalid: number;
  conflict: number;
  rejected: number;
  warning: number;
  created: number;
  /** Changes of a grouped row (parts of a split item) waiting for a decision in Import issues. */
  grouped?: number;
  issues: number;
}

export type ImportStatus = "Previewed" | "Applied" | "AppliedWithIssues" | "Rejected" | "Failed" | "Cancelled";
export type ImportOutcome = "Applied" | "Derived" | "No change" | "Invalid" | "Conflict" | "Rejected" | "Warning" | "Created" | "Grouped";

export interface ImportRun {
  id: number;
  kind: "Update" | "Onboarding" | "ElectricalTest" | "Readings";
  fileName: string;
  unitId: number | null;
  unitName: string | null;
  sessionId: string | null;
  uploadedBy: string;
  uploadedAtUtc: string;
  appliedAtUtc: string | null;
  status: ImportStatus;
  message: string | null;
  rowsInFile: number;
  counts: ImportCounts;
  exportedAtUtc: string | null;
  exportedBy: string | null;
  /** Line list checked with the line number format check off. */
  lineFormatCheckOff?: boolean;
}

export interface ImportChange {
  id: number;
  runId: number;
  assetId: string | null;
  assetCode: string | null;
  assetTag: string | null;
  rowNumber: number | null;
  field: string;
  fieldLabel: string;
  baseValue: string | null;
  excelValue: string | null;
  currentValue: string | null;
  newValue: string | null;
  outcome: ImportOutcome;
  reason: string | null;
  resolution: "None" | "Open" | "Resolved";
  resolvedBy: string | null;
  resolvedAtUtc: string | null;
  resolutionNote: string | null;
}

export interface ImportRunDetail {
  run: ImportRun;
  changes: ImportChange[];
}

export interface ExcelSession {
  id: string;
  fileName: string;
  exportedAtUtc: string;
  exportedBy: string;
  status: "Open" | "Processing" | "Processed";
  rowCount: number;
  processedAtUtc: string | null;
  /** Exported by the old Power App flow: kept for the record, cannot be uploaded here. */
  legacy: boolean;
}

export interface UnitExcelOverview {
  hasTemplate: boolean;
  templateFileName: string | null;
  templateUploadedAtUtc: string | null;
  maxAgeHours: number;
  sessions: ExcelSession[];
  runs: ImportRun[];
}

export interface Issue {
  change: ImportChange;
  fileName: string;
  unitId: number | null;
  unitName: string | null;
  uploadedAtUtc: string;
  uploadedBy: string;
}

export interface ExcelTemplateInfo {
  unitId: number;
  unitName: string;
  fileName: string | null;
  uploadedAtUtc: string | null;
  uploadedBy: string | null;
  categories: number;
}

/** Dashboard of a unit: mechanical equipment (static, rotating, package) or Electrical & Instrumentation items. */
export type DashboardScope = "mechanical" | "ei";

/** Part of the E&I items: Electrical (every E&I discipline but Instrumentation), Instrumentation, or both ("all", the client Excel). */
export type EiPart = "electrical" | "instrumentation" | "all";

/** Figures of one E&I part; preservedPct = preserved ÷ (tags − not applicable); weight in % of the weighted E&I %. */
export interface EiPartRow {
  part: Exclude<EiPart, "all">;
  label: string;
  tags: number;
  notApplicable: number;
  preserved: number;
  preservedPct: number;
  weight: number;
}

/** E&I settings of a unit: weights of the weighted %, and whether the daily report counts the instruments. */
export interface EiSettings {
  electricalWeight: number;
  instrumentationWeight: number;
  instrumentationInReport: boolean;
}

export interface ActivityRow {
  /** Short column title: "Walkdown", "G1"…, "E1"… */
  code: string;
  label: string;
  completed: number;
  pending: number;
  hold: number;
  /** Not Applicable, counted apart on the E&I dashboard only (left out of its completion %). */
  notApplicable: number;
  other: number;
  total: number;
  completionPct: number;
}

export interface DisciplineRow {
  discipline: string;
  total: number;
  /** Completed count of each activity, in the order of Dashboard.activities; null = a step this discipline does not have. */
  done: (number | null)[];
  euPreserved: number;
  progressPct: number;
}

export type CategorySection = "Hold" | "NotApplicable";

export interface CategoryRow {
  id: number;
  /** "Cat1", "Cat2"… (E&I: "CatE1"…) assigned by the app; null only for old rows not saved since. */
  code: string | null;
  label: string;
  section: CategorySection;
  scope: DashboardScope;
  priority: number;
  keywords: string[];
  actionBy: string | null;
  emailAction: string | null;
  recommendation: string | null;
  note: string | null;
  isActive: boolean;
  count: number;
  assets: { id: string; code: string; tag: string | null }[];
}

/** Active category of a unit, for the asset's category dropdown. */
export interface CategoryOption {
  id: number;
  code: string;
  label: string;
  section: CategorySection;
}

/** Assets behind one dashboard figure (card: tags, preserved, ready, hold, na, available, category-{id}; E&I: ei-tags, ei-preserved, ei-hold, ei-na, ei-available; lines: piping-walkdown, piping-drained, piping-inspected, piping-scope, piping-cleaned and their -pending). For a grouped piping card, count = groups and assetIds = all their lines. */
export interface DashboardCard {
  card: string;
  label: string;
  count: number;
  assetIds: string[];
}

export interface Dashboard {
  unitId: number;
  unitName: string;
  plantName: string;
  scope: DashboardScope;
  totalTags: number;
  activities: ActivityRow[];
  disciplines: DisciplineRow[];
  hold: CategoryRow[];
  totalHold: number;
  notApplicable: CategoryRow[];
  totalNotApplicable: number;
  grandTotal: number;
  availableForPreservation: number;
  preserved: number;
  readyForPreservation: number;
  byCurrentGate: Record<string, number>;
  documentsPending: number;
  electricalInstrumentCount: number;
  lineCount: number;
  lineLengthM: number;
  linesBlanketed: number;
  inactiveCount: number;
  /** "Assigned": categories chosen per equipment (template v4). "Keywords": found in the Preservation Remarks (v3). */
  categorySource: "Assigned" | "Keywords";
  /** Counted "As the client": the parts of a split item count once, like the client Excel. */
  grouped?: boolean;
  /** E&I: the part counted ("all" on the mechanical dashboard). */
  part: EiPart;
  /** E&I: the figures of each part, whichever part is shown; null on the mechanical dashboard. */
  parts: EiPartRow[] | null;
  /** E&I: the parts' % weighted by the unit's weights (parts without applicable tags left out). */
  weightedPreservedPct: number | null;
}

// ---------------------------------------------------------------- Simpro

export interface SimproRun {
  id: number;
  mode: "Preview" | "Apply" | "Scheduled" | "Undo";
  status: "Running" | "Previewed" | "Applied" | "HeldForConflicts" | "Failed" | "Undone";
  triggeredBy: string;
  startedAtUtc: string;
  finishedAtUtc: string | null;
  createdCount: number;
  updatedCount: number;
  fieldCount: number;
  heldCount: number;
  rejectedCount: number;
  notInAppCount: number;
  message: string | null;
  undoOfRunId: number | null;
  canUndo: boolean;
}

export interface SimproItem {
  id: number;
  assetId: string;
  assetCode: string;
  assetTag: string | null;
  unitName: string | null;
  field: string;
  fieldLabel: string;
  simproValue: string | null;
  newValue: string | null;
  lastSyncedValue: string | null;
  outcome: string;
  reason: string | null;
  canCopy: boolean;
  forced: boolean;
}

export interface SimproRunDetail {
  run: SimproRun;
  items: SimproItem[];
}

export interface SimproSettings {
  configured: boolean;
  scheduleEnabled: boolean;
  scheduleTime: string;
  syncUsername: string;
  forcedCount: number;
}

// ---------------------------------------------------------------- monitoring

export type MonitoringStatus = "Overdue" | "No reading since preserved" | "OK" | "During preservation" | "Removed from site";

export interface MonitoringRow {
  id: string;
  code: string;
  tag: string | null;
  description: string | null;
  type: AssetType;
  discipline: string;
  currentGate: string;
  phase: "During" | "Post";
  preservedAtUtc: string | null;
  /** Latest G4 - N2 Blanket (the pressure measured while DURING). */
  n2Barg: number | null;
  n2AtUtc: string | null;
  /** Latest Pressure (barg) (the pressure measured once POST). */
  pressureBarg: number | null;
  pressureAtUtc: string | null;
  /** Days since the last Pressure reading taken since the asset was preserved (POST only). */
  daysSincePressure: number | null;
  o2Pct: number | null;
  dewPointC: number | null;
  lastReadingAtUtc: string | null;
  status: MonitoringStatus;
  lowPressure: boolean;
  groups: string[];
}

export interface MonitoringSettings {
  intervalDays: number;
  minPressureBarg: number | null;
  /** N2 blanket pressure that completes the blanket while DURING (0.5 by default). */
  targetN2Barg: number | null;
}

export interface MonitoringView {
  settings: MonitoringSettings;
  summary: { post: number; during: number; overdue: number; noReading: number; lowPressure: number; ok: number };
  rows: MonitoringRow[];
}

export interface RoundResult {
  assets: number;
  readings: number;
  proposals: { assetId: string; code: string; tag: string | null; currentGate: string | null; lastFieldActionDate: string | null }[];
}

// ---------------------------------------------------------------- groups

export interface GroupType {
  id: number;
  name: string;
  prefix: string;
}

export interface GroupProgress {
  members: number;
  equipment: number;
  lines: number;
  electricalInstrument: number;
  gatesCompleted: number[];
  preserved: number;
  removedFromSite: number;
}

export interface Group {
  id: number;
  code: string;
  name: string;
  description: string | null;
  typeId: number;
  type: string;
  unitId: number | null;
  unitName: string | null;
  isActive: boolean;
  progress: GroupProgress;
  updatedBy: string;
  updatedAtUtc: string;
}

export interface GroupMember {
  id: string;
  code: string;
  tag: string | null;
  description: string | null;
  type: AssetType;
  discipline: string;
  currentGate: string;
  gates: (string | null)[];
  preservedAtUtc: string | null;
  isActive: boolean;
  addedAtUtc: string;
  addedBy: string;
}

export interface GroupDetail {
  group: Group;
  members: GroupMember[];
}

export interface MembersResult {
  added: number;
  alreadyIn: number;
  removed: number;
  detail: GroupDetail;
}


export interface PasteMembersRow {
  row: number;
  text: string;
  assetId: string | null;
  code: string | null;
  tag: string | null;
  outcome: "Add" | "Added" | "Already in" | "Not found" | "Several";
  note: string | null;
}

export interface PasteMembersResult {
  toAdd: number;
  alreadyIn: number;
  notFound: number;
  rows: PasteMembersRow[];
  detail: GroupDetail | null;
}

/** Fixed keys of the Pipeline custom fields the app relies on. */
export const PipingFieldKeys = { inspectionDone: "InspectionDone", cleaningRequired: "CleaningRequired", cleaned: "Cleaned" } as const;
export const pipingFixedKeys: string[] = Object.values(PipingFieldKeys);

export interface PipingCount {
  done: number;
  total: number;
}

export interface PipingSummary {
  lines: number;
  lengthM: number;
  walkdown: PipingCount;
  drained: PipingCount;
  inspected: PipingCount;
  /** Lines cleaned out of the cleaning scope. */
  cleaned: PipingCount;
  noCleaningSet: number;
  cleaning: { value: string; lines: number; inScope: boolean }[];
  byService: { code: string; description: string | null; lines: number; walkdown: number; drained: number; inspected: number; scope: number; cleaned: number; /** Lines without Inspection Done = N/A. */ inspectionTotal: number }[];
  /** Counted by size group (each group once): the unit default or what the page asked for. */
  grouped: boolean;
  /** The lines themselves; equal to lines when not grouped. */
  sections: number;
}

export interface PipingTemplateInfo {
  isDefault: boolean;
  fileName: string;
  uploadedAtUtc: string | null;
  uploadedBy: string | null;
  notes: string[];
}

/** Piping template of one unit; without a file name the unit uses the shared one. */
export interface UnitPipingTemplateInfo {
  unitId: number;
  unitName: string;
  fileName: string | null;
  uploadedAtUtc: string | null;
  uploadedBy: string | null;
  notes: string[];
}

/** Printable form: gate G1–G8 (equipment and lines), gate E1–E8 (electrical motors), the instrumentation ITR (Form Y3, E1–E8) or the Shaft Rotation ITR (Form SR1). */
export type GateFormKind = "Mechanical" | "Electrical" | "ShaftRotation" | "Instrumentation";

/** Field markers a form template can hold (server: GateFormDocument). */
export type GateFormField = "UNIT" | "SOURCE" | "RECORD_NO" | "DATE" | "SECTION" | "WORKPACK" | "DESCRIPTION" | "DOCUMENTS_NO" | "TAG" | "PROJECT_NO" | "LOCATION";

export interface GateFormRow {
  assetId: string;
  code: string;
  tag: string | null;
  description: string | null;
  recordNo: string | null;
  /** yyyy-MM-dd */
  date: string | null;
  section: string;
  sectionDefault: string;
  workPack: string | null;
  workPackDefault: string | null;
  /** Record No. the asset gets when printed with the field empty; null = typed by hand only. */
  recordNoNext: string | null;
  /** Shaft rotation ITR: rotations printed so far (0 = none); null on the gate forms. */
  lastRun: number | null;
}

export interface GateFormPrepared {
  kind: GateFormKind;
  templateName: string;
  isBuiltIn: boolean;
  fields: GateFormField[];
  source: string | null;
  /** Documents number of the unit (electrical and instrumentation forms). */
  documentsNo: string | null;
  canSave: boolean;
  rows: GateFormRow[];
  skipped: { code: string; tag: string | null; reason: string }[];
  /** Project number of the plant (shaft rotation ITR only). */
  projectNo: string | null;
  /** "Habshan 5 / Unit 541" (shaft rotation ITR only). */
  location: string | null;
}

/** Record No. (ITR) code of a discipline: ITR-{unit}-{code}-{number}. */
export interface RecordNoCode {
  disciplineId: number;
  discipline: string;
  register: string;
  code: string | null;
  /** Its equipment has the Shaft Rotation ITR. */
  hasShaftRotation: boolean;
}

export interface RecordNoCounter {
  unitNumber: number;
  code: string;
  lastNumber: number;
  next: string;
}

export interface RecordNoSettings {
  codes: RecordNoCode[];
  counters: RecordNoCounter[];
  /** Code of the Shaft Rotation ITR (of the form, not of a discipline); null = typed by hand. */
  shaftRotationCode: string | null;
}

/** Values of a plant printed on its forms. */
export interface GateFormPlantSetting {
  plantId: number;
  plantName: string;
  /** Project number of the Shaft Rotation ITR, e.g. PE-113A. */
  projectNo: string | null;
}

export interface GateFormUnitSetting {
  unitId: number;
  unitName: string;
  plantName: string;
  mechanicalSource: string | null;
  electricalSource: string | null;
  /** Documents number printed on every electrical form of the unit. */
  electricalDocumentsNo: string | null;
  /** Source of the instrumentation ITR (Form Y3); null = the mechanical one. */
  instrumentationSource: string | null;
  /** Printed only if the instrumentation template in use has {{DOCUMENTS_NO}}. */
  instrumentationDocumentsNo: string | null;
}

export interface GateFormTemplateVersion {
  id: number;
  fileName: string;
  uploadedAtUtc: string;
  uploadedBy: string;
  isActive: boolean;
  fields: GateFormField[];
}

export interface GateFormTemplateSlot {
  plantId: number;
  plantName: string;
  kind: GateFormKind;
  units: string;
  isBuiltIn: boolean;
  fileName: string;
  fields: GateFormField[];
  versions: GateFormTemplateVersion[];
}

/** One asset selected for permanent deletion; `blocked` says why it cannot be deleted (null: it can). */
export interface DeletionItem {
  id: string;
  code: string;
  tag: string | null;
  description: string | null;
  unit: string;
  blocked: string | null;
}

export interface DeletionPreview {
  items: DeletionItem[];
  deletable: number;
  confirmationWord: string;
}

export interface DeletionResult {
  deleted: number;
  notDeleted: DeletionItem[];
}

/** Bulk deactivate / reactivate: assets switched, and assets already in that state. */
export interface SetActiveResult {
  changed: number;
  unchanged: number;
}

/** How a unit shows its lines by default: one row per line, or sizes of a line grouped. */
/** How a unit shows the parts of a split item by default (false: by equipment; true: as the client), and how many it has. */
export interface ClientView {
  grouped: boolean;
  splitItems: number;
}

export interface PipingView {
  grouped: boolean;
}

/** One gate of an asset, as it is now (split preview) or as one part of a split gets it. */
export interface SplitGate {
  gate: number;
  status: string | null;
  comments: string | null;
}

/** What a split starts from (GET /api/assets/{id}/split). `blocked` says why it cannot be split. */
export interface SplitPreview {
  id: string;
  code: string;
  tag: string | null;
  clientTag: string | null;
  description: string | null;
  unit: string;
  type: AssetType;
  inSimpro: boolean;
  currentGate: string;
  suggestedTags: string[];
  gates: SplitGate[];
  statusOptions: string[];
  readings: { id: number; measurement: string; value: number; unitOfMeasure: string | null; measuredAtUtc: string; recordedBy: string; note: string | null }[];
  documents: number;
  documentedGates: number;
  customFields: number;
  groups: number;
  electricalTestRequired: boolean;
  stamp: string;
  blocked: string | null;
  /** The other active parts of the same client tag (empty when the asset was never split). */
  siblings: { id: string; code: string; tag: string | null }[];
}

export interface SplitResult {
  clientTag: string;
  parts: { id: string; code: string; tag: string; currentGate: string; new: boolean }[];
  readingsMoved: number;
  readingsCopied: number;
}
