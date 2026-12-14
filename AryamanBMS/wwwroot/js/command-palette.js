document.addEventListener("DOMContentLoaded", () => {
  const palette = document.getElementById("commandPalette");
  const search = document.getElementById("commandPaletteSearch");
  const results = document.getElementById("commandPaletteResults");
  const status = document.getElementById("commandPaletteStatus");
  const preview = document.getElementById("commandPalettePreview");
  const modules = document.getElementById("commandPaletteModules");
  const trigger = document.querySelector('[data-bs-target="#commandPalette"]');

  if (!palette || !search || !results || !status || !modules || !trigger || !preview) return;

  const previewIcon = preview.querySelector(".command-palette-preview-icon");
  const previewType = preview.querySelector(".command-palette-preview-type");
  const previewTitle = preview.querySelector(".command-palette-preview-title");
  const previewContext = preview.querySelector(".command-palette-preview-context");
  const previewOpen = preview.querySelector(".command-palette-preview-open");
  let selectedLink;
  let highlightTerms = [];

  const pages = [];
  const seenUrls = new Set();
  const contextLabels = new Set(["register", "applications", "types", "overview", "daily logs"]);

  document.querySelectorAll("#appSidebar a[href]").forEach((link) => {
    const href = link.getAttribute("href");
    const label = link.textContent.trim().replace(/\s+/g, " ");

    if (!label || !href || href.startsWith("#") || link.hasAttribute("download")) return;

    const url = new URL(href, window.location.href);
    if (url.origin !== window.location.origin || seenUrls.has(url.href)) return;

    const section =
      link.closest(".menu-group")?.querySelector(".menu-group-left")?.textContent.trim() ?? "";

    const parent =
      link
        .closest(".submenu-nested")
        ?.querySelector(":scope > .submenu-toggle span")
        ?.textContent.trim() ?? "";
    const icon =
      [...(link.querySelector("i.bi")?.classList ?? [])].find((name) =>
        /^bi-[a-z0-9-]+$/.test(name)
      ) ?? "bi-arrow-up-right";

    seenUrls.add(url.href);
    pages.push({
      type: "page",
      label: parent && contextLabels.has(label.toLowerCase()) ? `${parent} ${label}` : label,
      section,
      parent,
      icon,
      current: link.classList.contains("active-menu"),
      href: url.href,
    });
  });

  let activeModule = "";
  let searchTimer;
  let recordRequest;

  // Map backend record types to the module, badge, and icon shown in results.
  const recordTypes = {
    invoice: { module: "ACCOUNTS", label: "Invoice", icon: "bi-file-earmark-text" },
    client: { module: "ACCOUNTS", label: "Client", icon: "bi-file-earmark-text" },
    vendor: { module: "ACCOUNTS", label: "Vendor", icon: "bi-file-earmark-text" },
    "purchase-order": { module: "ACCOUNTS", label: "Purchase Order", icon: "bi-file-earmark-text" },
    "payment-receipt": {
      module: "ACCOUNTS",
      label: "Payment Receipt",
      icon: "bi-file-earmark-text",
    },
    "advance-receipt": {
      module: "ACCOUNTS",
      label: "Advance Receipt",
      icon: "bi-file-earmark-text",
    },
    "credit-note": { module: "ACCOUNTS", label: "Credit Note", icon: "bi-file-earmark-text" },
    "debit-note": { module: "ACCOUNTS", label: "Debit Note", icon: "bi-file-earmark-text" },
    "vendor-payment": { module: "ACCOUNTS", label: "Vendor Payment", icon: "bi-file-earmark-text" },
    proposal: { module: "ACCOUNTS", label: "Proposal", icon: "bi-file-earmark-text" },
    "proposal-template": {
      module: "ACCOUNTS",
      label: "Proposal Template",
      icon: "bi-file-earmark-text",
    },
    "audit-document": {
      module: "ACCOUNTS",
      label: "Financial Audit Document",
      icon: "bi-file-earmark-text",
    },
    notice: { module: "ACCOUNTS", label: "Notice", icon: "bi-file-earmark-text" },
    asset: { module: "ACCOUNTS", label: "Office Asset", icon: "bi-file-earmark-text" },
    "company-document": {
      module: "ACCOUNTS",
      label: "Company Document",
      icon: "bi-file-earmark-text",
    },
    "client-communication": {
      module: "ACCOUNTS",
      label: "Client Communication",
      icon: "bi-file-earmark-text",
    },
    "expense-voucher": {
      module: "ACCOUNTS",
      label: "Expense Voucher",
      icon: "bi-file-earmark-text",
    },
    letter: { module: "ADMINISTRATION", label: "Letter", icon: "bi-file-earmark-text" },
    "salary-advance": {
      module: "ADMINISTRATION",
      label: "Salary Advance",
      icon: "bi-file-earmark-text",
    },
    settlement: {
      module: "ADMINISTRATION",
      label: "Full and Final Settlement",
      icon: "bi-file-earmark-text",
    },
    "payment-batch": {
      module: "ADMINISTRATION",
      label: "Salary Payment Batch",
      icon: "bi-file-earmark-text",
    },
    "work-report": {
      module: "ADMINISTRATION",
      label: "Daily Work Report",
      icon: "bi-file-earmark-text",
    },
    "comp-off": { module: "ADMINISTRATION", label: "Comp Off", icon: "bi-file-earmark-text" },
    "off-day-work": { module: "ADMINISTRATION", label: "Off-Day Work", icon: "bi-calendar-event" },
    risk: { module: "PROJECT MGMT", label: "Risk", icon: "bi-file-earmark-text" },
    meeting: { module: "PROJECT MGMT", label: "Meeting / MOM", icon: "bi-file-earmark-text" },
    "project-communication": {
      module: "PROJECT MGMT",
      label: "Project Communication",
      icon: "bi-file-earmark-text",
    },
    "task-update": { module: "PROJECT MGMT", label: "Task Update", icon: "bi-file-earmark-text" },
    "project-flow": { module: "PROJECT MGMT", label: "Project Flow", icon: "bi-file-earmark-text" },
    "my-expense-voucher": {
      module: "MY WORKSPACE",
      label: "Expense Voucher",
      icon: "bi-file-earmark-text",
    },
    "my-work-report": {
      module: "MY WORKSPACE",
      label: "Daily Work Report",
      icon: "bi-file-earmark-text",
    },
    "my-off-day-work": {
      module: "MY WORKSPACE",
      label: "Off-Day Work",
      icon: "bi-file-earmark-text",
    },
    "my-comp-off": { module: "MY WORKSPACE", label: "Comp Off", icon: "bi-file-earmark-text" },
    leave: { module: "ADMINISTRATION", label: "Leave Application", icon: "bi-calendar-event" },
    project: { module: "PROJECT MGMT", label: "Project", icon: "bi-kanban" },
    task: { module: "PROJECT MGMT", label: "Task", icon: "bi-list-task" },
    employee: { module: "ADMINISTRATION", label: "Employee", icon: "bi-person" },
    attendance: { module: "ADMINISTRATION", label: "Attendance", icon: "bi-calendar-check" },
    sync: { module: "MASTER SETUP", label: "Sync Run", icon: "bi-arrow-repeat" },
    salary: { module: "ADMINISTRATION", label: "Salary Record", icon: "bi-cash-stack" },
    payslip: { module: "MY WORKSPACE", label: "Payslip", icon: "bi-file-earmark-text" },
  };

  const moduleLabels = {
    DASHBOARD: "Dashboard",
    "PROJECT MGMT": "Projects",
    ACCOUNTS: "Accounts",
    ADMINISTRATION: "Administration",
    "MASTER SETUP": "Master Setup",
    "MY WORKSPACE": "My Workspace",
  };

  // Update the module button's visual and accessibility states.
  function setModuleButtonState(button, selected) {
    button.classList.toggle("btn-primary-app", selected);
    button.classList.toggle("btn-secondary-app", !selected);
    button.setAttribute("aria-pressed", String(selected));
  }

  // Build the module filters and refresh results when the selection changes.
  function renderModules() {
    modules.replaceChildren();

    const sections = [...new Set(pages.map((page) => page.section).filter(Boolean))];

    for (const section of ["", ...sections]) {
      const button = document.createElement("button");
      button.type = "button";
      button.className = "btn-app btn-sm-app command-palette-module";
      button.textContent = section ? (moduleLabels[section] ?? section) : "All";
      setModuleButtonState(button, section === activeModule);

      button.addEventListener("click", () => {
        activeModule = section;
        for (const pill of modules.querySelectorAll("button")) {
          setModuleButtonState(pill, pill === button);
        }
        renderResults();
      });

      modules.append(button);
    }
  }

  renderModules();

  // Clear the pending search timer and abort the current record request.
  function cancelRecordSearch() {
    clearTimeout(searchTimer);
    recordRequest?.abort();
    recordRequest = null;
  }

  // Show matching pages immediately and fetch matching records after a short pause.
  function renderResults() {
    cancelRecordSearch();

    const query = search.value.trim().replace(/\s+/g, " ");
    const prefix = /^([a-z-]+)\s*:\s*/i.exec(query);
    const prefixType = prefix?.[1].toLowerCase() ?? "";
    const usesKeyword = ["sync", "salary", "payslip"].includes(prefixType);
    const isTypedSearch = prefixType === "page" || Object.hasOwn(recordTypes, prefixType);

    const explicitType = isTypedSearch && !usesKeyword ? prefixType : "";
    let term = query;

    if (isTypedSearch) {
      const value = query.slice(prefix[0].length).trim();
      term = usesKeyword ? `${prefixType} ${value}`.trim() : value;
    }

    // Keep page searches such as "Attendance Register" available.
    const attendancePage = /^attendance (register|summary|overview|daily logs)$/i.test(term);
    const leadingAttendance =
      !isTypedSearch && !attendancePage ? /^attendance\s+(.+)$/i.exec(term) : null;
    const trailingAttendance = !isTypedSearch
      ? /^(.+?)\s+attendance(?:\s+(\d{4}-\d{1,2}-\d{1,2}))?$/i.exec(term)
      : null;

    if (leadingAttendance) {
      term = leadingAttendance[1];
    } else if (trailingAttendance) {
      term = [trailingAttendance[1], trailingAttendance[2]].filter(Boolean).join(" ");
    }

    const dateMatch =
      !explicitType || explicitType === "attendance"
        ? /\s+(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(term)
        : null;

    const type =
      explicitType || (leadingAttendance || trailingAttendance || dateMatch ? "attendance" : "");

    let attendanceDate;
    if (dateMatch) {
      const [, year, month, day] = dateMatch;
      attendanceDate = `${year}-${month.padStart(2, "0")}-${day.padStart(2, "0")}`;
      const parsedDate = new Date(`${attendanceDate}T00:00:00Z`);

      if (
        Number.isNaN(parsedDate.getTime()) ||
        parsedDate.toISOString().slice(0, 10) !== attendanceDate
      ) {
        renderMatches([], "Enter a valid attendance date, such as 2026-12-03.");
        return;
      }

      term = term.slice(0, dateMatch.index).trim();
    }

    const terms = term.toLowerCase().split(/\s+/).filter(Boolean);
    highlightTerms = terms;
    const localMatches =
      type && type !== "page"
        ? []
        : pages
            .map((page) => ({
              page,
              score: activeModule && page.section !== activeModule ? 0 : pageScore(page, terms),
            }))
            .filter((match) => match.score > 0)
            .sort((a, b) => b.score - a.score)
            .map((match) => match.page);

    const module = {
      "PROJECT MGMT": "projects",
      ADMINISTRATION: "administration",
      "MASTER SETUP": "master-setup",
      "MY WORKSPACE": "my-workspace",
      ACCOUNTS: "accounts",
    }[activeModule];
    const searchRecords =
      Boolean(palette.dataset.searchUrl) &&
      type !== "page" &&
      term.length >= 2 &&
      term.length <= 80 &&
      (!activeModule || Boolean(module)) &&
      (!type || !activeModule || recordTypes[type]?.module === activeModule);
    const hint =
      recordTypes[type] && term.length < 2
        ? "Enter at least two characters to search records."
        : "";

    renderMatches(localMatches, searchRecords ? "Searching records?" : hint);
    if (!searchRecords) return;

    const request = new AbortController();
    recordRequest = request;
    searchTimer = setTimeout(async () => {
      const url = new URL(palette.dataset.searchUrl, window.location.href);
      url.searchParams.set("q", term);
      if (type) url.searchParams.set("type", type);
      if (module) url.searchParams.set("module", module);
      if (attendanceDate) url.searchParams.set("date", attendanceDate);

      let records;
      let isPartial = false;
      try {
        const response = await fetch(url, {
          headers: { Accept: "application/json" },
          signal: request.signal,
        });
        if (!response.ok) throw new Error("Record search failed.");
        records = await response.json();
        isPartial = response.headers.get("X-Command-Palette-Partial") === "true";
      } catch (error) {
        if (!request.signal.aborted) {
          renderMatches(
            localMatches,
            "Record search is unavailable. Page matches are still shown."
          );
        }
        return;
      }

      if (request.signal.aborted) return;
      const recordMatches = records.flatMap((record) => {
        const metadata = recordTypes[record.type];
        if (!metadata || !record.href || !record.label) return [];

        const target = new URL(record.href, window.location.href);
        if (target.origin !== window.location.origin) return [];

        return [
          {
            ...record,
            href: target.href,
            detail: record.section,
            section: metadata.module,
            icon: metadata.icon,
            typeLabel: metadata.label,
          },
        ];
      });

      // Promote exact record matches before grouping the combined results.
      const rankedMatches = [...recordMatches, ...localMatches].sort(
        (left, right) => Number(Boolean(right.exactMatch)) - Number(Boolean(left.exactMatch))
      );

      renderMatches(
        rankedMatches,
        isPartial ? "Some record searches are unavailable. Try again for complete results." : ""
      );
    }, 180);
  }

  // Rank pages by how closely they match the search terms.
  function pageScore(page, terms) {
    if (!terms.length) return 1;

    const label = page.label.toLowerCase();
    const query = terms.join(" ");
    if (label === query) return 100;
    if (label.startsWith(query)) return 80;
    if (label.includes(query)) return 60;

    const context =
      `${label} ${page.parent} ${page.section} ${moduleLabels[page.section] ?? ""}`.toLowerCase();
    if (terms.every((term) => context.includes(term))) return 40;

    return terms.every((term) => {
      if (term.length < 3) return label.includes(term);
      let position = 0;
      for (const letter of term) {
        const next = label.indexOf(letter, position);
        if (next < 0) return false;
        position = next + 1;
      }
      return true;
    })
      ? 20
      : 0;
  }

  // Highlight matching text in the result title.
  function appendHighlightedTitle(title, label) {
    const lowerLabel = label.toLowerCase();
    const marked = Array(label.length).fill(false);
    for (const term of highlightTerms) {
      const start = lowerLabel.indexOf(term);
      if (start >= 0) marked.fill(true, start, start + term.length);
    }

    for (let start = 0; start < label.length; ) {
      let end = start + 1;
      while (end < label.length && marked[end] === marked[start]) end++;
      const text = label.slice(start, end);
      if (marked[start]) {
        const mark = document.createElement("mark");
        mark.className = "command-palette-match";
        mark.textContent = text;
        title.append(mark);
      } else {
        title.append(document.createTextNode(text));
      }
      start = end;
    }
  }

  // Set the active result and update its preview and Open link.
  function selectResult(link, page) {
    selectedLink?.classList.remove("is-highlighted");
    selectedLink = link;
    preview.hidden = !page;
    if (!page) return;

    link.classList.add("is-highlighted");
    previewIcon.className = `bi ${page.icon} command-palette-preview-icon`;
    previewType.textContent = page.typeLabel ?? "Page";
    previewTitle.textContent = page.label;
    previewContext.textContent = [
      moduleLabels[page.section] ?? page.section,
      page.detail || page.parent,
    ]
      .filter((context) => context && context.toLowerCase() !== page.label.toLowerCase())
      .join(" · ");
    previewOpen.href = page.href;
  }

  // Rebuild grouped results and restore focus or selection where possible.
  function renderMatches(matches, message = "") {
    const focusedResult = results.contains(document.activeElement)
      ? document.activeElement.href
      : null;
    const selectedHref = document.activeElement === previewOpen ? selectedLink?.href : null;
    results.replaceChildren();
    selectResult(null, null);
    const rendered = [];

    const groups = new Map();

    const limit = search.value.trim() ? 24 : 12;
    for (const page of matches.slice(0, limit)) {
      const link = document.createElement("a");
      link.href = page.href;
      link.className = "command-palette-result";
      if (page.current) link.setAttribute("aria-current", "page");

      const icon = document.createElement("i");
      icon.className = `bi ${page.icon}`;
      icon.setAttribute("aria-hidden", "true");
      link.append(icon);

      const title = document.createElement("span");
      title.className = "command-palette-result-title";
      appendHighlightedTitle(title, page.label);
      if (page.typeLabel) {
        const text = document.createElement("span");
        text.append(title);

        if (page.detail) {
          const detail = document.createElement("span");
          detail.className = "command-palette-result-section d-block";
          detail.textContent = page.detail;
          text.append(detail);
        }

        link.append(text);
      } else {
        link.append(title);
      }

      const arrow = document.createElement(page.typeLabel ? "span" : "i");
      if (page.typeLabel) {
        arrow.className = "badge-info";
        arrow.textContent = page.typeLabel;
        link.append(arrow);
      } else {
        arrow.className = "bi bi-chevron-right command-palette-result-arrow";
        arrow.setAttribute("aria-hidden", "true");
        link.append(arrow);
      }

      const section = page.section || "General";
      let group = groups.get(section);

      if (!group) {
        const sectionContainer = document.createElement("div");
        group = document.createElement("div");
        group.className = "command-palette-branch";

        const heading = document.createElement("h3");
        heading.className = "command-palette-group-title";
        heading.textContent = moduleLabels[section] ?? section;

        sectionContainer.append(heading, group);
        groups.set(section, group);
        results.append(sectionContainer);
      }

      link.addEventListener("focus", () => selectResult(link, page));
      link.addEventListener("pointermove", (event) => {
        if (event.pointerType === "mouse" && document.activeElement !== previewOpen) {
          selectResult(link, page);
        }
      });
      group.append(link);
      rendered.push({ link, page });
    }

    status.textContent =
      message ||
      (matches.length === 0
        ? "No results found."
        : matches.length > limit
          ? `Showing ${limit} results. Keep typing to narrow your search.`
          : "");

    const initial =
      rendered.find((item) => item.link.href === (focusedResult ?? selectedHref)) ?? rendered[0];
    if (initial) selectResult(initial.link, initial.page);
    if (focusedResult) (initial?.link ?? search).focus();
  }

  // Focus the search field when the palette opens.
  palette.addEventListener("shown.bs.modal", () => {
    search.value = "";
    renderResults();
    search.focus();
  });

  palette.addEventListener("hide.bs.modal", cancelRecordSearch);
  search.addEventListener("input", renderResults);

  document.addEventListener("keydown", (event) => {
    if (!(event.ctrlKey || event.metaKey) || event.key.toLowerCase() !== "k") return;
    if (document.querySelector(".modal.show")) return;

    event.preventDefault();
    trigger.click();
  });

  // Handle keyboard navigation within the palette.
  palette.addEventListener("keydown", (event) => {
    const links = [...results.querySelectorAll("a")];
    if (!links.length) return;

    const onSearch = document.activeElement === search;
    const current = links.indexOf(document.activeElement);
    if (!onSearch && current < 0) return;

    if (event.key === "ArrowDown") {
      event.preventDefault();
      const next = onSearch ? Math.max(0, links.indexOf(selectedLink)) : current + 1;
      links[Math.min(next, links.length - 1)].focus();
    } else if (event.key === "ArrowUp") {
      event.preventDefault();
      if (onSearch) (selectedLink ?? links[0]).focus();
      else if (current === 0) search.focus();
      else links[current - 1].focus();
    } else if (!onSearch && (event.key === "Home" || event.key === "End")) {
      event.preventDefault();
      links[event.key === "Home" ? 0 : links.length - 1].focus();
    } else if (event.key === "Enter" && onSearch) {
      event.preventDefault();
      (selectedLink ?? links[0]).click();
    }
  });
});
