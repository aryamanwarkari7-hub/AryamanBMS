# Command Palette

Status as of 14 December 2026

## Current stage

The navbar search opens a command palette with module filters, grouped results, keyboard navigation, and a preview with an Open button. It searches available navigation pages in the browser and queries the app for matching records as the user types.

| Search | Matches | Opens |
| --- | --- | --- |
| `page:` | Navigation pages available in the sidebar | The matching page |
| `project:` | Active, accessible projects by code or name | Project Dashboard |
| `task:` | Active tasks in accessible projects by code or title | Task Details |
| `employee:` | Employees by code, name, or official email for Admin, HR, and Master | Employee Details |
| `attendance:` | Active employees by code, name, or official email for Admin, HR, and Master, with an optional date | Attendance Register |
| `leave:` | Leave applications by application number or prefix | Leave Application Details |

Typing without a prefix searches across the available types. For example, enter `PMS`, `TASK-004`, `EMP1`, or `LA00027` directly. Enter `EMP1 2026-12-03` to search Attendance for that date. Prefixes are optional and narrow the search to one type. Record queries accept 2 to 80 characters. Leave search puts an exact application number first. Admin, HR, and Master can search across employees. Employee accounts can search applications linked to their own employee record.

The Attendance result opens the Register for the selected employee's exact ID. When supplied, the date sets both date filters. The exact employee filter carries through pagination and Excel export. Editing the Employee search field switches back to partial matching.

## Expanded record search

| Module | Search directly |
| --- | --- |
| Accounts | Invoice, purchase order, receipt, credit note, debit note, vendor payment, or expense voucher reference. Client and vendor names or codes. Proposal numbers or titles, template names, document names or references, notice subjects or references, client communication subjects, and office asset codes or names. |
| Projects | Risk title, meeting title, project communication subject, task code or title for updates, or project flow stage name. |
| Administration | Letter number, employee code or name for salary advances and settlements, or payment batch reference or period such as `Dec 2026`. Enter a date such as `2026-12-03` for Daily Work Reports and Comp Off. |
| My Workspace | A bare ISO date for your Daily Work Reports, Comp Off, or off-day work, or an expense voucher reference for your own vouchers. |
| Master Setup | `Sync #1` opens the matching Sync Run for Admin. |
| Salary and payslips | `salary EMP1 Dec 2026` finds a salary record for Admin or HR. `payslip Dec 2026` finds your own released payslip. |

New record results follow the destination's role or ownership checks. Project flow results are scoped to users who can manage the project. Results open Details where available or open the existing register filtered to that record. The palette returns identifying fields and leaves payroll amounts and document contents on the destination page.

## Verification

- Project and task search returned results for `project:PMS` and `task:develope`.
- Employee search returned an exact match for `employee:EMP20` and exact and partial matches for `employee:EMP1`.
- Attendance search returned results by employee code and name with a selected date. The Register opened on 3 December 2026. The exact-employee fix built successfully and still needs a documented browser retest.
- Leave search returned `LA00027` with Privilege Leave in the preview. The user confirmed the feature works. Verification with a separate employee account remains open.
- Sync Run, Salary Record, and My Payslip searches were verified in the browser before the expansion.
- Browser and role-by-role checks for the expanded lookup set are pending.

## Implementation and next checks

- The palette uses sidebar links for page search and live database queries through `CommandPaletteController.Search` for record search. No dedicated search index has been introduced.
- Retest `attendance:EMP1 2026-12-03`. Open the exact match and confirm that the Register and Excel export include only EMP1 for that date.
- Test leave search as an employee with one application they own and one owned by another employee. Confirm the search returns only their own application.
- Measure query performance with representative record volumes before deciding whether to add database indexes.

## Files

- [CommandPaletteController.cs](../AryamanBMS/Controllers/CommandPaletteController.cs) handles record queries and result links.
- [CommandPaletteRecordSearch.cs](../AryamanBMS/Services/CommandPaletteRecordSearch.cs) handles expanded module lookups.
- [command-palette.js](../AryamanBMS/wwwroot/js/command-palette.js) handles page matching, record requests, grouping, previews, and keyboard controls.
- [_CommandPalette.cshtml](../AryamanBMS/Views/Shared/_CommandPalette.cshtml) and [command-palette.css](../AryamanBMS/wwwroot/css/components/command-palette.css) define the palette markup and styling.
