# PresApp

EnerMech preservation web application: equipment, pipeline and E&I registers, gates, monitoring, workpacks, per-unit Excel and Simpro sync. Everything runs on the local server (EM-L-5236); users sign in through Cloudflare.

Architecture and full plan: [PresApp — Architecture and build plan](https://claude.ai/artifact/1NYGP7v3arj4iH6BG2cUFX).

## Structure

```
PresApp/
├─ src/
│  ├─ PresApp.Domain/          Entities and business rules, no dependencies
│  ├─ PresApp.Infrastructure/  Database (EF Core + SQL Server), auditing, seed data, migrations
│  └─ PresApp.Api/             REST API, Cloudflare sign-in, permissions; also serves the front end (wwwroot)
├─ web/                        Front end: React + TypeScript + Vite + Tailwind
├─ tests/PresApp.Tests/        Automated tests (the real API on an in-memory SQLite database)
└─ deploy/                     Publishing, Windows service, SQL (database and backups), Cloudflare Tunnel
```

## Requirements

| Where | What |
| --- | --- |
| Development (EM-L-4942) | .NET 10 SDK, Node.js 24 LTS, Git, SQL Server LocalDB (ships with Visual Studio) or SQL Server 2022 Developer |
| Server (EM-L-5236) | ASP.NET Core 10 Runtime (Hosting Bundle), SQL Server 2022 Standard (already installed), `cloudflared` |

## Development

```powershell
# 1. API: creates the PresApp_Dev database in LocalDB and signs you in as diego.perez@enermech.com, without Cloudflare
cd src\PresApp.Api
dotnet run

# 2. Front end, in another terminal (http://localhost:5173, live reload)
cd web
npm install
npm run dev
```

- The development user is set in `src/PresApp.Api/appsettings.Development.json` (`Auth:DevelopmentUserEmail`). That mode exists only in the Development environment.
- Another database: create `src/PresApp.Api/appsettings.Local.json` (ignored by Git) with your own `ConnectionStrings:PresApp`.
- Tests: `dotnet test`. `RobustnessTests` calls every endpoint (found by itself, new ones included) with broken bodies, extreme values and wrong files: no answer may be a 500.
- Data model changes: `dotnet ef migrations add <Name> -p src/PresApp.Infrastructure -s src/PresApp.Infrastructure -o Data/Migrations`. PresApp applies migrations by itself on start-up.

## Unit Excel

1. **Templates** – an administrator uploads each unit's clean client template in *Excel templates*
   (table `MasterList` with one empty row, `Dashboard`, `Categories`; no `Key` column, not protected).
   The first template of a unit also loads its dashboard categories into the app.
2. **Download** – *Excel* page of the unit. The file is built from the live data: one row per active
   equipment, hidden `Key` column, dropdowns, dashboard and categories. It is not protected.
3. **Upload** – the edited file is checked (session, age limit, table structure, Key column) and shown as
   a preview; *Apply* compares it again with the current data and saves the valid changes in one transaction.
   Each downloaded file can be applied once. Problems go to *Import issues*.
4. **Onboarding** – a client master list (any version) can be loaded on the same page: rows are matched by
   EQUIP NO, unknown tags become new equipment, empty cells never clear anything.

Template v6 adds the E&I dashboard: an `EICategories` table next to `Categories` (codes CatE1, CatE2…) and an
`E&I Dashboard` sheet over the `EIList`, whose category rows are the named ranges `KD_EI_HoldSlots` / `KD_EI_NASlots`.
Mechanical equipment and E&I items have separate category lists (Dashboard categories page, two tabs); each list in the
file offers only its own codes. A v5 template keeps working: the E&I categories then only feed the EIList dropdowns.

The structure check allows hidden columns and rows, filters and sorting; moving, renaming, inserting or
deleting columns, or editing the Key column, stops the import.

## Pipeline Register

Lines are assets of type Pipeline (discipline Piping, Equipment ID `PL-EMP-<unit>-###`). They have the same gates as equipment, plus Length (m), Size, Pipe spec (with its class and flange type), Service and P&ID number.

- The line number follows `unit-number-service-size"-spec[-insulation]`, e.g. `39-0218-LS-16"-61055-P`. Size (16, 3/4, 1-1/2, 2.5), spec and service are read from it when the line is created and again when the line number is changed. A trailing insulation code is accepted but not stored. The P&ID number is entered by hand.
- A line number that starts with another unit, or that cannot be read, is refused. A number whose part after the size is an insulation code (`41-100-FD-8"-IC`, Admin → Line codes → Insulation) has no pipe spec and is refused too.
- **Non-standard line numbers** (trimmed numbers of demolished plants, e.g. `41-1009-A`, `41-101-F-2"`): New line, Add lines in bulk and the client line list have a **Check line number format** switch, shown only to roles with `lines.nonStandard` (Admin and Engineer by default). It is on by default and turns back on after every load. Turned off, a number out of the format is loaded as it is when its unit (the right one) and sequence can be read, and the line is marked *Non-standard no.* with what could not be read. Only what is certain is read: unit and sequence (first two parts), size (the part with the inch mark), service (third part, when nothing else stands before the size or it is a known service code) and the pipe spec only when it is in the pipe spec list; insulation codes are dropped and anything else is ignored and reported. The exact same text is always the same line, and a number with the same unit and sequence whose other parts do not contradict is held as a possible match (`41-1009-A` vs `41-1009-A-2"-61055`). The mark, its filter in the Pipeline Register, and its changes in the history are internal: roles without `lines.nonStandard` do not receive them. **Re-read non-standard lines** (Pipeline Register) reads those numbers again after pipe specs or line codes were added and fills only empty fields. Writing the full number in the line clears the mark. A Tag No list is recognised as lines only when most numbers are standard; use a "Line No." header for a list of trimmed numbers.
- **Paste a line list** (Pipeline Register): copy the Line No. column from Excel, optionally with the length in the next column. The check shows what each row becomes (to create, already there, cannot be read); nothing is created until you confirm.
- **Pipe specs** (Admin → Pipe specs): class and flange type of each spec, kept by hand or loaded from the client's pipe spec Excel (preview, then apply; nothing is deleted). Lines read them from the spec in their line number, so correcting a spec updates all its lines; a spec not in the list is flagged.
- **Line codes** (Admin → Line codes): meanings of the service designations from the client line numbering standard. A code not in the list is flagged, never guessed.
- **Client line list with data**: an .xlsx whose list has a "Line No." column, uploaded from Add lines in bulk. Same preview/apply as the client list onboarding: new line numbers are created, known columns (Length, gates, remarks, Current Activity…) are loaded, empty cells never clear anything.
- **Same line written differently**: a line is identified by unit, sequence, service, size and spec (the insulation code at the end and the size format do not count). A number that matches an existing line only this way is never created twice: the paste marks it "Check: same line?", the New line page asks for confirmation, and a client list holds it for review with the existing line's P&ID, circuit and length. In the preview you choose: leave it for review, same line (keep or change its number), or a different line.
- Lines are not sent to Simpro and are not counted in the Excel dashboard figures; the unit page shows their count, total length and how many are N2 blanketed.
- **Lists of lines**: Current Activity and G1 - Bulk liquid drained of a line use their own lists (Admin → Lists: "Current Activity (piping)", "G1 - Bulk liquid drained (piping)"); equipment never sees them and lines never take the equipment values. A line can hold several activities, one per line. "Yes" in Bulk liquid drained is stored as Completed.
- **Inspection Done, Cleaning Required, Cleaned** are Pipeline custom fields with fixed keys (`InspectionDone`, `CleaningRequired`, `Cleaned`), created at startup. Their name and list values can be edited in Admin → Custom fields; they cannot be deactivated. Inspection Done is a list Yes / No / Not Applicable (empty counts as No; Not Applicable lines are left out of the inspection total in the Summary). The piping Excel writes Not Applicable as "N/A" and reads N/A back; Cleaned is empty or one of its values.
- **Engineers' piping line list** ("U39 ALL PIPING LINES"): sheet Line List with table `Table1` (Sr. No., Tag No, P&ID Number, Process Code, Process Description, Current Activity, EM Walkdown Status, Action By, Bulk liquid drained, Inspection Done ?, Cleaning Required ?, Cleaned?, Nitrogen Blanket, Preservation Remarks) and a Summary sheet.
  - First load and later full loads: Excel page → Onboarding. "Tag No" is read as the line number when its values are line numbers; a cell with two numbers (a size change) is one line, size and spec taken from the first. The service always comes from the line number: a different Process Code in the list is only a warning. Existing lines are never created again; new values replace the old ones and empty cells clear nothing.
  - **Template** (Admin → Excel templates → Piping line list): one shared by the units, and a unit with special formulas can have its own ("Template by unit"; "Use shared" removes it); without an upload the built-in default (the engineers' U39 layout) is used. Download it, change formats or Summary formulas, upload it back; "Use default" returns to the built-in one. Rules: an Excel table with a "Tag No" column and one empty row (columns recognised by header, in any order; unknown columns stay empty and are never imported); in the Summary the row with `{CODE}` in column B is copied per service code with its formulas; `{NOTES}` marks where the notes go; `{UNIT}` and `{DATE}` are replaced. Stored in table `WorkbookTemplate` (key `Piping`, or `Piping:{unit id}` for the one of a unit). Files already downloaded keep importing with their own layout.
  - Download line list (Pipeline Register or Excel page): the template filled, a hidden Key column, `_meta`/`_lists` very hidden. In the default template the Summary criteria come from its header cells (e.g. the Cleaning scope column "Hydromilling" counts that value), so renaming a header is enough. Bulk liquid drained is written Yes/empty, Inspection Done Yes/No. Circuits and workpacks are not written. It is uploaded back through the normal Excel import: only cells the engineer changed count, and a value changed in the app since the export is a conflict.
  - Summary: Cleaning Performed "% of scope" = cleaned lines / lines whose Cleaning Required is a real cleaning (every value except TBC, No, Not Applicable, Not required).
  - **Nitrogen Blanket** column: "Yes" when the line's G4 - N2 Blanketed is Completed; written on download, never imported (the Summary block "Nitrogen Blanket [0.5 Barg]" counts it).
  - **Line custom fields in the file** (e.g. the Pipe Status columns "Line partially replaced", "Line completely replaced", "Line not replaced"): create the field in Admin → Custom fields (Pipeline) and add a column with the same name to the template table. On download the column is filled; on import changed cells are applied like any other value. The upload of the template lists the custom fields it found.
  - **Summary notes** (table `PipingNote`, Pipeline Register → Summary notes): a general note (e.g. estimated cleaning completion) and one note per date, written under the Summary as "27 Oct:" followed by its lines. Onboarding of the engineers' list loads them; the downloaded line list writes them; its import takes only added or changed notes (a note changed in the app since the export is a conflict; a note removed from the file stays in K Data). Removing a note in the app deactivates it.
- **Piping status cards** (Unit overview and Pipeline Register, `GET /api/units/{id}/piping-summary`): lines, walkdown, drained, inspected, cleaning scope and cleaned (% of scope), with a table per service code.
- **Circuits and workpacks in bulk**: on a group page, paste line numbers (e.g. the Tag No column); Check shows what is found, Add adds them. A line moves out of its previous circuit (one circuit per line).

## Monitoring and workpacks

- **Monitoring** (per unit): DURING = not marked as preserved yet; POST = on or after the date it was marked. A POST asset is *Overdue* when its last G4 N2 blanket reading is older than the interval (7 days by default), *No reading* when nothing was measured since it was preserved, and *Low N2* below the minimum (off until set). Both values are in the Monitoring settings at the bottom of the page (administrators).
- **Record a round**: one measurement time for many assets; only filled cells are saved, all together or nothing. Same rules as a single reading (latest values, Last Field Action Date, DURING/POST).
- **Correct a reading** (permission `readings.correct`, Admin only by default): asset → Readings → *Correct* changes the date and/or the value of a reading typed wrong, or removes one entered by mistake; a reason is required. The asset history keeps the reading as it was, the new one, who and why, seen only by roles with `readings.correctionsView` (Engineer and Admin by default, not Field Technician); nothing else shows that a reading was changed (no history of the latest values, the reading keeps who entered it and when, no client Excel, monitoring report or daily report mark it). A reading cannot be dated after it was entered. DURING/POST follows the new date; a round pressure moves between G4 - N2 Blanket and Pressure (barg) when the new date crosses the preservation date. The asset's latest values and Last reading are worked out again only when that reading was or becomes the latest; Last Field Action Date is not changed. Copies made by a split are corrected on each part.
- **Workpacks and groups**: internal groups (Workpack, Circuit, System) of equipment, lines and E&I of one unit. A client list with a Circuit / Workpack / System column puts each row in that group (created if missing; an asset is in one group of each kind). A group can take all the items of another group (e.g. a workpack takes a circuit). Groups can be deactivated or deleted (the assets stay). Code generated as `WP-039-001` unless given. Add items from the group page or by selecting rows in a register ("Add to group"). Progress by gate counts only items still on site. Groups never go to the client Excel nor to Simpro.

## Lists

Admin → Lists: values of the dropdowns. Add, reorder, deactivate; never rename or delete (assets keep their text). The gate status list is fixed.

## Custom fields (E&I and any register)

- Admin → Custom fields: fields added to a register without code changes (text, number, date, list of options, yes/no), grouped by section on the asset page and optionally shown as register columns. Values are audited in the asset history.
- Client lists (onboarding upload) load a custom field when a column header matches the field name.
- A field with values cannot change its kind; fields and options are deactivated, never deleted.

## Documents

Assets hold documents (PDF or photos: JPG, PNG, HEIC, WebP; up to 25 MB), uploaded from the Gates tab or the Documents tab. The upload asks what the file is, with nothing chosen beforehand:

- **Signed ITR**: the signed form. The documentation of the gates it covers becomes Received (the status can still be changed by hand). The ITR of an instrument covers its 8 steps at once.
- **Additional document**: a photo, a certificate, a data sheet… of the asset or of some gates. It never changes the documentation, and the documentation list does not count it.
- **Change type** corrects it later. A gate that loses its only signed ITR (removed, deleted or changed to additional) goes back to Pending. Files that were in a gate before this distinction (Dec 2026) count as signed ITR.

One file can cover several gates and several assets, and the same file is never stored twice.

- The files are on the server disk in `C:\PresApp\documents` (setting `Documents:Root`), named by their id; the database (`Document`, `DocumentLink`) only describes them. Never put this folder inside `C:\PresApp\app`.
- Removed documents are moved to `_deleted\` in that folder, never erased.
- `install-service.ps1` creates the folder, gives the service access and registers the scheduled task "PresApp - Documents backup" (daily 02:30, copies new files to `C:\PresApp_backup\documents` and `C:\secondary_backup\documents`). The SQL backups do not include these files.
- Permissions: `documents.view` (every role, Viewer included), `documents.upload`, `documents.delete` (Admin).

## Gate forms (Word)

Printable section acceptance gate forms, one page per selected asset: select rows in the Equipment or Pipeline Register (form G1–G8) or electrical items (discipline Electrical) in the E&I Register (form E1–E8) and click **Gate forms**.

- Each row starts from what was saved for the asset; System / circuit / section is the tag (line number for lines), Work pack / P&ID rev. the P&ID number of a line. Record No. and date can be set for all rows at once or row by row. Dates print as 25/11/2026; an empty field prints the blank line of the form.
- Generating saves the values with the assets (roles with `assets.edit`; they show in the asset history). Downloading needs `excel.export`.
- **Electrical form** (as the client signed it): title `Form ELECTRICAL GATE | Source: … Rev 01`; Equipment Tag Number (the tag) and Date; Tag Description (always the asset's description, blank line when it has none) and Documents number (the unit's, from Admin → Gate forms; blank line when the unit has none, after a warning). Only the electrical form has a documents number. The Record No. is still given and saved (documentation list, Admin counters) but not printed on this form; the dialog shows it as "Record No. (not printed)". The dialog's labels follow the fields of the template in use, so an uploaded template keeps working.
- **Instrumentation ITR** (Form Y3, 8 items, the client form of 26-Dec-2026): the instruments of every unit; select them in the E&I Register and click **Instrumentation ITR**. Unit, source, Record No. (`ITR-031-INST-001`), date and tag are filled per unit and asset. One signed document covers the 8 steps, so it is asked for when all are closed.
- **Admin → Gate forms**: source document of each unit (mechanical and electrical; the electrical form left empty prints the mechanical source, the same source document), documents number of the electrical form (each unit its own, no fallback), source of the instrumentation ITR (left empty: the mechanical one), and the Word template of each plant and form. A unit without a source prints its forms with the source empty after a warning.
- Templates are the client forms with markers: `{{UNIT}}`, `{{SOURCE}}`, `{{DOCUMENTS_NO}}` (the only ones allowed in headers/footers; `{{DOCUMENTS_NO}}` only in electrical templates, refused in mechanical ones), `{{RECORD_NO}}`, `{{DATE}}`, `{{SECTION}}` (required), `{{WORKPACK}}`, `{{DESCRIPTION}}` (tag description). The Unit ID field (`{{UNIT_ID}}`) was removed in Nov 2026: no form printed it. An upload is checked and kept as a version; download its sample, then activate it. Without an active version the built-in template is used (`src/PresApp.Api/GateForms/Resources`: work pack layout for the mechanical form of every plant, electrical form for all).

## Split equipment (grouped client tags)

Some equipment comes in the client list under one grouped tag (`P-101A/B`) but is worked on as separate equipment. **Split equipment** (asset page → Administration, roles with `assets.manage`) turns it into separate assets; equipment that is worked on as one stays as it is.

- The existing asset becomes the first part: it keeps its Equipment ID, Simpro flange, history and the readings left on it; only its tag changes (P-101A). Each other part is a new asset with the next Equipment ID and a copy of the preservation data, custom fields, groups, gate documentation and document links (files are not duplicated). E7 test values are not copied; the new parts only inherit that they need one.
- The preview proposes the tags from the grouped tag (`P-101A/B`, `P-101 A&B`, `P-101A/P-101B` → P-101A, P-101B; 2 to 6 parts) and shows every gate of every part, starting from the current values, to correct the ones that do not apply. Current Gate of a part follows its gates when they are changed. The **Client Excel** column shows what the client will see: the most advanced status among the parts (Completed > Ongoing > Hold); Not Applicable only when all parts are N/A.
- Each reading goes to one part or is copied to all of them (the copy says "Copied from P-101A/B when it was split."). A note with a part's letter or tag ("B", "P-101B") picks that part already. Latest readings are recalculated for every part.
- A part may keep the client tag as its own tag (`P-101A/B` next to `P-101C`). A client list row with that tag is still the whole item: it goes to Import issues, never into that one part. A readings or E7 file row with that tag goes to that part.
- **Add part to P-101A/B** (asset page of a part → Administration): a new part of the same client tag, at the same level as the others. The part it is opened from stays as it is (tag, gates, readings unless one is moved); the new parts start with empty gates, may be called as the client tag, and get a copy of the other data of that part. A tag already used by a part is refused. *Split this part* still splits the part itself (it gets a new tag).
- Nothing is saved until confirmed, in one transaction. If the asset changed after the preview was opened (a reading, a gate), the split is refused and the preview has to be reloaded. Every part gets a "(split)" row in its history.
- Every part keeps the client's tag (`Asset.ClientTag`). A client list loaded again with `P-101A/B` never creates it again: the row goes to Import issues. Simpro: the first part's flange gets its new tag and the new parts are created by the next sync.
- **Unit Excel**: the active parts are one row again, as the client lists them: EQUIP NO is the client tag and the hidden Key holds the ids of all the parts. Each column shows the most advanced status among the parts (Completed > Ongoing > other values > Hold > empty; Not Applicable only when every part is N/A), the highest Current Gate, the first date (Last Reading: the latest), the readings of the part measured last, and text once when the parts agree or `P-101A: … / P-101B: …` when they do not. Hold / N/A category: the same when they agree; otherwise none when a part has none, else Hold before N/A. The dashboard counts the row once.
- **Upload of a grouped row**: a cell left as the row showed it is not a change. A changed cell is never applied, since the file does not say which part it is for: each part gets an entry *Grouped: decide*, and in **Import issues** it is applied to that part ("Apply … to P-101A") or closed ("Do not apply"). Applying both is "both". The value is applied only while the part still has the value it had when the file was imported; otherwise it is a conflict.
- **By equipment / As the client** (Equipment and E&I registers, Unit overview, PDF; shown only in units with split items): "As the client" shows each split item as one row with the values of its client Excel row (same rules) and counts it once in the dashboard, so the app's figures match the client's. Each part is still opened and edited on its own; ticking the row selects all its parts, and the filters look at the row the client sees. A dashboard figure opens the register in the same view (`?client=1` / `0`). Each unit opens "By equipment" until a role with `assets.manage` makes "as the client" its default (setting `ClientTags.Grouped.{unit}`). The client Excel is always grouped.
- Readings and E7 test files are read per asset: a row with the client tag (`P-101A/B`) is not loaded, and the import says which tags to use instead (P-101A or P-101B). Searching the client tag finds every part.
- An Excel of the unit downloaded before the split only changes the first part: download a new one.
- Take a backup before splitting on the server (`deploy/sql/02-backup-jobs.sql`), and check the Simpro preview before the next sync.

## Electrical and instrumentation apart

The instrument lists are far larger than the electrical ones (Unit 541: 2,220 instruments), so the E&I dashboard counts them apart:

- **Parts**: *Instrumentation* = items of the Instrumentation discipline; *Electrical* = every other E&I item (Electrical, and the mixed E&I items, which keep their own row in the discipline table). The Unit overview E&I tab has an **Electrical | Instrumentation | Combined** switch (Electrical by default, `?part=`); figures, bars, categories and the register links follow it. The PDF takes the part on screen. The client Excel E&I Dashboard always counts every item.
- **Weighted %**: each part has its own preserved % (preserved ÷ (tags − not applicable)); the weighted E&I % = electrical % × its weight + instrumentation % × the rest (60 / 40 by default; a part without applicable tags is left out). Weight per unit, changed by `assets.manage` on the E&I tab (setting `EI.ElectricalWeight.{unit}`).
- **Daily report**: electrical only until the unit's switch *Instrumentation in the daily report* is turned on (setting `EI.ReportInstrumentation.{unit}`); then an Instrumentation row is added and its tags count in the unit % by tag.
- **Moving items to Instrumentation**: the instrument lists came with Discipline = E&I. Bulk edit → *Discipline* (permission `assets.manage`, at most 2,000 assets per run) changes it within the same register; the Equipment ID, gates, documents and Record No. stay as they are.
- **Steps of the instruments** (every unit, Dec 2026): E1–E8 are the 8 items of Form Y3 (Visual Inspection, Corrosion & Damage Check, Wiring, Glands & IP Rating, Impulse Line Tubing, Power Up & DCS Signal, Control & ESD Valves, Alarm & Trip Set Points, Functional Test & Covering; `GateSteps`). The electrical items keep their own E1–E8. An instrument is preserved with its 8 steps closed; an electrical item with E1–E7. They are stored in the same G1–G8 fields and go to Simpro as such.
- **From 10 steps to 8** (migration `Phase29InstrumentationEightSteps`): units 31, 32, 41 and 42 had a Form Y3 of 10. The 10 closed → the 8 closed; otherwise old 1, 2, 6, 7, 8, 9 → 1, 2, 4, 6, 7, 8. Every change is in the asset history (not counted as work of that day) and the old G9/G10 columns keep their values. Run `deploy/sql/05-instrumentation-steps-check.sql` before and after deploying. Excel files downloaded before cannot change the steps of the instruments: download new ones. In a template that still has E9/E10, those columns say N/A.


## Daily report (preservation part)

The general daily report is built by EPCS (activities and people) with the preservation figures from K Data. K Data gives, for one site day (the day ends at midnight UAE time):

- **Per unit**: tags, not applicable, preserved, on hold, % preserved = preserved ÷ (tags − not applicable), the same at the end of the day before, one row per discipline (Static, Rotating, Package Mechanical, Other, and Electrical — plus Instrumentation when the unit counts it, see above) with tags, preserved, on hold and gate progress (the "Overall progress" of the Unit overview), the **tags completed that day** (also by discipline, `completedByDiscipline`, in the order of the rows: the report and the card list them under each discipline, 4 per discipline then "+N more"), piping lines and lines preserved (apart, never in the %), and the unit highlights. Counted exactly like the Unit overview (Preserved = G4 N2 blanketing completed; E&I = E1–E7 closed, the E8 signed closing is not needed — *Mark as preserved* stays the official closure), each unit in its default view (by equipment or as the client).
- **Totals**: the sum of the units, by tag (not an average of unit %).
- **At the end of the day**: statuses are rebuilt from the change log, so the report of a past day does not move when work continues. Changes written by the SharePoint migration or a history import count as always there; an asset created during the day starts with the statuses it was created with, so loading new equipment is never "completed". Excel uploads count on the day they are uploaded.
- **Highlights** (Unit overview → *Daily report*, permission `report.highlights`, given to every role that edits gates or fields): important points of the unit for one day, as many as needed, today or earlier days. Removed ones are deactivated (table `UnitHighlight`). The same panel shows what the unit gives to the report: % preserved, change and tags completed.
- **Daily card** (Unit overview → *Daily report* → **Card PDF**, for the day chosen in the panel; *Piping* switch remembered in the browser): the unit's card exactly as in the general daily report of EPCS, with its activities and people read from EPCS (`GET /api/units/{id}/daily-card?date=`; EPCS answers `/api/integration/unit-activities` with the same key). Settings: `Epcs:BaseUrl` (default `http://127.0.0.1:8080`, the EPCS service) and the same `Integration:ApiKey`. Without EPCS the card goes out with a note instead of the activities.
- **Endpoints**: `GET /api/reports/daily?date=yyyy-MM-dd[&unitId=]` (signed-in users, `assets.view`; no date = yesterday). For EPCS: `GET /api/integration/daily-summary?date=` on `http://127.0.0.1:5080` with header `X-KData-Key: <Integration:ApiKey>`. Off (404) until `Integration:ApiKey` is set: on the server in `C:PresAppappappsettings.Production.json` (the only settings file a deploy keeps; `appsettings.Local.json` would be removed), in development in `src/PresApp.Api/appsettings.Local.json` (ignored by Git). Use a long random value, the same as `KData:ApiKey` in EPCS. Refused when the request comes through the Cloudflare tunnel.

## Server installation (once)

1. **Database.** In SSMS on EM-L-5236, run `deploy/sql/01-create-database.sql`. It creates the empty `PresApp` database. PresApp creates the tables on its first start; the service login is created by the install script (step 4), because the Windows account `NT SERVICE\PresApp` only exists once the service is installed.
2. **Backups.** Set the two folders at the top of `deploy/sql/02-backup-jobs.sql` and run it. It creates the SQL Agent job: full backup daily at 02:00, differential every 4 hours, 30-day retention, copy to a second location.
3. **Publish.** On the development machine: `.\deploy\publish.ps1`. Copy the `publish` folder to the server.
4. **Service.** On the server, as administrator: `.\deploy\install-service.ps1`. It installs the `PresApp` service (automatic start, restart on failure), gives `NT SERVICE\PresApp` its SQL login on the database (needs `sqlcmd`) and creates `C:\PresApp\app\appsettings.Production.json`.
5. **Cloudflare** (next section). Fill in `Auth` and `Cloudflare` in `appsettings.Production.json` and restart the service.
6. **Emergency access.** On the server: `C:\PresApp\app\PresApp.Api.exe set-emergency-password diego.perez@enermech.com`. It is used by opening `http://127.0.0.1:5081` on the server itself when the internet or Cloudflare is down.

To update to a new version, repeat steps 3 and 4. The script backs up the database before copying.

## Cloudflare

Menu names may differ slightly in the Cloudflare Zero Trust dashboard.

1. **Tunnel:** in Zero Trust → Networks → Tunnels, create a tunnel `presapp` and install the connector on the server with the command the dashboard gives (it becomes a Windows service). Add the public hostname `presapp.<domain>` → `http://127.0.0.1:5080`. Never publish port 5081. Example file: `deploy/cloudflared/config.example.yml`.
2. **Sign-in by code:** in Settings → Authentication, enable *One-time PIN*.
3. **User group:** in Access → Access groups, create `PresApp users`. PresApp keeps its e-mail list.
4. **Application:** in Access → Applications, add a *Self-hosted* application for `presapp.<domain>` with a 1-month session and an *Allow* policy that includes the `PresApp users` group. Copy the **Application Audience (AUD) tag**.
5. **Configure PresApp** in `appsettings.Production.json`:
   - `Auth:CloudflareTeamDomain` = `<team>.cloudflareaccess.com`
   - `Auth:CloudflareAudience` = the AUD tag
   - `Cloudflare:AccountId`, `Cloudflare:AccessGroupId` and `Cloudflare:ApiToken` (a token with *Access: Organizations, Identity Providers, and Groups — Edit*). With these, adding or deactivating a user in PresApp updates the Cloudflare list and revokes their sessions. Without them, the list is kept by hand in Cloudflare.

## Security in short

- One sign-in: a code sent to the e-mail (Cloudflare). PresApp checks the token signature and looks the e-mail up among its active users.
- Roles: Viewer, Field Technician, Engineer, Admin. Every endpoint requires its permission on the server.
- Every field change is written to `ChangeLog` (who, when, before, after, source) in the same transaction as the change.
- Optimistic concurrency (`rowversion`): nobody overwrites another person's change without knowing.
