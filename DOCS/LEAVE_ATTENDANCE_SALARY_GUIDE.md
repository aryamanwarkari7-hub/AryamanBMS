# AryamanBMS — Leave, Attendance & Salary Guide (Basics to Advanced)

This document explains how **Leave Applications, Attendance, Pay Days, Salary, and Payslips** work together in AryamanBMS, including all synchronization and edge-case rules.

---

## 1. Financial Year & Core Structure

- **Financial Year (FY):** Runs from **1 April to 31 March** (e.g., `FY 2026-27` = `01-Apr-2026` to `31-Mar-2027`).
- **January – March Mapping:** Any date or salary month in **Jan, Feb, or Mar** belongs to the previous calendar year's Financial Year (`month < 4 ? year - 1 : year`). For example, **February 2026** belongs to **FY 2025-26**.
- **Employee Eligibility Window:** Employees are evaluated from their `JoiningDate` through `LastWorkingDate` (if inactive/resigned) or the end of the selected period. Former employees (`IsActive == false`) who worked during the FY are included in summaries and Sync.

---

## 2. Paid Days

Regular paid leaves share **one unified pool per Financial Year** (separate leave types like Casual/Sick/Privilege classify the reason, not separate pools).

### A. Annual Entitlement & Proration
- **Full Year:** **18 days** per Financial Year (**1.5 days/month**).
- **Mid-Year Joiners:** Prorated from `JoiningDate` to `31 March`:
  - Joining on or before the **15th** of a month: **1.5 days** for that month.
  - Joining after the **15th** of a month: **1.0 day** for that month.
  - Capped at **18 days** per FY.
- **Non-Eligible Employees (`IsEligibleForPaidLeave == false`):** Receive `0` regular paid leave entitlement (regular leaves become Unpaid).

### B. Full Carry-Forward (Previous FY → New FY)
- **Automatic on Sync (Option A):** When Sync runs for a Financial Year and an employee has no `LeaveBalance` record yet for that year, Sync automatically calculates **100% of unused paid leaves** from the previous FY:
  $$\text{Carry-Forward} = \max(0,\; \text{PrevCarryForward} + \text{PrevProrated} - \text{PrevPaidUsed})$$
- **Manual Preserved:** If HR has already saved/edited `CarryForwardDays` in **Paid Leave Balance Register**, routine Sync preserves HR's value and updates `AllocatedDays`, `UsedDays`, and `BalanceDays`.
- **Explicit Rollover Button (Option B):** On **Paid Leave Balance Register**, clicking **Roll Over Previous FY** recalculates carry-forward from the prior FY for all eligible employees and re-syncs the target FY.

### C. Special Paid Leave Pools (Separate from the 18-Day Pool)
- **Birthday Leave (`BDL`):** **1 extra paid day** per Financial Year; does **not** reduce the 18-day regular pool.
- **Comp Off (`COMP`):** Earned by working on a Holiday or Weekly Off (via Comp-Off Credit requests). Approved `COMP` leaves are **paid** (`PaidDays = workingDays`, `UnpaidDays = 0`) and do **not** reduce the 18-day pool.

### D. Chronological Allocation
- During Sync, all **Approved** regular leaves in the FY are processed in **date order (`FromDate`)**.
- Earlier leaves consume the available pool (`CarryForward + Prorated`) first; once the pool hits `0`, later leaves automatically become Unpaid.

---

## 3. Unpaid Days

A leave or absence becomes **Unpaid** (reducing `PayDays` and `NetSalary`) in any of these cases:

1. **Pool Exhausted:** Regular approved leaves exceeding `CarryForward + Prorated` have their overflow assigned to `UnpaidDays`.
2. **Non-Eligible Employees:** Regular leaves for employees with `IsEligibleForPaidLeave == false` are `100%` unpaid.
3. **Marked Absent (`A`):** Explicit Absent entries in Attendance (`1.0` full day or `0.5` half-day).
4. **Missing / Unmarked Working Days:** Past or today's working days with **no** Attendance row and **no** Approved leave (future dates in the month are **not** counted as missing).

$$\text{Total Absent Count} = \text{Marked Absent} + \text{Missing Days} + \text{Unpaid Leave}$$

---

## 4. Leave Applications

### A. Lifecycle & Statuses
- **Apply → `Pending` → `Approved` / `Rejected` / `Cancelled`.**
- Only **Working Days** inside the date range are counted (Holidays and Weekly Offs inside a leave range are skipped automatically, except single-day fallback).
- **Half-Day Leaves (`IsHalfDay = true`):** Locked to **`0.5` day**.

