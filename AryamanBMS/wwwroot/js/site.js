// Please see documentation at https://learn.microsoft.com/aspnet/core/client-side/bundling-and-minification
// for details on configuring this project to bundle and minify static web assets.

// Write your JavaScript code.

// ALERT TIME

document.addEventListener("DOMContentLoaded", function () {
    setTimeout(function () {
        document
            .querySelectorAll(".alert-message-app")
            .forEach(function (alert) {
                alert.classList.add("alert-hide");

                setTimeout(function () {
                    alert.remove();
                }, 500);
            });
    }, 3000);
});

document.addEventListener("click", function (event) {
    const confirmTrigger = event.target.closest("[data-confirm]");

    if (confirmTrigger && !confirm(confirmTrigger.dataset.confirm || "Are you sure?")) {
        event.preventDefault();
        event.stopPropagation();
        return;
    }

    const printTrigger = event.target.closest("[data-print-window]");

    if (printTrigger) {
        event.preventDefault();
        window.print();
    }
});

document.addEventListener("DOMContentLoaded", function () {
    const sidebar = document.getElementById("appSidebar");
    const layout = sidebar?.closest(".app-layout");
    const mobileToggle = document.querySelector("[data-sidebar-toggle]");
    const desktopToggle = document.querySelector("[data-desktop-sidebar-toggle]");
    const desktopIcon = desktopToggle?.querySelector("i");
    const backdrop = document.querySelector("[data-sidebar-close]");

    if (!layout || !mobileToggle || !desktopIcon || !backdrop) {
        return;
    }

    const mobile = window.matchMedia("(max-width: 992px)");
    const preferenceKey = "desktopSidebarCollapsed";

    try {
        layout.classList.toggle(
            "sidebar-collapsed",
            localStorage.getItem(preferenceKey) === "true"
        );
    } catch {
        // The toggle still works when browser storage is unavailable.
    }

    function updateSidebar() {
        const mobileOpen = sidebar.classList.contains("is-open");
        const desktopOpen = !layout.classList.contains("sidebar-collapsed");

        mobileToggle.setAttribute("aria-expanded", String(mobileOpen));
        mobileToggle.setAttribute("aria-label", mobileOpen ? "Hide navigation" : "Show navigation");

        desktopToggle.setAttribute("aria-expanded", String(desktopOpen));
        desktopToggle.setAttribute("aria-label", desktopOpen ? "Hide navigation" : "Show navigation");
        desktopIcon.classList.toggle("bi-chevron-left", desktopOpen);
        desktopIcon.classList.toggle("bi-chevron-right", !desktopOpen);

        sidebar.inert = mobile.matches ? !mobileOpen : !desktopOpen;
    }

    function setMobileSidebar(open) {
        sidebar.classList.toggle("is-open", open);
        backdrop.classList.toggle("is-open", open);
        updateSidebar();
    }

    mobileToggle.addEventListener("click", function () {
        setMobileSidebar(!sidebar.classList.contains("is-open"));
    });

    desktopToggle.addEventListener("click", function () {
        const collapsed = layout.classList.toggle("sidebar-collapsed");

        try {
            localStorage.setItem(preferenceKey, String(collapsed));
        } catch {
            // The current page keeps its state.
        }

        updateSidebar();
    });

    backdrop.addEventListener("click", function () {
        setMobileSidebar(false);
        mobileToggle.focus();
    });

    mobile.addEventListener("change", function () {
        setMobileSidebar(false);
    });

    document.addEventListener("keydown", function (event) {
        if (event.key === "Escape" && sidebar.classList.contains("is-open")) {
            setMobileSidebar(false);
            mobileToggle.focus();
        }
    });

    updateSidebar();
});

// Keep the main sidebar groups mutually exclusive. Nested menus inside a
// group continue to work independently.
document.addEventListener("click", function (event) {
    const header = event.target.closest(
        "#sidebarAccordion > .menu-group > .menu-group-header"
    );

    if (!header || !window.bootstrap) {
        return;
    }

    const targetSelector = header.getAttribute("data-bs-target");
    const target = targetSelector
        ? document.querySelector(targetSelector)
        : null;

    setTimeout(function () {
        document
            .querySelectorAll("#sidebarAccordion > .menu-group > .collapse.show")
            .forEach(function (panel) {
                if (panel !== target) {
                    bootstrap.Collapse.getOrCreateInstance(panel, {
                        toggle: false
                    }).hide();
                }
            });
    }, 0);
});


// YEAR AUTOMATIC on Sidebar

document.addEventListener("DOMContentLoaded", function () {
    const financialYearElement =
        document.getElementById("sidebarFinancialYear");

    // Sidebar may not exist on every page.
    if (!financialYearElement) {
        return;
    }

    const today = new Date();
    const currentYear = today.getFullYear();

    const startYear = today.getMonth() >= 3
        ? currentYear
        : currentYear - 1;

    const endYear = startYear + 1;

    financialYearElement.textContent =
        `FY ${startYear}-${String(endYear).slice(-2)} | PUNE,MH`;
});