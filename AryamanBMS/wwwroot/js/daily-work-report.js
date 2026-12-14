(function () {
    if (window.__bmsDwrInitialized) return;
    window.__bmsDwrInitialized = true;

    document.addEventListener("DOMContentLoaded", function () {
        var workDetailsBody = document.getElementById("workDetailsBody");
        var nextDayPlansBody = document.getElementById("nextDayPlansBody");
        var btnAddDetail = document.getElementById("btnAddDetail");
        var btnAddPlan = document.getElementById("btnAddPlan");
        var btnImportPrevious = document.getElementById("btnImportPrevious");
        var reportDateInput = document.getElementById("reportDateInput");

        // 1. Recalculate totals
        function recalculateTotals() {
            var plannedSum = 0;
            var actualSum = 0;
            var estimatedSum = 0;

            document.querySelectorAll(".planned-hours-input").forEach(function (inp) {
                plannedSum += parseFloat(inp.value) || 0;
            });
            document.querySelectorAll(".actual-hours-input").forEach(function (inp) {
                actualSum += parseFloat(inp.value) || 0;
            });
            document.querySelectorAll(".estimated-hours-input").forEach(function (inp) {
                estimatedSum += parseFloat(inp.value) || 0;
            });

            var totalPlannedEl = document.getElementById("totalPlannedDisplay");
            var totalActualEl = document.getElementById("totalActualDisplay");
            var totalEstimatedEl = document.getElementById("totalEstimatedDisplay");

            if (totalPlannedEl) totalPlannedEl.textContent = plannedSum.toFixed(2) + " hrs";
            if (totalActualEl) totalActualEl.textContent = actualSum.toFixed(2) + " hrs";
            if (totalEstimatedEl) totalEstimatedEl.textContent = estimatedSum.toFixed(2) + " hrs";
        }

        // 2. Row builders & helpers
        function escapeHtml(str) {
            return String(str == null ? "" : str)
                .replace(/&/g, "&amp;")
                .replace(/</g, "&lt;")
                .replace(/>/g, "&gt;")
                .replace(/"/g, "&quot;");
        }

        function reindexBody(tbody) {
            if (!tbody) return;
            tbody.querySelectorAll("tr").forEach(function (tr, i) {
                var sr = tr.querySelector(".sr-no");
                if (sr) sr.textContent = i + 1;

                tr.querySelectorAll("input, select").forEach(function (input) {
                    var name = input.getAttribute("name");
                    if (name) {
                        input.setAttribute("name", name.replace(/\[\d+\]/, "[" + i + "]"));
                    }
                });
            });
        }

        function createDetailRow(index, data) {
            var d = data || {};
            var row = document.createElement("tr");
            row.className = "work-detail-row";
            row.innerHTML = `
                <td class="text-center align-middle sr-no">${index + 1}</td>
                <td>
                    <input type="text" name="WorkDetails[${index}].ProjectName" value="${escapeHtml(d.projectName)}" class="app-input app-input-sm" placeholder="Project name" required />
                </td>
                <td>
                    <input type="text" name="WorkDetails[${index}].Activity" value="${escapeHtml(d.activity)}" class="app-input app-input-sm" placeholder="Activity headline" />
                </td>
                <td>
                    <input type="text" name="WorkDetails[${index}].Description" value="${escapeHtml(d.description)}" class="app-input app-input-sm col-description" placeholder="Description of work done" required />
                </td>
                <td>
                    <input type="number" step="0.25" min="0" max="24" name="WorkDetails[${index}].PlannedEffortHours" value="${escapeHtml(d.plannedEffortHours)}" class="app-input app-input-sm text-end planned-hours-input col-planned" placeholder="0.00" />
                </td>
                <td>
                    <input type="number" step="0.25" min="0" max="24" name="WorkDetails[${index}].ActualEffortHours" value="${escapeHtml(d.actualEffortHours)}" class="app-input app-input-sm text-end actual-hours-input" placeholder="0.00" />
                </td>
                <td>
                    <input type="text" name="WorkDetails[${index}].Dependencies" value="${escapeHtml(d.dependencies)}" class="app-input app-input-sm col-dependencies" placeholder="Dependencies" />
                </td>
                <td>
                    <input type="text" name="WorkDetails[${index}].Issues" value="${escapeHtml(d.issues)}" class="app-input app-input-sm col-issues" placeholder="Blockers or issues" />
                </td>
                <td class="text-center align-middle">
                    <button type="button" class="btn-app btn-icon btn-secondary-app btn-delete-row" title="Delete row">
                        <i class="bi bi-trash text-danger"></i>
                    </button>
                </td>
            `;
            return row;
        }

        function createPlanRow(index, data) {
            var d = data || {};
            var priority = d.priority || "Medium";
            var row = document.createElement("tr");
            row.className = "plan-row";
            row.innerHTML = `
                <td class="text-center align-middle sr-no">${index + 1}</td>
                <td>
                    <input type="text" name="NextDayPlans[${index}].ProjectName" value="${escapeHtml(d.projectName)}" class="app-input app-input-sm" placeholder="Project name" />
                </td>
                <td>
                    <input type="text" name="NextDayPlans[${index}].Activity" value="${escapeHtml(d.activity)}" class="app-input app-input-sm" placeholder="Task name" />
                </td>
                <td>
                    <input type="text" name="NextDayPlans[${index}].Description" value="${escapeHtml(d.description)}" class="app-input app-input-sm col-description" placeholder="Plan details" />
                </td>
                <td>
                    <input type="number" step="0.25" min="0" max="24" name="NextDayPlans[${index}].EstimatedEffortHours" value="${escapeHtml(d.estimatedEffortHours)}" class="app-input app-input-sm text-end estimated-hours-input" placeholder="0.00" />
                </td>
                <td>
                    <select name="NextDayPlans[${index}].Priority" class="app-select app-select-sm">
                        <option value="High"${priority === "High" ? " selected" : ""}>High</option>
                        <option value="Medium"${priority === "Medium" ? " selected" : ""}>Medium</option>
                        <option value="Low"${priority === "Low" ? " selected" : ""}>Low</option>
                    </select>
                </td>
                <td>
                    <input type="text" name="NextDayPlans[${index}].Dependencies" value="${escapeHtml(d.dependencies)}" class="app-input app-input-sm col-dependencies" placeholder="Dependencies" />
                </td>
                <td>
                    <input type="text" name="NextDayPlans[${index}].Issues" value="${escapeHtml(d.issues)}" class="app-input app-input-sm col-issues" placeholder="Expected risks" />
                </td>
                <td class="text-center align-middle">
                    <button type="button" class="btn-app btn-icon btn-secondary-app btn-delete-row" title="Delete row">
                        <i class="bi bi-trash text-danger"></i>
                    </button>
                </td>
            `;
            return row;
        }

        // Add Row to Today's Work Details
        if (btnAddDetail && workDetailsBody) {
            btnAddDetail.addEventListener("click", function () {
                var index = workDetailsBody.querySelectorAll("tr").length;
                workDetailsBody.appendChild(createDetailRow(index));
                applyColumnVisibility();
            });
        }

        // 3. Add Row to Next Day's Plan
        if (btnAddPlan && nextDayPlansBody) {
            btnAddPlan.addEventListener("click", function () {
                var index = nextDayPlansBody.querySelectorAll("tr").length;
                nextDayPlansBody.appendChild(createPlanRow(index));
                applyColumnVisibility();
            });
        }

        // 4. Delete row handler
        document.addEventListener("click", function (e) {
            var btn = e.target.closest(".btn-delete-row");
            if (btn) {
                var row = btn.closest("tr");
                var tbody = row.parentElement;
                row.remove();
                reindexBody(tbody);
                recalculateTotals();
            }
        });

        // 5. Input hours recalculation listener
        document.addEventListener("input", function (e) {
            if (e.target.matches(".planned-hours-input, .actual-hours-input, .estimated-hours-input")) {
                recalculateTotals();
            }
        });

        // 6. Import Previous Day's Plans into Today's Work Details
        if (btnImportPrevious && reportDateInput) {
            btnImportPrevious.addEventListener("click", function () {
                var date = reportDateInput.value;
                if (!date) return;

                btnImportPrevious.disabled = true;
                btnImportPrevious.innerHTML = `<span class="spinner-border spinner-border-sm me-1"></span> Importing...`;

                fetch(`/DailyWorkReport/GetPreviousPlans?date=${encodeURIComponent(date)}`)
                    .then(r => r.json())
                    .then(data => {
                        if (data.success && data.plans && data.plans.length > 0) {
                            data.plans.forEach(plan => {
                                var index = workDetailsBody.querySelectorAll("tr").length;
                                workDetailsBody.appendChild(createDetailRow(index, {
                                    projectName: plan.projectName || "",
                                    activity: plan.activity || "",
                                    description: plan.description || "",
                                    plannedEffortHours: plan.estimatedEffortHours || 0,
                                    actualEffortHours: "",
                                    dependencies: plan.dependencies || "",
                                    issues: ""
                                }));
                            });
                            recalculateTotals();
                            applyColumnVisibility();
                        } else {
                            alert("No previous planned tasks were found before this date.");
                        }
                    })
                    .catch(() => alert("Error communicating with server."))
                    .finally(() => {
                        btnImportPrevious.disabled = false;
                        btnImportPrevious.innerHTML = `<i class="bi bi-arrow-down-left-square"></i> Import Yesterday's Plan`;
                    });
            });
        }

        // 7. Excel Multi-Row Copy/Paste Support
        var DETAIL_FIELDS = [
            "ProjectName",
            "Activity",
            "Description",
            "PlannedEffortHours",
            "ActualEffortHours",
            "Dependencies",
            "Issues"
        ];
        var PLAN_FIELDS = [
            "ProjectName",
            "Activity",
            "Description",
            "EstimatedEffortHours",
            "Priority",
            "Dependencies",
            "Issues"
        ];

        function parseDelimitedGrid(rawText, delimiter) {
            var rows = [];
            var row = [];
            var cell = "";
            var inQuotes = false;
            var text = String(rawText || "").replace(/\r\n/g, "\n").replace(/\r/g, "\n");

            for (var i = 0; i < text.length; i++) {
                var ch = text[i];
                if (inQuotes) {
                    if (ch === '"') {
                        if (i + 1 < text.length && text[i + 1] === '"') {
                            cell += '"';
                            i++;
                        } else {
                            inQuotes = false;
                        }
                    } else {
                        cell += ch;
                    }
                } else if (ch === '"' && cell.length === 0) {
                    inQuotes = true;
                } else if (ch === delimiter) {
                    row.push(cell.trim());
                    cell = "";
                } else if (ch === "\n") {
                    row.push(cell.trim());
                    rows.push(row);
                    row = [];
                    cell = "";
                } else {
                    cell += ch;
                }
            }

            if (cell.length > 0 || row.length > 0) {
                row.push(cell.trim());
                rows.push(row);
            }

            return rows;
        }

        function parseTsvGrid(rawText) {
            var text = String(rawText || "");
            var delimiter = text.indexOf("\t") !== -1 ? "\t" : ",";
            return parseDelimitedGrid(text, delimiter);
        }

        function parseExcelDateToIso(rawText) {
            var text = String(rawText || "").trim();
            if (!text) return null;

            // Match dd-MM-yyyy or dd/MM/yyyy
            var dmy = text.match(/(\d{1,2})[-\/](\d{1,2})[-\/](\d{4})/);
            if (dmy) {
                var dd = dmy[1].padStart(2, "0");
                var mm = dmy[2].padStart(2, "0");
                var yyyy = dmy[3];
                return yyyy + "-" + mm + "-" + dd;
            }

            // Match yyyy-MM-dd
            var ymd = text.match(/(\d{4})[-\/](\d{1,2})[-\/](\d{1,2})/);
            if (ymd) {
                return ymd[1] + "-" + ymd[2].padStart(2, "0") + "-" + ymd[3].padStart(2, "0");
            }

            return null;
        }

        function extractDateFromRow(cells) {
            if (!cells || cells.length === 0) return null;
            for (var i = 0; i < Math.min(cells.length, 3); i++) {
                var val = (cells[i] || "").trim();
                if (!val) continue;
                if (/^date\s*[:-]/i.test(val)) {
                    var inline = parseExcelDateToIso(val);
                    if (inline) return inline;
                    if (i + 1 < cells.length) {
                        var nextCell = parseExcelDateToIso(cells[i + 1]);
                        if (nextCell) return nextCell;
                    }
                }
            }
            return null;
        }

        function isSkippableExcelRow(cells) {
            if (!cells || cells.length === 0) return true;
            if (cells.every(function (c) { return !c || !c.trim(); })) return true;

            var first = (cells[0] || "").trim().toLowerCase();
            var second = (cells[1] || "").trim().toLowerCase();

            if (
                first.indexOf("date:") === 0 ||
                first === "daily work details" ||
                first === "today's work details" ||
                first === "next day's plan" ||
                first === "sr. no." ||
                first === "sr." ||
                first === "sr" ||
                (first === "project name" && second === "activity")
            ) {
                return true;
            }

            return false;
        }

        function normalizeExcelRow(cells, startColIndex) {
            if (!cells) return [];
            var row = cells.slice();
            if (startColIndex === 0 && row.length >= 8) {
                var first = (row[0] || "").trim();
                if (first === "" || /^\d+\.?$/.test(first)) {
                    row.shift();
                }
            }
            return row;
        }

        function parseEffortHours(raw) {
            if (raw == null) return "";
            var text = String(raw).trim();
            if (!text) return "";

            var lower = text.toLowerCase();
            var minMatch = lower.match(/^(\d+(?:\.\d+)?)\s*(?:min|mins|minute|minutes|m)$/);
            if (minMatch) {
                var mins = parseFloat(minMatch[1]);
                if (!isNaN(mins)) {
                    return Math.min(24, Math.max(0, mins / 60)).toFixed(2);
                }
            }

            var numMatch = lower.match(/^(\d+(?:\.\d+)?)\s*(?:h|hr|hrs|hour|hours)?$/);
            if (numMatch) {
                var hrs = parseFloat(numMatch[1]);
                if (!isNaN(hrs)) {
                    return String(Math.min(24, Math.max(0, hrs)));
                }
            }

            return "";
        }

        function parsePriority(raw) {
            var val = String(raw || "").trim().toLowerCase();
            if (val === "high") return "High";
            if (val === "low") return "Low";
            return "Medium";
        }

        function setRowFieldValue(tr, fieldName, rawVal) {
            var el = tr.querySelector(`[name$=".${fieldName}"]`);
            if (!el) return;

            if (
                fieldName === "PlannedEffortHours" ||
                fieldName === "ActualEffortHours" ||
                fieldName === "EstimatedEffortHours"
            ) {
                el.value = parseEffortHours(rawVal);
            } else if (fieldName === "Priority") {
                el.value = parsePriority(rawVal);
            } else {
                el.value = rawVal == null ? "" : String(rawVal).trim();
            }
        }

        function applyParsedRows(targetType, parsedRows, startRowIndex, startColIndex) {
            var isWork = targetType === "workDetails";
            var tbody = isWork ? workDetailsBody : nextDayPlansBody;
            var fields = isWork ? DETAIL_FIELDS : PLAN_FIELDS;
            if (!tbody || !parsedRows || parsedRows.length === 0) return 0;

            var rowIndex = startRowIndex != null ? startRowIndex : tbody.querySelectorAll("tr").length;
            var colOffset = startColIndex != null ? startColIndex : 0;

            parsedRows.forEach(function (rawCells) {
                var cells = normalizeExcelRow(rawCells, colOffset);
                var existingRows = tbody.querySelectorAll("tr");
                var tr;

                if (rowIndex < existingRows.length) {
                    tr = existingRows[rowIndex];
                } else {
                    tr = isWork ? createDetailRow(rowIndex) : createPlanRow(rowIndex);
                    tbody.appendChild(tr);
                }

                for (var c = 0; c < cells.length && (colOffset + c) < fields.length; c++) {
                    setRowFieldValue(tr, fields[colOffset + c], cells[c]);
                }

                rowIndex++;
            });

            reindexBody(tbody);
            applyColumnVisibility();
            recalculateTotals();
            return parsedRows.length;
        }

        function applyExcelRows(targetType, rawText, startRowIndex, startColIndex) {
            var parsed = parseTsvGrid(rawText).filter(function (r) {
                return !isSkippableExcelRow(r);
            });
            return applyParsedRows(targetType, parsed, startRowIndex, startColIndex);
        }

        function applyFullDayExcelPaste(rawText) {
            var allRows = parseTsvGrid(rawText);
            if (!allRows || allRows.length === 0) return 0;

            var currentSection = "workDetails";
            var workRows = [];
            var planRows = [];
            var detectedDate = null;

            allRows.forEach(function (cells) {
                if (!cells || cells.length === 0) return;

                if (!detectedDate) {
                    var maybeDate = extractDateFromRow(cells);
                    if (maybeDate) {
                        detectedDate = maybeDate;
                        return;
                    }
                }

                var first = (cells[0] || "").trim().toLowerCase();
                if (first.indexOf("next day") === 0) {
                    currentSection = "nextDayPlans";
                    return;
                }
                if (first.indexOf("today's work") === 0 || first.indexOf("daily work") === 0) {
                    currentSection = "workDetails";
                    return;
                }

                if (isSkippableExcelRow(cells)) return;

                if (currentSection === "nextDayPlans") {
                    planRows.push(cells);
                } else {
                    workRows.push(cells);
                }
            });

            if (detectedDate && reportDateInput && !reportDateInput.readOnly) {
                reportDateInput.value = detectedDate;
            }

            var addedWork = applyParsedRows("workDetails", workRows);
            var addedPlans = applyParsedRows("nextDayPlans", planRows);
            return addedWork + addedPlans;
        }

        // Direct Ctrl+V paste inside any table cell
        document.addEventListener("paste", function (e) {
            var input = e.target.closest("#workDetailsBody input, #workDetailsBody select, #nextDayPlansBody input, #nextDayPlansBody select");
            if (!input) return;

            var clipboard = e.clipboardData || window.clipboardData;
            if (!clipboard) return;
            var text = clipboard.getData("text/plain");
            if (!text || (text.indexOf("\t") === -1 && text.indexOf("\n") === -1)) {
                return; // Normal single-cell paste
            }

            e.preventDefault();
            var tr = input.closest("tr");
            var tbody = tr.parentElement;
            var targetType = tbody.id === "workDetailsBody" ? "workDetails" : "nextDayPlans";
            var fields = targetType === "workDetails" ? DETAIL_FIELDS : PLAN_FIELDS;
            var name = input.getAttribute("name") || "";
            var fieldMatch = name.match(/\.([A-Za-z0-9_]+)$/);
            var startCol = fieldMatch ? fields.indexOf(fieldMatch[1]) : 0;
            if (startCol < 0) startCol = 0;

            var rows = Array.prototype.slice.call(tbody.querySelectorAll("tr"));
            var startRow = rows.indexOf(tr);
            if (startRow < 0) startRow = rows.length;

            applyExcelRows(targetType, text, startRow, startCol);
        });

        // "Paste from Excel" modal handler
        var excelPasteModalEl = document.getElementById("dwrExcelPasteModal");
        var excelPasteTextarea = document.getElementById("dwrExcelPasteTextarea");
        var excelPasteTargetLabel = document.getElementById("dwrExcelPasteTargetLabel");
        var btnConfirmExcelPaste = document.getElementById("btnConfirmExcelPaste");
        var activePasteTarget = "workDetails";

        document.addEventListener("click", function (e) {
            var btn = e.target.closest(".btn-paste-excel");
            if (!btn || !excelPasteModalEl) return;

            activePasteTarget = btn.dataset.target || "workDetails";
            if (excelPasteTargetLabel) {
                if (activePasteTarget === "fullDay") {
                    excelPasteTargetLabel.textContent = "Full Day Block (Date + Work + Plan)";
                } else if (activePasteTarget === "nextDayPlans") {
                    excelPasteTargetLabel.textContent = "Next Day's Plan";
                } else {
                    excelPasteTargetLabel.textContent = "Today's Work Details";
                }
            }
            if (excelPasteTextarea) {
                excelPasteTextarea.value = "";
            }
            var modal = bootstrap.Modal.getOrCreateInstance(excelPasteModalEl);
            modal.show();
            setTimeout(function () {
                if (excelPasteTextarea) excelPasteTextarea.focus();
            }, 250);
        });

        if (btnConfirmExcelPaste && excelPasteModalEl) {
            btnConfirmExcelPaste.addEventListener("click", function () {
                var raw = excelPasteTextarea ? excelPasteTextarea.value : "";
                var count = activePasteTarget === "fullDay"
                    ? applyFullDayExcelPaste(raw)
                    : applyExcelRows(activePasteTarget, raw);
                if (count === 0) {
                    alert("No valid rows found. Copy rows directly from Excel and paste them into the box.");
                    return;
                }
                bootstrap.Modal.getOrCreateInstance(excelPasteModalEl).hide();
            });
        }

        // 8. Dynamic Column Customizer (Local Preferences)
        function applyColumnVisibility() {
            var prefs = JSON.parse(localStorage.getItem("bms_dwr_col_prefs") || "{}");
            var colKeys = ["description", "dependencies", "issues", "planned"];

            colKeys.forEach(function (key) {
                var isVisible = prefs[key] !== false; // default true
                document.querySelectorAll(".col-" + key).forEach(function (el) {
                    el.style.display = isVisible ? "" : "none";
                });
                var toggleCheck = document.getElementById("toggleCol_" + key);
                if (toggleCheck) toggleCheck.checked = isVisible;
            });
        }

        document.querySelectorAll(".col-toggle-checkbox").forEach(function (chk) {
            chk.addEventListener("change", function () {
                var key = this.dataset.col;
                var prefs = JSON.parse(localStorage.getItem("bms_dwr_col_prefs") || "{}");
                prefs[key] = this.checked;
                localStorage.setItem("bms_dwr_col_prefs", JSON.stringify(prefs));
                applyColumnVisibility();
            });
        });

        // Initialize state
        applyColumnVisibility();
        recalculateTotals();

        // Compare submitted values so row additions, paste and imports count as edits.
        const reportForm = document.getElementById("dailyReportForm");
        if (!reportForm) return;

        const snapshot = () => JSON.stringify(Array.from(new FormData(reportForm)));
        const originalReport = snapshot();
        let leaving = false;
        let pendingUrl;
        const dialog = document.getElementById("dwrUnsavedReportDialog");
        const hasUnsavedChanges = () => !leaving && snapshot() !== originalReport;

        window.addEventListener("submit", function (event) {
            if (event.target === reportForm && !event.defaultPrevented) {
                leaving = true;
            }
        });

        window.addEventListener("pageshow", function (event) {
            if (event.persisted) leaving = false;
        });

        window.addEventListener("beforeunload", function (event) {
            if (!hasUnsavedChanges()) return;
            event.preventDefault();
            event.returnValue = "";
        });

        document.addEventListener("click", function (event) {
            const link = event.target.closest("a[href]");
            if (!link || link.target && link.target !== "_self" || link.hasAttribute("download") ||
                event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey ||
                event.altKey || event.shiftKey || !hasUnsavedChanges()) return;

            const destination = new URL(link.href, window.location.href);
            if (!["http:", "https:"].includes(destination.protocol)) return;
            if (destination.hash && destination.origin === window.location.origin &&
                destination.pathname === window.location.pathname &&
                destination.search === window.location.search) return;

            if (!dialog || !window.bootstrap?.Modal) return;

            event.preventDefault();
            pendingUrl = destination.href;
            window.bootstrap.Modal.getOrCreateInstance(dialog).show();
        });

        dialog?.querySelector("[data-dwr-discard]")?.addEventListener("click", function () {
            if (!pendingUrl) return;
            leaving = true;
            window.location.assign(pendingUrl);
        });
    });
})();