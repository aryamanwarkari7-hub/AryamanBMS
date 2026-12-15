(function () {
  const preferences = window.aryamanNotificationPreferences || {
    toast: true,
    sound: false,
  };

  const appBasePath = window.aryamanAppBasePath || "/";

  function logStatus(message, data) {
    if (window.console && window.console.debug) {
      window.console.debug(`[Notifications] ${message}`, data || "");
    }
  }

  function getValue(source, camelName, pascalName, fallback) {
    if (!source) {
      return fallback;
    }

    if (Object.prototype.hasOwnProperty.call(source, camelName)) {
      return source[camelName];
    }

    if (Object.prototype.hasOwnProperty.call(source, pascalName)) {
      return source[pascalName];
    }

    return fallback;
  }

  function appUrl(path) {
    const base = appBasePath.endsWith("/") ? appBasePath : `${appBasePath}/`;

    return `${base}${path.replace(/^\/+/, "")}`;
  }

  function formatCount(count) {
    if (!count || count <= 0) {
      return "";
    }

    return count > 99 ? "99+" : count.toString();
  }

  function updateUnreadCount(count) {
    const bellButton = document.querySelector(".notification-bell-button");

    if (!bellButton) {
      return;
    }

    let countBadge = bellButton.querySelector(".notification-count");

    if (count > 0) {
      if (!countBadge) {
        countBadge = document.createElement("span");
        countBadge.className = "notification-count";
        bellButton.appendChild(countBadge);
      }

      countBadge.textContent = formatCount(count);
    } else if (countBadge) {
      countBadge.remove();
    }

    let headerSmall = document.querySelector(".notification-menu-header small");

    if (!headerSmall && count > 0) {
      const headerTitle = document.querySelector(
        ".notification-menu-header .notification-header-row > div"
      );

      if (headerTitle) {
        headerSmall = document.createElement("small");
        headerTitle.appendChild(headerSmall);
      }
    }

    if (headerSmall) {
      if (count > 0) {
        headerSmall.textContent = `${count} unread`;
      } else {
        headerSmall.remove();
      }
    }
  }

  function notificationIcon(type) {
    const iconMap = {
      TaskAssigned: "bi-person-check",
      TaskDueTomorrow: "bi-calendar-event",
      TaskDueToday: "bi-alarm",
      TaskOverdue: "bi-exclamation-triangle",
      LeaveRequest: "bi-calendar-plus",
      LeaveApproved: "bi-calendar-check",
      LeaveRejected: "bi-calendar-x",
      LeaveCancellationRequested: "bi-calendar-minus",
      LeaveCancellationApproved: "bi-calendar2-x",
      LeaveCancellationRejected: "bi-calendar2-check",
      EmployeeBirthday: "bi-balloon",
      EmployeeBirthdaySelf: "bi-balloon-heart",
      CompOffRequested: "bi-clock-history",
      CompOffApproved: "bi-clock",
      CompOffRejected: "bi-clock-fill",
      Login: "bi-box-arrow-in-right",
      InvoiceDue: "bi-receipt",
      InvoiceDueTomorrow: "bi-calendar-event",
      InvoiceDueToday: "bi-receipt-cutoff",
      InvoiceOverdue: "bi-exclamation-octagon",
      InvoiceSettled: "bi-check-circle",
      ExpenseSubmitted: "bi-send",
      ExpenseApproved: "bi-check-circle",
      ExpenseRejected: "bi-x-circle",
      ExpensePosted: "bi-journal-check",
      ExpenseReversed: "bi-arrow-counterclockwise",
      OfficeAssetAssigned: "bi-pc-display",
      OfficeAssetReturned: "bi-arrow-return-left",
      OfficeAssetUnderRepair: "bi-tools",
      OfficeAssetMaintenanceCompleted: "bi-wrench-adjustable-circle",
      InvoiceIssued: "bi-send-check",
      InvoiceCancelled: "bi-file-earmark-x",
      PaymentReceiptCancelled: "bi-receipt-cutoff",
      PaymentReceived: "bi-cash-coin",
      PayslipReleased: "bi-file-earmark-person",
      SalaryPaid: "bi-wallet2",
      VendorPaymentMade: "bi-bank2",
      SalaryAdvanceCreated: "bi-cash-stack",
      FullAndFinalCreated: "bi-file-earmark-lock",
      ProjectMeetingCreated: "bi-people",
      MomActionAssigned: "bi-list-check",
      ProjectRiskAssigned: "bi-shield-exclamation",
      ProjectRiskStatusChanged: "bi-arrow-repeat",
      ProjectRiskSeverityChanged: "bi-exclamation-diamond",
      GstSnapshotGenerated: "bi-calculator",
      GstSnapshotRegenerated: "bi-arrow-repeat",
      GstSnapshotVerified: "bi-patch-check",
      Gstr1Filed: "bi-file-earmark-check",
      Gstr3BFiled: "bi-file-earmark-check-fill",
      GstChallanPaid: "bi-bank",
      GstSnapshotLocked: "bi-lock",
      GstSnapshotReopened: "bi-unlock",
    };

    return iconMap[type] || "bi-info-circle";
  }

  function isBirthdayNotification(type) {
    return type === "EmployeeBirthday" || type === "EmployeeBirthdaySelf";
  }

  function prependNotification(notification) {
    const list = document.querySelector(".notification-list");

    if (!list) {
      return;
    }

    const emptyState = list.querySelector(".notification-empty");

    if (emptyState) {
      emptyState.remove();
    }

    const item = document.createElement("a");
    const notificationId = getValue(notification, "id", "Id", "");
    const notificationType = getValue(notification, "notificationType", "NotificationType", "");
    item.className = `notification-item notification-unread notification-live-new${
      isBirthdayNotification(notificationType) ? " notification-birthday" : ""
    }`;

    item.href = appUrl(`Notification/Open/${notificationId}`);

    item.innerHTML = `
            <div class="notification-icon">
                <i class="bi ${notificationIcon(notificationType)}"></i>
            </div>
            <div class="notification-content">
                <div class="notification-title"></div>
                <div class="notification-message"></div>
                <div class="notification-time"></div>
            </div>
            <span class="notification-unread-dot"></span>
        `;

    item.querySelector(".notification-title").textContent = getValue(
      notification,
      "title",
      "Title",
      "Notification"
    );

    item.querySelector(".notification-message").textContent = getValue(
      notification,
      "message",
      "Message",
      ""
    );

    item.querySelector(".notification-time").textContent = getValue(
      notification,
      "createdOn",
      "CreatedOn",
      "Just now"
    );

    const row = document.createElement("div");
    row.className = "notification-row";
    row.dataset.notificationId = notificationId;
    row.appendChild(item);

    const template = document.getElementById("notification-dismiss-template");
    const dismissForm = template?.content.querySelector("form")?.cloneNode(true);

    if (dismissForm && /^\d+$/.test(String(notificationId)) && Number(notificationId) > 0) {
      dismissForm.action = appUrl(`Notification/Dismiss/${notificationId}`);
      row.appendChild(dismissForm);
    }

    list.prepend(row);

    const rows = list.querySelectorAll(".notification-row");
    if (rows.length > 10) {
      rows[rows.length - 1].remove();
    }
  }

  function ensureToastHost() {
    let host = document.querySelector(".notification-toast-host");

    if (!host) {
      host = document.createElement("div");
      host.className = "notification-toast-host";
      document.body.appendChild(host);
    }

    return host;
  }

  function showToast(notification) {
    if (!preferences.toast) {
      logStatus("Toast skipped because toast preference is disabled.");
      return;
    }

    const host = ensureToastHost();
    const toast = document.createElement("div");
    const notificationId = getValue(notification, "id", "Id", "");
    const notificationType = getValue(notification, "notificationType", "NotificationType", "");

    toast.className = isBirthdayNotification(notificationType)
      ? "notification-toast notification-toast-birthday"
      : "notification-toast";
    toast.innerHTML = `
            <div class="notification-icon">
                <i class="bi ${notificationIcon(notificationType)}"></i>
            </div>
            <div class="notification-content">
                <div class="notification-title"></div>
                <div class="notification-message"></div>
            </div>
            <button type="button"
                    class="notification-toast-close"
                    aria-label="Dismiss notification">
                <i class="bi bi-x-lg"></i>
            </button>
        `;

    toast.querySelector(".notification-title").textContent = getValue(
      notification,
      "title",
      "Title",
      "Notification"
    );

    toast.querySelector(".notification-message").textContent = getValue(
      notification,
      "message",
      "Message",
      ""
    );

    toast.addEventListener("click", function (event) {
      if (event.target.closest(".notification-toast-close")) {
        toast.addEventListener("click", function (event) {
          if (event.target.closest(".notification-toast-close")) {
            pauseToastTimer();
            toast.remove();
            return;
          }

          window.location.href = appUrl(`Notification/Open/${notificationId}`);
        });
        toast.remove();
        return;
      }

      window.location.href = appUrl(`Notification/Open/${notificationId}`);
    });

    host.appendChild(toast);

    window.requestAnimationFrame(function () {
      toast.classList.add("show");
    });

    let hideTimer;

    function pauseToastTimer() {
      window.clearTimeout(hideTimer);
    }

    function startToastTimer() {
      pauseToastTimer();

      if (toast.matches(":hover, :focus-within")) {
        return;
      }

      hideTimer = window.setTimeout(function () {
        toast.classList.remove("show");
        window.setTimeout(() => toast.remove(), 220);
      }, 15000);
    }

    toast.addEventListener("mouseenter", pauseToastTimer);
    toast.addEventListener("focusin", pauseToastTimer);
    toast.addEventListener("mouseleave", startToastTimer);
    toast.addEventListener("focusout", function () {
      window.requestAnimationFrame(startToastTimer);
    });

    startToastTimer();
  }

  function playNotificationSound() {
    if (!preferences.sound) {
      return;
    }

    const AudioContext = window.AudioContext || window.webkitAudioContext;

    if (!AudioContext) {
      return;
    }

    try {
      const audioContext = new AudioContext();
      const oscillator = audioContext.createOscillator();
      const gain = audioContext.createGain();

      oscillator.type = "sine";
      oscillator.frequency.setValueAtTime(740, audioContext.currentTime);

      gain.gain.setValueAtTime(0.0001, audioContext.currentTime);
      gain.gain.exponentialRampToValueAtTime(0.08, audioContext.currentTime + 0.02);
      gain.gain.exponentialRampToValueAtTime(0.0001, audioContext.currentTime + 0.35);

      oscillator.connect(gain);
      gain.connect(audioContext.destination);

      oscillator.start();
      oscillator.stop(audioContext.currentTime + 0.36);

      oscillator.onended = function () {
        audioContext.close();
      };
    } catch {
      // Browser autoplay rules may block sound; notifications still work.
    }
  }

  // Dismiss a notification and update all visible copies of that row.
  document.addEventListener("submit", async function (event) {
    const form = event.target;
    if (!(form instanceof HTMLFormElement) || !form.matches(".notification-dismiss-form")) {
      return;
    }

    event.preventDefault();

    const row = form.closest(".notification-row");
    const button = form.querySelector("button");
    if (!row || !button || button.disabled) {
      return;
    }

    button.disabled = true;

    try {
      const response = await fetch(form.action, {
        method: "POST",
        body: new FormData(form),
        headers: { Accept: "application/json" },
      });

      if (!response.ok) {
        throw new Error("Dismissal failed.");
      }

      const { unreadCount } = await response.json();

      document.querySelectorAll(".notification-row").forEach(function (item) {
        if (item.dataset.notificationId === row.dataset.notificationId) {
          item.remove();
        }
      });

      updateUnreadCount(unreadCount);

      const bellList = document.querySelector(".notification-list");
      if (bellList && !bellList.querySelector(".notification-row, .notification-empty")) {
        const empty = document.createElement("div");
        empty.className = "notification-empty";
        empty.innerHTML =
          '<i class="bi bi-bell-slash" aria-hidden="true"></i><span>No notifications</span>';
        bellList.appendChild(empty);
      }

      const inboxList = document.querySelector(".notification-page-list");
      if (inboxList && !inboxList.querySelector(".notification-row, .empty-state")) {
        const empty = document.createElement("div");
        empty.className = "empty-state";
        empty.innerHTML =
          '<i class="bi bi-bell-slash" aria-hidden="true"></i><p>No notifications on this page.</p>';
        inboxList.appendChild(empty);
      }
    } catch {
      button.disabled = false;
      window.alert("Could not dismiss the notification. Please try again.");
    }
  });

  function openUnreadNotificationsOnLogin() {
    const marker = document.getElementById("showUnreadNotificationsOnLogin");
    const bell = document.querySelector(".notification-bell-button");
    const mobileViewport = window.matchMedia("(max-width: 992px)");
    if (mobileViewport.matches) {
      marker?.remove();
      return;
    }

    if (!marker || !bell?.querySelector(".notification-count") || !window.bootstrap?.Dropdown) {
      return;
    }

    const loginOverlays = [
      ".employee-welcome-overlay",
      ".birthday-celebration-overlay",
      ".holiday-popup-overlay",
      "#adminHolidayModalOverlay.show",
    ].join(", ");

    function openWhenClear() {
      if (document.querySelector(loginOverlays)) {
        return;
      }

      observer.disconnect();
      marker.remove();

      if (!mobileViewport.matches && bell.querySelector(".notification-count")) {
        window.bootstrap.Dropdown.getOrCreateInstance(bell).show();
      }
    }

    const observer = new MutationObserver(openWhenClear);

    // The Admin holiday script opens its reminder 600 ms after initialization.
    const startDelay = document.getElementById("adminHolidayConfirmData") ? 700 : 0;

    window.setTimeout(function () {
      observer.observe(document.body, {
        childList: true,
        subtree: true,
        attributes: true,
        attributeFilter: ["class"],
      });

      openWhenClear();
    }, startDelay);
  }

  if (document.readyState === "loading") {
    document.addEventListener("DOMContentLoaded", openUnreadNotificationsOnLogin, { once: true });
  } else {
    openUnreadNotificationsOnLogin();
  }

  if (!window.signalR) {
    return;
  }

  const connection = new signalR.HubConnectionBuilder()
    .withUrl(appUrl("notificationHub"))
    .withAutomaticReconnect()
    .build();

  connection.on("ReceiveNotification", function (notification) {
    logStatus("Live notification received.", notification);

    const unreadCount = getValue(notification, "unreadCount", "UnreadCount", 0);

    updateUnreadCount(unreadCount || 0);
    prependNotification(notification);
    showToast(notification);
    playNotificationSound();
  });

  window.aryamanTestNotificationToast = function () {
    showToast({
      id: 0,
      title: "Test notification",
      message: "Toast popup is working on this browser.",
      notificationType: "System",
      createdOn: "Just now",
    });
  };

  connection
    .start()
    .then(function () {
      logStatus("SignalR connected.");
    })
    .catch(function (error) {
      logStatus("SignalR connection failed.", error);
      // Real-time updates are enhancement-only. Normal notification pages still work.
    });
})();
