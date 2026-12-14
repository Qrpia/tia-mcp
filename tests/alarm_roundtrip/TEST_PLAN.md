# Test: Program_Alarm texts survive changes made through the server

Run on a **copy** of a project, in TIA Portal V20, with the server registered in Claude Code.
Record every result in the table at the end. A step counts as passed only when it was actually run.

## Setup

1. In TIA Portal create `FB_McpAlarmTest` (SCL, optimized) in the PLC.
2. Static: `alarm1 : Program_Alarm;` and `value : Int;`. Code:
   ```
   #alarm1(SIG := #value > 10, SD_1 := #value);
   ```
3. In the FB's alarm properties set the text of `alarm1` to `MCP test alarm 42, value @1%d@` (note the languages you fill).
4. Compile, save. Call one instance of the FB from OB1 so that an instance DB exists.
5. Before the first step: `audit-stub.ps1` must report OK, and `tia_status` must show `PublicAPI\V20`.

## Steps

0. **Where are the texts?** `export_block_xml(block="FB_McpAlarmTest", path="C:\temp\fb_alarm.xml")`.
   Open the file and find `MCP test alarm 42`. Paste the surrounding XML (the `Member Name="alarm1"` element and
   whatever holds the text) into the results. This decides whether XML carries alarm texts at all.
   *If the text is not in the XML, steps 1–3 cannot pass and import_block_xml must report "could NOT be verified".*
0b. **SCL guard still holds.** `export_block_scl` → `import_scl` with that source → refused with a pointer to the XML route,
   project unchanged.
1. **Unchanged round trip.** `export_block_xml` → `import_block_xml(xml_path="C:\temp\fb_alarm.xml", overwrite=true)` → `compile`.
   Expected: import OK, alarm report lists the text as `same`, no `LOST`; compile without errors; in TIA the alarm text is
   `MCP test alarm 42, value @1%d@`.
2. **Code-only change.** Edit only the code in the XML (e.g. add one assignment `#value := #value;` as a token/network change,
   or easier: change it in TIA in a second copy and export), import with `overwrite=true`, `compile`.
   Expected: the change is in the block, alarm text `same`, no `LOST`.
3. **Intended text change.** In the XML change the alarm text to `MCP test alarm 43, value @1%d@`, import with `overwrite=true`.
   Expected: report lists it as `CHANGE ... -> 'MCP test alarm 43 ...'`; a new `export_block_xml` contains the new text.
4. **No overwrite.** `import_block_xml(..., overwrite=false)` for the existing block.
   Expected: refused, names `FB_McpAlarmTest`, nothing changed (no backup is created by this call if it is the first write).
5. **Malformed XML.** `import_block_xml(xml_text="<Document><x>", overwrite=true)`.
   Expected: refused as not well-formed, project unchanged.
6. **Instance texts.** After steps 1–3 open the instance DB of FB_McpAlarmTest in TIA: instance-specific alarm texts (if any)
   are unchanged.

## Results

| Step | Run on | Result | Notes / output excerpt |
|---|---|---|---|
| 0 | TIA V20, BKU-HP, Projekt_Test, 2026-12-14 | **FAILED premise** | After typing "MCP test alarm 42, value @1%d@" in TIA, the exported XML differs only in `<Created>`. Member: `<Member Name="alarm" Datatype="Program_Alarm" Version="1.0"><AttributeList><BooleanAttribute Name="SetPoint" SystemDefined="true">true</BooleanAttribute></AttributeList></Member>`. No alarm text anywhere in SimaticML (ExportOptions.None). |
| 0b | TIA V20, BKU-HP, Projekt_Test, 2026-12-14 | passed | import_scl of the exported source refused: "Import REFUSED to protect Program_Alarm texts…" |
| 1 | TIA V20, BKU-HP, Projekt_Test, 2026-12-14 | **FAILED: text lost** | import_block_xml(overwrite=true) of the unchanged XML, compile 0 errors, then the alarm text in TIA was EMPTY (confirmed by Bartek). Verification export also failed ("inconsistent block", fixed in 717453b). import_block_xml now refuses Program_Alarm blocks. |
| 2 | | not run | |
| 3 | | not run | |
| 4 | TIA V20, BKU-HP, Projekt_Test, 2026-12-14 | passed | "Block 'FB_McpAlarmTest' [FB 1] already exists… Nothing was changed." |
| 5 | TIA V20, BKU-HP, Projekt_Test, 2026-12-14 | passed | malformed XML rejected: "not well-formed XML" |
| 6 | | not run | |

## Findings 2026-12-14 evening (TIA V20, BKU-HP, Projekt_Test, run with a separate probe tool)

| Check | Result |
|---|---|
| Alarm text, class, priority in block XML, any ExportOptions (None/WithDefaults/WithReadOnly/both) | not present |
| `Project.ExportProjectTexts(file, en-US, en-US)` | contains `<FormattedUserAlarmTextCategory>` rows, e.g. `Projekt_Test\PLC_1\Program blocks\FB_McpAlarmTest\alarm\Alarm text` = `MCP test alarm 42, value @1%d@` (type) and `...\DB_McpAlarmTest\alarm\Alarm text` (instance) |
| `import_block_xml(overwrite=true)` of FB_McpAlarmTest | type and instance text empty afterwards |
| `ImportProjectTexts` of the file exported BEFORE the import | instance text back; FB rows rejected ("cannot be processed"): the FB got new internal IDs |
| Export current texts, copy old values by ViewPath, `ImportProjectTexts(file, true)` | both texts back, state Info (confirmed in TIA by Bartek) |
| Alarm class "Acknowledgement" and priority set in FB_McpAlarmTest | reset to defaults by the import; not in any export, not in GetAttributeInfos of FB or instance member; no public V20 API |
| `PlcAlarmTextProvider` (PlcSoftware service), IncludeAlarmClass | instance rows only: Location, Alarm name, Alarm class, texts per language |
| Instance text "Instance override 99" + instance class "No Acknowledgement" set through `ImportInstanceTextsFromXlsx` on `DB_McpWrapTest` (`al1\alarm`, multi-instance of FB_AlarmWrap) | import OK |
| Replace FB_McpWrapTest (calls FB_AlarmWrap as multi-instance) by XML, code change | wrapper texts and instance text + class unchanged |
| Same, with an interface change (new static member) | instance text + class unchanged |

## Steps for the new server build (alarm text snapshot/restore, Direct/Indirect rule)

A new build attaches only after its Openness access prompt in TIA is confirmed (once per build).

W1. `import_block_xml` of FB_McpWrapTest (alarms only through multi-instance) with a code change → allowed; report shows 0 LOST.
W2. `import_block_xml` of FB_McpAlarmTest (declares Program_Alarm) → refused, names the block, nothing changed.
W3. Same with `accept_alarm_settings_reset=true` → imported; report lists the FB type text and the DB_McpAlarmTest text as `restored`; check in TIA.
W4. `import_scl` of `DATA_BLOCK "DB_McpWrapTest"` (regenerates the instance DB) → instance text and class `unchanged` or `restored`.
W5. `import_scl` of FB_McpWrapTest with a code change → allowed, 0 LOST.
W6. In TIA: FB_AlarmWrap still has class Acknowledgement and priority 7 after W1–W5.

| Step | Run on | Result | Notes |
|---|---|---|---|
| W1 | | not run | |
| W2 | | not run | |
| W3 | | not run | |
| W4 | | not run | |
| W5 | | not run | |
| W6 | | not run | |
