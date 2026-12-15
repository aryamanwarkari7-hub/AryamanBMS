(() => {
  const track = document.querySelector("[data-exec-hub-track]");
  if (!track) return;

  const nav = track.querySelector(".dashboard-hub-nav");
  const previous = track.querySelector("[data-hub-prev]");
  const next = track.querySelector("[data-hub-next]");
  const reduceMotion = window.matchMedia("(prefers-reduced-motion: reduce)");

  function updateArrows() {
    track.classList.toggle("has-overflow", nav.scrollWidth > track.clientWidth + 1);
    previous.disabled = nav.scrollLeft <= 1;
    next.disabled = nav.scrollLeft + nav.clientWidth >= nav.scrollWidth - 1;
  }

  function scrollToTab(forward) {
    const bounds = nav.getBoundingClientRect();
    const tabs = Array.from(nav.querySelectorAll(".dashboard-hub-pill"));

    const target = forward
      ? tabs.find((tab) => tab.getBoundingClientRect().right > bounds.right - 1)
      : tabs.reverse().find((tab) => tab.getBoundingClientRect().left < bounds.left + 1);

    if (!target) return;

    const tab = target.getBoundingClientRect();
    nav.scrollBy({
      left: forward ? tab.right - bounds.right + 6 : tab.left - bounds.left - 6,
      behavior: reduceMotion.matches ? "auto" : "smooth",
    });
  }

  previous.addEventListener("click", () => scrollToTab(false));
  next.addEventListener("click", () => scrollToTab(true));
  nav.addEventListener("scroll", updateArrows, { passive: true });
  new ResizeObserver(updateArrows).observe(track);

  updateArrows();

  const active = nav.querySelector('[aria-current="page"]');
  if (active) {
    const bounds = nav.getBoundingClientRect();
    const tab = active.getBoundingClientRect();

    if (tab.right > bounds.right) {
      nav.scrollLeft += tab.right - bounds.right + 6;
    }
  }

  updateArrows();
})();