### B. Manual Attendance `L` Auto-Sync
- If HR/Admin marks an employee as **Leave (`L` / `Leave`)** directly in the **Attendance Register** without creating a Leave Application:
  - During **Sync**, any manual `L` row on a **Working** day without an overlapping `Approved` Leave Application automatically generates an **`Approved` Leave Application** (`SYNC-{EmployeeId}-{yyyyMMdd}`, `0.5` for half-day or `1.0` for full-day, using the active regular leave type such as `PL`).
  - It then consumes the employee's 18-day paid pool chronologically (and overflows to Unpaid if exhausted).
  - *(Note: Special leaves like `BDL` and `COMP` must still be submitted as `BDL`/`COMP` Leave Applications.)*

### C. Year-End Crossover Leaves (March 31 → April 1)
- A single Leave Application spanning across Financial Years (e.g., `30-Mar` to `02-Apr`) is **split per Financial Year** using `LeaveApplicationDays`:
  - Working days in `Mar` consume the ending FY's pool.
  - Working days in `Apr` consume the new FY's pool.
  - Monthly Attendance Summaries and Salary Sync read exact per-date `LeaveApplicationDays.PaidDays` rather than averaging across both years.

### D. Rejected / Cancelled Leave Cleanup
- If a previously synced leave (`Remarks` starting with `"Leave: "`) is later **Rejected** or **Cancelled**, Sync automatically deletes the orphaned `"Leave: ..."` Attendance row so it does not linger or get re-created.

---

## 5. Attendance

### A. Daily Check-In & Check-Out (DWR Gate)
- Employees mark **Check In** on **Mark Your Attendance** (`Attendance/Index`).
- **Check Out Locked:** The **Check Out Time** button stays locked until the employee submits today's **Daily Work Report** (`DailyWorkReport/Create`).
- **Logout Independent:** Employees can **Log Out** anytime without being blocked by DWR—the DWR gate applies strictly to **Check Out**.
- **Late Checkout Correction:** Employees can request a checkout-time correction with a reason; Admin/HR can Approve or Reject it from Attendance Edit.

### B. Calendar Rules (`WorkingDayService`)
- **Holidays:** Defined in the **Holiday Register** (takes top priority).
- **Weekly Offs & Saturday Switcher:** Sundays + configured off-Saturdays (e.g., 2nd & 4th Saturdays) and exceptional Saturday overrides.
- **Off-Day Work:** Working on a Holiday or Weekly Off requires an approved Off-Day Work / Comp-Off workflow.

### C. Manual Overrides vs. Leave Sync
- If HR manually marks or edits an Attendance date to **`P` (Present, `>= 1.0`)** or **`OD` (On Duty)**:
  - **Sync will not overwrite it back to `L`**.
  - That date is **excluded** from the Leave Application's working-day count so the employee's 18-day paid leave balance is not charged for a day they actually worked.
  - Half-day `P (0.5)` still pairs with a `0.5` half-day leave.

### D. Sync Buttons
- **Attendance Register:** Includes a **Financial Year dropdown** (`FY ...`) next to **Sync Attendance** so HR can sync backdated or current years anytime.
- **Attendance Summary:** **Sync Attendance** automatically syncs the Financial Year of the currently selected month/year and returns to that same summary.

---

## 6. Pay Days

Every eligible calendar day in the month is evaluated in **strict priority order**:

1. **Holiday (`H` or Calendar Holiday)** → `+1.0 Holiday` (Paid)
2. **Weekly Off (`WO` or Calendar Weekly Off)** → `+1.0 WeekOff` (Paid)
3. **On Duty (`OD`)** → `+AttendanceValue OnDuty` (Paid)
4. **Full-Day Present (`P`, `>= 1.0`)** → `+1.0 Present` (Paid; overrides overlapping Leave)
5. **Approved Leave / Attendance `L`:**
   - `PaidDays` → `+PaidLeave` (Paid)
   - `UnpaidDays` → `+UnpaidLeave` (Unpaid)
   - If half-day (`0.5`), remaining `0.5` → `+0.5 Present` (unless Attendance is `A`, which adds `0.5 MarkedAbsent`)
