# Leave, attendance, and Sync behaviour audit

**Updated 10 December 2026.** This update distinguishes implementation, build verification, and production checks.

This reference describes the current workspace source and separately records production checks reported during the December 2026 rollout. It follows a leave request and an attendance entry through their respective sync paths, then lists the conflicts that matter for payroll. Source links point to repository files and method names are provided for navigation. Policy decisions and production data still need confirmation where identified.

## 1. Leave

The controller maps applicants to their employee record, calculates working days server-side, checks overlaps and leave-type eligibility, and records a pending request. Admin and HR approval allocate paid and unpaid days, consume Comp Off where applicable, and update attendance. Approved requests support cancellation of selected days. [LeaveApplicationController.cs](../AryamanBMS/Controllers/LeaveApplicationController.cs#L401)

- **Implemented — Approval saves together.** The approval path stages the application, attendance, and Comp Off updates and saves them with the daily allocations through the shared EF context. The employee notification follows the save. A failed save and safe retry remain to be exercised in a test database. [Approval](../AryamanBMS/Controllers/LeaveApplicationController.cs)
- **Implemented policy — Missing attendance after cancellation is reported.** Approval can override an existing attendance row. Cancellation retains the existing deletion rules for matching generated Leave rows. The success message lists past or current working dates without a remaining attendance record, with each weekday and date. Restoring pre-approval attendance was deferred by decision. [Cancellation](../AryamanBMS/Controllers/LeaveApplicationController.cs)

Verify a failed per-day write, approval and cancellation of a converted Absent record, partial cancellation, complementary half-day sessions, and Comp Off credit consumption and reversal.

### Leave types, lifecycle, and balances

| Area | Current behaviour and checks |
| --- | --- |
| Application | Full-day requests use working dates. Half-day requests use a session and count 0.5, with overlap checks against existing Pending/Approved applications. The day calculator is a preview. The POST recalculates days and validation server-side. |
| Approval | Admin/HR approval determines the payable allocation, updates the header and attendance, rebuilds daily entries, and notifies the employee. Rejection is a separate review outcome. Employee withdrawal of pending leave and cancellation of approved leave are separate paths. |
| Regular paid leave | The regular pool has 18 days annually and 1.5 days per eligible month. Joining date, carry-forward, usage, pending reservations, and entitlement to date affect different displayed balances. Check earned-to-date availability separately from the full-year figure. |
| Birthday Leave (BDL) | Separate annual allocation, requiring a date of birth and generally one day on or after the birthday within the same financial year. Pending/Approved requests matter in duplicate validation. Check leap-day birthdays, birthday on an off-day, and cancellation/reapplication. |
| Comp Off (COMP) | Separate credit and usage records, with availability, expiry and pending requests affecting eligibility. Approval consumes credits and cancellation reverses applicable usage. Verify credit restoration and expired-credit handling independently of regular paid leave. |
| Date-level cancellation | Selected active day IDs move to CancellationRequested. Until approval they still count. On approval the selected days become Cancelled and remaining days stay active. With remaining days, the parent stays Approved; when all are cancelled it becomes Cancelled. Rejecting the cancellation restores the selected days to Active. Admin/HR can initiate and review from the management list. |
| Paid Leave Balance and passbook | Regular usage in the Admin register, popup, and employee passbook now uses `LeaveUsageCalculator`. The helper counts Active and CancellationRequested daily allocations within the requested range. For an application with zero daily rows, its entire stored total belongs to the period containing its start date. Popup dates still identify the parent application. BDL/COMP have separate accounting. |
| Carry-forward and configuration | Admin/HR can maintain carry-forward and leave types. Rollover computes prior-year unused regular entitlement and calls full Sync. Review balance mutations against role access and before using them as read-only verification controls. |

The updated usage helper fixes reporting for daily allocations. It does not migrate legacy applications to daily allocations. Pending request totals and some operational allocation/birthday paths still filter by parent start date. Review a request that spans March 31 and an application that mixes cancelled and active dates on each screen individually.

Sources [Leave application controller](../AryamanBMS/Controllers/LeaveApplicationController.cs), [Leave list](../AryamanBMS/Views/LeaveApplication/Index.cshtml), [Leave usage calculator](../AryamanBMS.Business/Services/LeaveUsageCalculator.cs), [Comp-Off credit controller](../AryamanBMS/Controllers/CompOffCreditController.cs), [Leave type controller](../AryamanBMS/Controllers/LeaveTypeController.cs).

## 2. Sync Leave

Attendance, Salary, and the paid-leave register can run a financial-year sync. For each employee, sync cleans up orphaned generated attendance, builds approved applications for eligible manual Leave attendance, reallocates day-level paid leave, and updates the balance. The financial-year entry point then recalculates existing mutable salary records. [Employee sync](../AryamanBMS.Business/Services/LeaveAttendanceSalarySyncService.cs#L198) · [Financial-year sync](../AryamanBMS.Business/Services/LeaveAttendanceSalarySyncService.cs#L121)

- **Implemented — Salary proration uses saved earnings baselines.** Excel import captures earnings against the imported payable days, and a deliberate earnings edit can refresh that reference at positive payable days. Sync uses the saved reference when payable days change. The zero-day recovery and deduction review are covered in Section 4.
- **Partially addressed — Full-year Sync reports the failed stage.** Each employee still commits independently. Sync reports the completed employee count when an employee fails, or reports a salary-phase failure after employee reconciliation. The failure is logged and shown as an error in the calling pages. Rollover saves carry-forward before invoking Sync. Durable run history and resumable checkpoints remain open.
- **Implemented — Manual leave import resolves types per row.** Missing default PL no longer blocks explicit BDL or COMP. Unavailable types are reported with the employee, date, and attendance ID. Birthday eligibility and Comp Off credit checks still apply. An insufficient Comp Off credit error rolls back the current employee transaction. [Manual attendance import](../AryamanBMS.Business/Services/LeaveAttendanceSalarySyncService.cs)

Verify a March–April application in both years, repeated sync with unchanged inputs, a manual attendance correction, interruption before the salary phase, positive-to-zero-to-positive pay days, and skipped finalized and paid records.

### Manual leave, allocation, and retry behaviour

1. Full-year Sync resolves the April–March year, loops through eligible employees, and then runs salary reconciliation. Carry-forward edits can call single-employee Sync. That path runs leave and attendance reconciliation without the final full-year salary phase.
2. Within the employee transaction, Sync cleans up generated leave attendance, imports eligible manual L/Leave rows as approved applications, reallocates regular leave in date order, processes Birthday Leave and Comp Off separately, and persists a balance. Cross-year requests rebuild the selected date range and refresh the parent totals from daily rows. Regular usage totals read the shared range helper.
3. Import resolves type and available benefit, tests existing approved coverage, and creates linked SYNC applications. A P row with 0.5 never enters this import. Approved half-day leave and manual half-day work inform attendance classification through separate records.
4. Duplicate control checks `SourceAttendanceId`. Existing non-correction applications, including deliberate cancellations, block import. Applications cancelled by the exact automatic edit remark permit a replacement whose number includes the previous correction ID. This recognises historical corrections carrying the same remark. An altered remark changes the classification, and the in-memory guard alone does not establish safety under concurrent Sync requests. The two-run correction test is pending.

Sources [Sync service](../AryamanBMS.Business/Services/LeaveAttendanceSalarySyncService.cs), [Attendance controller](../AryamanBMS/Controllers/AttendanceController.cs), [Leave application controller](../AryamanBMS/Controllers/LeaveApplicationController.cs).

## 3. Attendance

### Records, calendar, and ownership

- The stored attendance row has an employee, date, status, day value, optional punches and location, remarks, and off-day or checkout-correction fields. The register recognises `P` (Present), `A` (Absent), `L` (Leave), `OD` (On Duty), `H` (Holiday), `WO` (Week Off), and `M` (Missing). A derived calendar row has ID 0 and a recorded value of 0. Missing means the register found no saved row for an eligible working date. Absent is an attendance classification.
- Calendar order is active date override, active database holiday, configured holiday, configured weekly off, numbered Saturday schedule, then ordinary working day. A configured weekly off takes precedence over the Saturday schedule. Calendar changes can affect historical virtual rows and calculated totals when rerun. Calendar rules and employment dates are inputs to reporting, so compare them before reconciling with a spreadsheet.
- Self-service resolves the employee through the signed-in account. Admin and HR can create and edit persisted rows. The Register action itself inherits the controller's role authorization, which includes Employee, while Excel is Admin/HR and Summary and Details are Admin/HR/Master. Role visibility in the sidebar is separate from action authorization. Review the Register's direct-route policy against the intended Admin workflow. The Delete confirmation GET is Admin/HR, while its POST lists Admin/HR/Master. Reconcile those two role declarations.

Sources [Attendance controller](../AryamanBMS/Controllers/AttendanceController.cs), [Working day service](../AryamanBMS.Business/Services/WorkingDayService.cs), [Register view](../AryamanBMS/Views/Attendance/Register.cshtml).

### Employee punches and corrections

| Flow | What code does | Gap or verification |
| --- | --- | --- |
| Check in | Requires Office or Site, a mapped employee, and approved off-day work if the date is a holiday or weekly off. Rejects approved leave and non-P existing status. An existing P without a check-in gets the current time and value 1. New rows are P with value 1. | Punching an existing manually entered 0.5 P can raise it to 1. The approved-leave guard returns a Boolean for any uncancelled daily leave and does not distinguish a half-day session from a full day. |
| Check out | Requires a mapped employee, applicable off-day approval, no blocking approved leave, an existing row, no prior checkout, and a Daily Work Report for that date. Sets the current time. | The controller checks for a row and rejects L, but does not explicitly require that the row contains a check-in. The same Boolean leave guard can block checkout for a valid half-day work/leave combination. |
| Remarks and late checkout | Employee actions resolve the signed-in employee. The late-checkout workflow is reviewed through Admin/HR Edit, where keeping pending, approving a verified checkout time, and rejecting are distinct choices. | Verify a pending review is still visible after a validation error and test backdated entries with zero or one punch. Worked hours depend on punches and are distinct from recorded day credit. |

Sources [Attendance controller](../AryamanBMS/Controllers/AttendanceController.cs), [Leave application repository](../AryamanBMS.Repositories/Implementations/LeaveApplicationRepository.cs), [Attendance edit form](../AryamanBMS/Views/Attendance/Edit.cshtml), [Off-day work controller](../AryamanBMS/Controllers/OffDayWorkController.cs).

### Manual and backdated attendance

- Create rejects future dates, an existing employee/date, and incompatible approved leave. Day value normalises to 0.5 only when exactly 0.5 is submitted, otherwise to 1. Manual L requires PL, BDL or COMP. The ordinary Create branch clears both punches. Manual off-day work requires matching holiday/weekly-off type and ordered punches, then forces full-day P. The approved-leave conflict check runs before that status and value coercion, so review combinations submitted through that branch.
- Edit loads the existing record by ID and rehydrates employee information before validation failures. It checks future dates, time ordering, duplicate employee/date, leave type and leave conflicts. On a date/status/type/value change, it looks up the current approved application linked to that attendance ID. A transaction cancels the generated leave and day rows, reverses associated Comp-Off where applicable, and saves the attendance correction. The cancellation remark identifies the correction to Sync.
- Conflict checks for P/A/OD allow two portions when their combined value fits in one day. The L branch bypasses this check. An overlapping approved application can therefore coexist with an input marked L until the later reconciliation path evaluates it.
- The duplicate status dropdown was removed and validation errors are visible. Saving a backdated change and confirming the linked replacement still needs an end-to-end test. Synthetic rows cannot be edited as saved records. The delete action removes attendance and sends a notification; it does not explicitly run the edit cancellation/reversal workflow. Test deletion of a linked manual L separately before relying on its balance impact.

Sources [Attendance controller](../AryamanBMS/Controllers/AttendanceController.cs), [Attendance edit form](../AryamanBMS/Views/Attendance/Edit.cshtml).

### Register, Excel, employee monthly view, and summary

| Surface | How it is derived | Discrepancy to watch |
| --- | --- | --- |
| Register | Builds records over the selected period clipped to joining/last-working dates. Prefers a saved record with a check-in and then the highest ID if duplicates exist. Where eligible and missing, synthesises H/WO/M. Status filtering happens before sorting and pagination. | The display is computed. Fix an actual saved record via its ID. For a synthetic missing entry, inspect the date and calendar and add attendance if appropriate. |
| Register half-day split | For a saved P with value 0.5, the controller loads overlapping approved leave and resolves dated allocations using the summary calculator helper. Up to 0.5 goes to paid/unpaid leave and any remaining portion to Absent. A matching secondary status also qualifies the row for the Absent or Leave filter. | This enrichment is specific to stored P at 0.5. Other statuses, and P converted to L elsewhere, do not use this display branch. An unfiltered register shows one row per date. |
| Excel | Reuses the same display builder, half-day helper, and filter with the export's own ordering. Status describes the split as text and Recorded Day Value retains the saved number. | Production check passed for A004. Consumers summing the numeric Recorded Day Value should distinguish it from the full day's classified portions or payroll totals. |
| My Monthly | Builds its own self-service month grid with a monthly summary and a separate paid balance calculation. | It does not use Register's half-day filter/rendering. Its as-of balance method still selects leave by application start date and sums parent totals and pending days, separately from the updated Leave passbook. Cross-year, partial cancellation, and cut-off comparisons can diverge. |
| Attendance Summary and Salary Attendance Summary | Shared calculator uses attendance, approved leave, calendar, and eligibility to calculate present, on-duty, paid leave, holidays, weekly offs, unpaid leave, absent and missing. Payable days add the paid categories. Unpaid/LOP adds unpaid leave, absences and missing. | A missing record can reduce pay without being a recorded absence. Attendance percentage and payable days are different measures. Current-month calendar totals may include future holidays/weekly offs while missing is only counted through today. |

The Register split caps leave at the remaining half-day. The summary looks at total approved leave first in its leave branch and can classify a legacy conflict differently, for example P 0.5 alongside active full-day leave. Summary also supplies default Present for the other part of a half-day leave unless the raw attendance status indicates Absent or On Duty. A record with no evidence of work can therefore display paid/working credit in the totals. Treat this as a policy question before changing the calculator.

Sources [Attendance controller](../AryamanBMS/Controllers/AttendanceController.cs), [Register view](../AryamanBMS/Views/Attendance/Register.cshtml), [Attendance summary adapter](../AryamanBMS/Services/SalaryAttendanceSummaryService.cs), [Shared attendance calculator](../AryamanBMS.Business/Services/AttendanceSummaryCalculator.cs).

## 4. Sync Attendance and payroll

The Attendance Register, Attendance Summary, and Salary Index all invoke `SyncAllAsync` for an April–March financial year. The month on Summary or Salary selects the financial year. The service processes eligible employees, reconciles approved leave with attendance and leave-day records, then recalculates existing salary rows for the year. Finalized and paid salaries are skipped. The action does not generate missing salary records. Recent history includes the original service (`1b2ec1b`), the salary sync (`3202948`), and backdated half-day reconciliation (`5b485a9`). See `AttendanceController.cs:838`, `SalaryController.cs:61`, and `LeaveAttendanceSalarySyncService.cs:121` and `:1055`.

| Area | Current behaviour | Follow-up |
| --- | --- | --- |
| Verification | Sync returns a Verified record to Draft and clears verification when the compared attendance or salary figures change. Finalized and paid records are skipped. | Test changed and identical runs. Review statutory deductions when the earnings basis changes. |
| Earnings baseline | Sync uses the saved earnings multiplied by new payable days divided by baseline payable days. A missing or invalid baseline skips the pay-day correction and adds a review detail and salary remark. | Test positive-to-zero-to-positive recovery. Recover older baselines from trusted source records. |
| Partial completion | Each employee commits separately. The salary phase saves its staged updates at the end. Failure messages identify the stage reached and the employee count where available. | Test interrupted runs. Durable run history, checkpoints, and resumable retries remain open. |
| Confirmation scope | Attendance, Salary, and Paid Leave Balance confirmations identify the full financial year and eligible salary recalculation. | Check the confirmations after deployment. |
The summary currently credits pay days for present, on-duty, holiday, weekly-off, and paid-leave days. Unrecorded future working days contribute no pay days and no missing days. The resulting number can combine recorded work with future calendar credits, so a current-period salary total should carry an as-of date and a clear definition before it is treated as a month-end forecast. `AttendanceSummaryCalculator.cs:206–225`. Verify the agreed projection convention with HR using an in-progress month containing a future holiday and an unrecorded future working day. These findings were verified in source and history. No live payroll records were modified.

### Attendance reconciliation and provenance

- For each approved leave, Sync resolves dates in the financial year. It skips the original linked manual attendance row. Where a row is missing it can insert L. Where L already exists, it updates only when the remarks prefix matches the same application. Other existing statuses are generally left in place in this write phase. An approved full day overlapping a saved Absent row is reported as a conflict. This means a saved absence can survive Sync while the summary still classifies the day as leave until the approval is corrected.
- Cleanup considers L/Leave rows whose remarks begin with `Leave: `. It protects linked source IDs and removes a candidate when no approved application still covers the date. Date coverage by a different approved application can keep a row with a stale remark. Remarks are a fragile substitute for an explicit generated-row owner or a record of the previous attendance value.
- Working-date reconstruction considers calendar and P/OD overrides. A single-day fallback can include a date outside the working calendar. Approval, dated cancellation, cleanup, and summary each use their own precedence at some points. Compare the saved row, active dated allocation, and summary contribution when diagnosing a mismatch.
- The register's approved allocation lookup and the calculator exclude Cancelled daily rows. Legacy range fallback is used when the application has no daily rows. If there are dated records, a cancelled date stays excluded even when the parent is still Approved. This is the case verified for Shamal.
- Operationally, a financial year selected via a month is still a full-year write. View a summary or export to inspect numbers and use Sync for reconciliation when those writes are intended.

Sources [Sync service](../AryamanBMS.Business/Services/LeaveAttendanceSalarySyncService.cs), [Attendance controller](../AryamanBMS/Controllers/AttendanceController.cs), [Shared attendance calculator](../AryamanBMS.Business/Services/AttendanceSummaryCalculator.cs), [Salary controller](../AryamanBMS/Controllers/SalaryController.cs).

## 5. Verification and remaining work

| Scenario | Status | Expected or follow-up |
| --- | --- | --- |
| Bhagyashri A004, April 16–17 | Production verified by the user | Both dates appear once under Absent in the register and Excel. Each is 0.5 Present + 0.5 Absent with 0.5 recorded value. The paid usage popup lists 9 days and neither date. |
| Shamal A016, LA00016 | Production correction verified by the user | September 18–19 cancelled, September 15–17 retained. September total 4 paid leave and 2 absences. Reconcile any separate Missing day by date. |
| Backdated manual Leave correction and two Sync runs | Pending | SAVE persists. Old approved link becomes cancelled. One approved replacement after the first run and still one after the second. Also verify a deliberate cancellation remains cancelled and repeat a second correction against the replacement. |
| Financial-year boundary | Pending | A March 31/April 1 request with daily allocations counts one date in each FY. Compare Admin Used Paid, usage popup, employee passbook, Sync result, and the separate My Monthly balance. Test a mixture of legacy and daily applications. |
| Half-day with approved paid or unpaid leave | Pending | Verify register, both filters, export, shared summary, daily ledger, and employee punches. Test complementary sessions, pending approval, and partial cancellation. |
| Cancellation leaves a working date without attendance | Pending test | Verify the warning lists the weekday and date after save. Preserve the agreed override behaviour and confirm a date with a saved attendance row is excluded. |
| Payroll and retry | Build verified, runtime pending | Test Verified, Finalized and Paid rows, zero-day recovery, legacy baseline skips, and interrupted Sync on test data. |
| Other boundaries | Pending | Test joining and last-working dates, weekend/holiday overrides, backdated single off-day leave, missing default PL, duplicate rows, role checks, and invalid edit redisplay. |
| Admin backdated leave and preview | Submission verified, date refresh pending browser verification | Admin selects the employee and the shared form refreshes the balance cards for selected dates and duration. Verify Birthday Leave, Comp Off expiry, and preservation of the entered reason. |
| Pranoti A032, April 2026 | Reconciled against Excel salary sheet | 27.5 days including weekly offs, 1.5 paid leave days, 1 absence, and 29 payable days. Broader workbook reconciliation remains open. |

### Deployment and remaining engineering work

- Ensure the target MySQL schema has `tableleaveapplications.SubmittedBy` and the ten nullable `Baseline` columns on `TableSalaryRecord` before deploying the updated application.
- The last recorded solution build passed with zero warnings and zero errors. The payroll and partial-failure changes still need runtime verification in a test database.
- Keep durable Sync history and restart checkpoints, half-day punch restrictions, and My Monthly balance alignment open. The broader Excel comparison and two-run backdated Sync checks are deferred.

### Review evidence

The review used the local code-review graph to locate Sync implementation nodes, then checked the current workspace source and local Git history. Relevant commits include `3202948` (salary/leave/attendance sync), `8498118` (backdated Birthday Leave and Comp Off sync), `211d8ec` (future-date guard), and `5b485a9` (backdated half-day conversion). Working-tree changes are included when present. Production observations above are user-reported. This is a documentation-only review with no build, live Sync, or payroll changes performed.
