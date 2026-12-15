(() => {
  const modal = document.getElementById("attendanceEntryModal");
  if (!modal) return;

  const type = modal.querySelector("#attendanceEntryType");
  const corrections = new Set([
    "Missed Check-in",
    "Missed Check-out",
    "Missed Both",
    "Incorrect Recorded Time",
  ]);

  function setField(selector, visible, required = false) {
    const section = modal.querySelector(selector);
    const input = section.querySelector("input");

    section.hidden = !visible;
    input.disabled = !visible;
    input.required = visible && required;
  }

  function updateFields() {
    const value = type.value;
    const isCorrection = corrections.has(value);
    const wrongTime = value === "Incorrect Recorded Time";
    const needsCheckIn = value === "Missed Check-in" || value === "Missed Both";
    const needsCheckOut = value === "Missed Check-out" || value === "Missed Both";

    setField("[data-entry-site]", value === "Site Visit");
    setField("[data-entry-check-in]", needsCheckIn || wrongTime, needsCheckIn);
    setField("[data-entry-check-out]", needsCheckOut || wrongTime, needsCheckOut);

    modal.querySelector("[data-entry-label]").textContent = isCorrection ? "Reason" : "Remark";
    modal.querySelector("[data-entry-submit]").textContent = isCorrection
      ? "Submit Request"
      : "Save Note";
  }

  type.addEventListener("change", updateFields);
  updateFields();
})();