6. **Half-Day / Full-Day Present (`P`)** → `+AttendanceValue Present`, and `(1 - AttendanceValue)` → `+MarkedAbsent`
7. **Marked Absent (`A`)** → `+AttendanceValue MarkedAbsent`, and `(1 - AttendanceValue)` → `+Present`
8. **Unmarked Past/Today Working Day** → `+1.0 MissingDays` (Unpaid)

$$\text{Pay Days} = \text{Present} + \text{On Duty} + \text{Holidays} + \text{Weekly Offs} + \text{Paid Leave}$$

---

## 7. Salary

### A. Excel Import (`ImportExcel`)
- Direct in-app salary generation is disabled; payroll is uploaded via the formatted Excel template (`SalaryTemplate.xlsx`).
- Imports `ActualSalary`, `PayDays`, earnings breakup (`GrossSalary`, `BasicSalary`, `HRA`, `Conveyance`, `MedicalAllowance`, `EducationAllowance`, `SpecialAllowance`, `TotalEarnings`), deductions (`PfDeduction`, `EsicDeduction`, `ProfessionalTax`, `Advance`, `TdsDeduction`, `OtherDeductions`), `NetSalary`, and employer contributions (`EmployerPf`, `EmployerEsic`, `CTC`).

### B. Sync Updates on Salary Records
- **Financial Year Mapping:** Clicking **Sync** on Salary converts Jan–Mar (`month < 4`) to `year - 1` (e.g., Feb 2026 syncs FY 2025-26) and keeps you on the same month/year.
- **Locked Payroll Protection:** Records with `PayrollStatus == "Finalized"` or `PaymentStatus == "Paid"` are **never modified** by Sync.
- **Proportional Earnings Scaling (Draft / Generated Rows):**
  - Updates `PaidLeaveDays`, `UnpaidLeaveDays`, `PresentDaysValue`, `Holidays`, and `PayDays`.
  - If `PayDays` changed from the imported/previous value (`previousPayDays > 0`), Sync scales `BasicSalary`, `HRA`, `DA`, `Conveyance`, `MedicalAllowance`, `EducationAllowance`, `SpecialAllowance`, `OtherAllowances`, `GrossSalary`, `TotalEarnings`, and `GrossMinusConveyance` by $\frac{\text{newPayDays}}{\text{previousPayDays}}$.
  - Recalculates `PerDaySalary`, `ProratedSalary` (falling back to `GrossSalary / PayDays` if `ActualSalary == 0`), `TotalDeductions`, and:
    $$\text{Net Salary} = \max(0,\; \text{Prorated/Gross Earnings} - \text{Total Deductions})$$
  - Appends a review note in `Remark` (`"PayDays synced (old -> new); verify PF/ESIC/PT deductions."`) because statutory PF/ESIC/PT slabs remain as imported.

### C. Payroll Status Lifecycle
- `Generated` / `Edited` → `Verified` → `Finalized` (locks edits & Sync) → `Paid` (`MarkPaid` + notification) → `Reopen` (if corrections are required).

---

## 8. Payslips

- **Release Prerequisite:** A payslip can only be released **after** `PayrollStatus == "Finalized"`.
- **Releasing Payslips (`ReleasePayslip`):** Sets `IsPayslipReleased = true`, records who released it and when, and sends a real-time notification to the employee linking to `/Salary/Payslip/{id}`.
- **Employee Access (`MySalary` / `MyPayslip` / `Payslip`):**
  - Employees can only view **their own** **released** payslips (unreleased payslips are blocked).
  - Opening a payslip for the first time records `EmployeeViewedPayslipOn`.
  - Shows the full synced/imported earnings breakup, deductions, Pay Days, and Net Salary.

---

## 9. Recommended Monthly HR Workflow

1. **Verify Attendance & Leaves:** Ensure daily attendance, `BDL`/`COMP` requests, and any manual `L` or `P`/`OD` overrides are updated.
2. **Run Sync:**
   - At the start of a new Financial Year (April), click **Roll Over Previous FY** in **Paid Leave Balance Register**.
   - Before payroll, click **Sync Attendance** (selecting the target FY if backdated) or **Sync** on **Attendance Summary** / **Salary**.
3. **Review Attendance Summary:** Confirm `Pay Days`, `Paid Leave`, `Unpaid Leave`, and `Missing Days`.
4. **Import Salary Excel:** Upload the monthly salary sheet using the verified `Pay Days` (if Sync is run *after* import, review any `"PayDays synced..."` remark notes for PF/ESIC/PT).
5. **Verify, Finalize & Release:** Verify → Finalize Payroll → Mark Paid → Release Payslips.
