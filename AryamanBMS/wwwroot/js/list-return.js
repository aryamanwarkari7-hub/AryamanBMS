document.addEventListener("DOMContentLoaded", function () {
    const pathKey = path => path.replace(/\/+$/, "").replace(/\/index$/i, "").toLowerCase();
    const previousList = history.state?.filteredListUrl || document.referrer;

    if (!previousList) {
        return;
    }

    const source = new URL(previousList, window.location.href);
    if (source.origin !== window.location.origin || !source.search ||
        pathKey(source.pathname) === pathKey(window.location.pathname)) {
        return;
    }

    const backLinks = Array.from(document.querySelectorAll("a[href]")).filter(link => {
        if (!link.hasAttribute("data-list-back") && !/^back\b/i.test(link.textContent.trim())) {
            return false;
        }

        const target = new URL(link.href, window.location.href);
        return target.origin === source.origin && pathKey(target.pathname) === pathKey(source.pathname);
    });

    if (backLinks.length === 0) {
        return;
    }

    for (const link of backLinks) {
        link.href = source.href;
    }

    // Retain the filtered list if the user refreshes this detail page.
    if (history.state?.filteredListUrl !== source.href) {
        history.replaceState({ ...history.state, filteredListUrl: source.href }, "");
    }
});
