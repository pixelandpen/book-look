const BASE_PATH = (window.__BOOKLOOK_BASE_PATH__ || "").replace(/\/+$/, "");
const apiUrl = (path) => `${BASE_PATH}${path}`;

const state = {
  user: null,
  accountOverview: null,
  devVerificationToken: null,
  mfaUseRecovery: false,
  lastRecoveryCodes: [],
  dashboard: null,
  dashboardLibrary: "",
  historyFilter: { status: "all", wasReadOrUsed: "", library: "", search: "" },
  catalogFilter: { library: "", search: "" },
  feedbackDraft: { checkoutId: null, wasReadOrUsed: null, rating: null }
};

const $ = (id) => document.getElementById(id);

function escapeHtml(value) {
  return String(value ?? "")
    .replaceAll("&", "&amp;")
    .replaceAll("<", "&lt;")
    .replaceAll(">", "&gt;")
    .replaceAll('"', "&quot;")
    .replaceAll("'", "&#39;");
}

function showToast(message) {
  const el = $("toast");
  el.textContent = message;
  el.classList.remove("hidden");
  clearTimeout(showToast._timer);
  showToast._timer = setTimeout(() => el.classList.add("hidden"), 3600);
}

async function copyText(text, label = "Copied to clipboard.") {
  try {
    await navigator.clipboard.writeText(text);
    showToast(label);
  } catch {
    showToast("Select and copy the text manually.");
  }
}

async function apiFetch(path, options = {}) {
  const res = await fetch(apiUrl(path), {
    credentials: "same-origin",
    headers: {
      "Content-Type": "application/json",
      "X-Requested-With": "BookLook",
      ...(options.headers || {})
    },
    ...options
  });

  if (res.status === 401 && !path.startsWith("/api/auth")) {
    showAuthGate("login");
    throw new Error("Please sign in to continue.");
  }

  if (res.status === 204) {
    return null;
  }

  const text = await res.text();
  const data = text ? JSON.parse(text) : null;

  if (!res.ok) {
    const validationMsg = data?.errors
      ? Object.values(data.errors).flat().join(" ")
      : null;
    const msg = validationMsg || data?.message || data?.detail || data?.error || `Request failed (${res.status})`;
    const err = new Error(msg);
    err.status = res.status;
    err.data = data;
    throw err;
  }

  return data;
}

// --- Auth Gate & Mode Switching ---

function showAuthGate(mode = "login") {
  state.user = null;
  state.dashboard = null;
  state.accountOverview = null;
  $("app-shell").classList.add("hidden");
  $("auth-gate").classList.remove("hidden");
  setAuthMode(mode);
}

function showAppShell(user) {
  state.user = user;
  $("auth-gate").classList.add("hidden");
  $("app-shell").classList.remove("hidden");
  $("topbar-family-sub").textContent = `${user.familyName} • KPL & WPL`;
  updateDevVerifyBanner();
}

function updateDevVerifyBanner() {
  const show = Boolean(state.devVerificationToken && state.user && !state.user.emailVerified);
  $("dev-verify-banner").classList.toggle("hidden", !show);
}

function setAuthMode(mode) {
  const hideTabs = mode === "mfa" || mode === "forgot" || mode === "reset";
  $("auth-mode-tabs").classList.toggle("hidden", hideTabs);
  $("login-form").classList.toggle("hidden", mode !== "login");
  $("register-form").classList.toggle("hidden", mode !== "register");
  $("mfa-form").classList.toggle("hidden", mode !== "mfa");
  $("forgot-form").classList.toggle("hidden", mode !== "forgot");
  $("reset-form").classList.toggle("hidden", mode !== "reset");

  document.querySelectorAll("#auth-mode-tabs .seg-btn").forEach((btn) => {
    btn.classList.toggle("active", btn.dataset.authMode === mode);
  });

  $("login-error").classList.add("hidden");
  $("register-error").classList.add("hidden");
  $("mfa-error").classList.add("hidden");
  $("forgot-error").classList.add("hidden");
  $("forgot-result").classList.add("hidden");
  $("reset-error").classList.add("hidden");

  if (mode === "mfa") {
    state.mfaUseRecovery = false;
    syncMfaChallengeUi();
    $("mfa-code").value = "";
    $("mfa-code").focus();
  } else if (mode === "forgot") {
    $("forgot-email").value = $("login-email").value || "";
    $("forgot-email").focus();
  } else if (mode === "reset") {
    $("reset-password").value = "";
    $("reset-password").focus();
  }
}

function syncMfaChallengeUi() {
  const recovery = state.mfaUseRecovery;
  $("mfa-code-label").textContent = recovery ? "Single-Use Recovery Code" : "6-Digit Authenticator Code";
  $("mfa-code").placeholder = recovery ? "ABCD-EFGH" : "123456";
  $("mfa-code").inputMode = recovery ? "text" : "numeric";
  $("mfa-challenge-hint").textContent = recovery
    ? "Enter one of the 8-character recovery codes you saved when setting up MFA."
    : "Enter the 6-digit code from your authenticator app (Apple Passwords, 1Password, Google Authenticator, etc.).";
  $("btn-toggle-recovery").textContent = recovery
    ? "Use 6-digit authenticator code instead"
    : "Use a recovery code instead";
}

function applyUrlActionParams() {
  const params = new URLSearchParams(window.location.search);
  const invite = params.get("invite");
  const reset = params.get("reset");
  const verify = params.get("verify");

  if (invite) {
    $("register-invite-token").value = invite;
    $("invite-banner").classList.remove("hidden");
    $("register-family-field").classList.add("hidden");
    $("btn-register-submit").textContent = "Join Family Workspace";
  }

  if (reset) {
    $("reset-token").value = reset;
  }

  return { hasInvite: Boolean(invite), resetToken: reset, verifyToken: verify };
}

// --- Formatting & Cards ---

function formatDate(isoDate) {
  if (!isoDate) return "";
  const [y, m, d] = isoDate.split("-").map(Number);
  const dt = new Date(Date.UTC(y, m - 1, d));
  return dt.toLocaleDateString(undefined, { month: "short", day: "numeric", year: "numeric", timeZone: "UTC" });
}

function formatDateRange(item) {
  const start = formatDate(item.firstCheckedOutOn);
  if (item.returnedOn) {
    return `${start} → ${formatDate(item.returnedOn)} (${item.daysHeld}d)`;
  }
  return `Out ${start} • Due ${formatDate(item.dueDate)}`;
}

function formatRenewals(item) {
  if (item.maxRenewals != null && item.maxRenewals > 0) {
    return `Renewals: ${item.renewalCount}/${item.maxRenewals}`;
  }
  if (item.renewalCount <= 0) {
    return "Not renewed yet";
  }
  return item.renewalCount === 1 ? "Renewed 1 time" : `Renewed ${item.renewalCount} times`;
}

function renderCheckoutCard(item) {
  const libClass = item.libraryShortCode === "KPL" ? "badge-kpl" : "badge-wpl";
  const readBadge = item.wasReadOrUsed === true
    ? `<span class="badge badge-rating">${item.rating ? `★ ${item.rating}/5` : "Read • Unrated"}</span>`
    : item.wasReadOrUsed === false
      ? `<span class="badge badge-media">Not read • N/A</span>`
      : "";

  const holdBanner = item.hasHoldsByOthers
    ? `<div class="hold-alert">⚠ Hold by another patron — cannot renew, must be returned by ${escapeHtml(formatDate(item.dueDate))}.</div>`
    : item.urgencyStatus === "overdue"
      ? `<div class="hold-alert">⚠ Past due items cannot be renewed — please return soon.</div>`
      : "";

  const renewButton = item.returnedOn
    ? ""
    : item.canRenewNow
      ? `<button class="btn btn-primary btn-sm" data-action="renew" data-id="${item.id}" type="button">Renew</button>`
      : `<button class="btn btn-ghost btn-sm" disabled title="${escapeHtml(item.renewalBlockReason || "Cannot renew")}" type="button">Cannot Renew</button>`;

  const feedbackLabel = item.wasReadOrUsed === null ? "Rate / Read?" : "Edit Rating";

  return `
    <article class="item-card urgency-${escapeHtml(item.urgencyStatus)}">
      <div class="card-top">
        <div>
          <h3 class="item-title">${escapeHtml(item.title)}</h3>
          ${item.author ? `<p class="item-author">${escapeHtml(item.author)}</p>` : ""}
        </div>
        <span class="badge badge-${escapeHtml(item.urgencyStatus)}">${escapeHtml(item.urgencyLabel)}</span>
      </div>

      <div class="badges-row">
        <span class="badge ${libClass}">${escapeHtml(item.libraryShortCode)}</span>
        <span class="badge badge-member">${escapeHtml(item.memberDisplayName)}</span>
        <span class="badge badge-media">${escapeHtml(item.mediaType)}</span>
        ${item.hasHoldsByOthers ? `<span class="badge badge-hold">Has Hold</span>` : ""}
        ${readBadge}
      </div>

      <div class="meta-row">
        <span>${escapeHtml(formatDateRange(item))}</span>
        <span>${escapeHtml(formatRenewals(item))}</span>
        ${item.callNumber ? `<span>${escapeHtml(item.callNumber)}</span>` : ""}
      </div>

      ${item.notes ? `<div class="muted" style="font-size:0.84rem;">“${escapeHtml(item.notes)}”</div>` : ""}
      ${holdBanner}

      <div class="card-actions">
        ${renewButton}
        <button class="btn btn-ghost btn-sm" data-action="feedback" data-id="${item.id}" type="button">${feedbackLabel}</button>
        ${item.catalogUrl ? `<a class="btn btn-ghost btn-sm" href="${escapeHtml(item.catalogUrl)}" target="_blank" rel="noopener noreferrer" style="text-decoration:none;">Catalogue ↗</a>` : ""}
      </div>
    </article>
  `;
}

function renderHoldCard(hold) {
  const libClass = hold.libraryShortCode === "KPL" ? "badge-kpl" : "badge-wpl";
  const statusBadge = hold.isReadyForPickup
    ? `<span class="badge badge-on_time">Ready for Pickup</span>`
    : `<span class="badge badge-media">${escapeHtml(hold.statusLabel)}</span>`;

  return `
    <article class="item-card ${hold.isReadyForPickup ? "urgency-pickup" : ""}">
      <div class="card-top">
        <div>
          <h3 class="item-title">${escapeHtml(hold.title)}</h3>
          ${hold.author ? `<p class="item-author">${escapeHtml(hold.author)}</p>` : ""}
        </div>
        ${statusBadge}
      </div>
      <div class="badges-row">
        <span class="badge ${libClass}">${escapeHtml(hold.libraryShortCode)}</span>
        <span class="badge badge-member">${escapeHtml(hold.memberDisplayName)}</span>
        <span class="badge badge-media">${escapeHtml(hold.mediaType)}</span>
      </div>
      <div class="meta-row">
        ${hold.pickupLocation ? `<span>Pickup: <strong>${escapeHtml(hold.pickupLocation)}</strong></span>` : ""}
        ${hold.pickupByDate ? `<span>Hold until ${escapeHtml(formatDate(hold.pickupByDate))}</span>` : ""}
        ${hold.placedOn ? `<span>Placed ${escapeHtml(formatDate(hold.placedOn))}</span>` : ""}
      </div>
      ${hold.catalogUrl ? `<div class="card-actions"><a class="btn btn-ghost btn-sm" href="${escapeHtml(hold.catalogUrl)}" target="_blank" rel="noopener noreferrer" style="text-decoration:none;">View in Catalogue ↗</a></div>` : ""}
    </article>
  `;
}

function filterByDashboardLibrary(items) {
  if (!state.dashboardLibrary) return items;
  return items.filter((item) => item.librarySystem === state.dashboardLibrary);
}

function renderDashboard(data) {
  state.dashboard = data;
  $("demo-banner").classList.toggle("hidden", !data.usingDemoProviders);

  const overdueItems = filterByDashboardLibrary(data.overdueItems || []);
  const almostDueItems = filterByDashboardLibrary(data.almostDueItems || []);
  const onTimeItems = filterByDashboardLibrary(data.onTimeItems || []);
  const readyHolds = filterByDashboardLibrary(data.readyForPickupHolds || []);
  const otherHolds = filterByDashboardLibrary((data.activeHolds || []).filter((h) => !h.isReadyForPickup));

  const activeCheckoutsCount = overdueItems.length + almostDueItems.length + onTimeItems.length;
  const renewableAlmostDueCount = almostDueItems.filter((i) => i.canRenewNow).length;

  $("stat-overdue").textContent = overdueItems.length;
  $("stat-almost").textContent = almostDueItems.length;
  $("stat-ready-holds").textContent = readyHolds.length;
  $("stat-active").textContent = activeCheckoutsCount;

  const hasMembers = data.members.length > 0;
  const hasAnyVisible = activeCheckoutsCount > 0 || readyHolds.length > 0 || otherHolds.length > 0;

  $("dashboard-empty").classList.toggle("hidden", hasMembers && hasAnyVisible);
  if (!hasMembers) {
    $("dashboard-empty").querySelector("h2").textContent = "Welcome to Book Look";
  } else if (!hasAnyVisible) {
    const libName = state.dashboardLibrary === "Kpl"
      ? "Kitchener Public Library (KPL)"
      : state.dashboardLibrary === "Wpl"
        ? "Waterloo Public Library (WPL)"
        : "your library cards";
    $("dashboard-empty").querySelector("h2").textContent = `No Active Items for ${libName}`;
  }

  $("quick-actions").classList.toggle("hidden", renewableAlmostDueCount <= 0);
  $("renewable-count").textContent = renewableAlmostDueCount;

  $("section-ready-holds").classList.toggle("hidden", readyHolds.length === 0);
  $("list-ready-holds").innerHTML = readyHolds.map(renderHoldCard).join("");

  renderSection("section-overdue", "list-overdue", overdueItems);
  renderSection("section-almost", "list-almost", almostDueItems);
  renderSection("section-ontime", "list-ontime", onTimeItems);

  $("section-other-holds").classList.toggle("hidden", otherHolds.length === 0);
  $("list-other-holds").innerHTML = otherHolds.map(renderHoldCard).join("");

  renderMembers(data.members);
}

function renderSection(sectionId, listId, items) {
  const section = $(sectionId);
  const list = $(listId);
  section.classList.toggle("hidden", items.length === 0);
  list.innerHTML = items.map(renderCheckoutCard).join("");
}

function renderMembers(members) {
  const container = $("members-list");
  if (!members.length) {
    container.innerHTML = `<div class="empty-state"><p class="muted">No library cards added yet. Tap <strong>+ Add Card</strong> to register a KPL or WPL card.</p></div>`;
    return;
  }

  container.innerHTML = members.map((m) => {
    const libClass = m.libraryShortCode === "KPL" ? "badge-kpl" : "badge-wpl";
    const syncInfo = m.lastSyncedAt
      ? `Synced ${new Date(m.lastSyncedAt).toLocaleString()}`
      : "Never synced yet";
    const finesText = `$${Number(m.finesBalance || 0).toFixed(2)} fines`;
    return `
      <article class="item-card">
        <div class="card-top">
          <div>
            <h3 class="item-title">${escapeHtml(m.displayName)}</h3>
            <p class="item-author">${escapeHtml(m.libraryName)} • Card ${escapeHtml(m.maskedCardNumber)}</p>
          </div>
          <span class="badge ${libClass}">${escapeHtml(m.libraryShortCode)}</span>
        </div>
        <div class="badges-row">
          <span class="badge badge-media">🔒 AES-256-GCM (v2 AEAD)</span>
          <span class="badge badge-member">${m.activeCheckoutCount} checkouts</span>
          <span class="badge badge-member">${m.activeHoldCount} holds</span>
          ${m.readyForPickupCount ? `<span class="badge badge-on_time">${m.readyForPickupCount} ready for pickup</span>` : ""}
          ${m.overdueCount ? `<span class="badge badge-overdue">${m.overdueCount} overdue</span>` : ""}
          ${m.almostDueCount ? `<span class="badge badge-almost_due">${m.almostDueCount} almost due</span>` : ""}
          ${m.autoRenewAlmostDue ? `<span class="badge badge-on_time">Auto-renew ON</span>` : ""}
        </div>
        <div class="meta-row">
          ${m.homeLibrary ? `<span>Home: ${escapeHtml(m.homeLibrary)}</span>` : ""}
          ${m.cardExpiresOn ? `<span>Expires ${escapeHtml(formatDate(m.cardExpiresOn))}</span>` : ""}
          <span>${escapeHtml(finesText)}</span>
          <span>${escapeHtml(syncInfo)}</span>
          ${m.lastSyncError ? `<span style="color:var(--danger);">${escapeHtml(m.lastSyncError)}</span>` : ""}
        </div>
        <div class="card-actions">
          <button class="btn btn-primary btn-sm" data-action="sync-member" data-id="${m.id}" type="button">Sync Now</button>
          <a class="btn btn-ghost btn-sm" href="${escapeHtml(m.portalUrl)}" target="_blank" rel="noopener noreferrer" style="text-decoration:none;">Account Portal ↗</a>
          <button class="btn btn-ghost btn-sm" data-action="edit-member" data-id="${m.id}" type="button">Edit</button>
          <button class="btn btn-danger btn-sm" data-action="delete-member" data-id="${m.id}" type="button">Remove</button>
        </div>
      </article>
    `;
  }).join("");
}

// --- Account & Security View ---

function renderAccountOverview(data) {
  state.accountOverview = data;
  const user = data.currentUser;
  state.user = user;
  $("topbar-family-sub").textContent = `${user.familyName} • KPL & WPL`;
  updateDevVerifyBanner();

  $("acct-display-name").textContent = `${user.displayName} (${user.familyName})`;
  $("acct-email").textContent = user.email;
  $("acct-role-badge").textContent = user.role;

  $("acct-status-badges").innerHTML = `
    <span class="badge ${user.emailVerified ? "badge-on_time" : "badge-almost_due"}">
      ${user.emailVerified ? "✓ Email Verified" : "Email Unverified"}
    </span>
    <span class="badge ${user.mfaEnabled ? "badge-on_time" : "badge-overdue"}">
      ${user.mfaEnabled ? "🛡️ TOTP MFA Enabled" : "⚠ MFA Not Enabled"}
    </span>
  `;

  // MFA panel
  const mfaBadge = $("mfa-status-badge");
  mfaBadge.textContent = user.mfaEnabled ? "Active" : "Off";
  mfaBadge.className = `badge ${user.mfaEnabled ? "badge-on_time" : "badge-almost_due"}`;
  $("mfa-off-panel").classList.toggle("hidden", user.mfaEnabled);
  $("mfa-on-panel").classList.toggle("hidden", !user.mfaEnabled);
  if (user.mfaEnabled) {
    $("mfa-setup-box").classList.add("hidden");
    $("mfa-recovery-count-text").textContent =
      `You have ${data.unusedRecoveryCodesCount} unused single-use recovery code(s) remaining.`;
  }

  // Family users
  $("family-users-list").innerHTML = data.familyUsers.map((u) => `
    <div class="mini-row">
      <div>
        <strong>${escapeHtml(u.displayName)}</strong>
        <div class="muted">${escapeHtml(u.email)}</div>
      </div>
      <div class="badges-row">
        <span class="badge badge-member">${escapeHtml(u.role)}</span>
        <span class="badge ${u.mfaEnabled ? "badge-on_time" : "badge-media"}">${u.mfaEnabled ? "MFA" : "No MFA"}</span>
      </div>
    </div>
  `).join("");

  // Owner-only sections
  const isOwner = user.role === "Owner";
  $("family-invite-section").classList.toggle("hidden", !isOwner);
  $("family-settings-card").classList.toggle("hidden", !isOwner);
  $("delete-family-checkbox-wrap").classList.toggle("hidden", !isOwner);

  if (isOwner) {
    $("settings-family-name").value = user.familyName;
    $("settings-threshold").value = data.almostDueThresholdDays;

    const invList = $("pending-invitations-list");
    if (!data.pendingInvitations.length) {
      invList.innerHTML = `<div class="muted" style="font-size:0.82rem;">No pending invitations.</div>`;
    } else {
      invList.innerHTML = data.pendingInvitations.map((inv) => `
        <div class="mini-row">
          <div>
            <strong>${escapeHtml(inv.email)}</strong>
            <div class="muted">${escapeHtml(inv.role)} • Expires ${new Date(inv.expiresAt).toLocaleDateString()}</div>
          </div>
          <button class="btn btn-danger btn-sm" data-action="revoke-invite" data-id="${inv.id}" type="button">Revoke</button>
        </div>
      `).join("");
    }
  }

  // Audit log
  const auditList = $("audit-log-list");
  if (!data.recentAuditEvents.length) {
    auditList.innerHTML = `<div class="muted" style="font-size:0.82rem;">No security activity recorded yet.</div>`;
  } else {
    auditList.innerHTML = data.recentAuditEvents.map((ev) => `
      <div class="mini-row" style="align-items:flex-start;">
        <div>
          <strong>${escapeHtml(ev.eventType)}</strong>
          ${ev.detail ? `<div class="muted">${escapeHtml(ev.detail)}</div>` : ""}
        </div>
        <span class="muted" style="white-space:nowrap; font-size:0.76rem;">${new Date(ev.createdAt).toLocaleString()}</span>
      </div>
    `).join("");
  }
}

function showRecoveryCodes(codes) {
  state.lastRecoveryCodes = codes;
  $("mfa-recovery-grid").innerHTML = codes.map((c) => `<div class="recovery-code">${escapeHtml(c)}</div>`).join("");
  $("mfa-recovery-display").classList.remove("hidden");
}

async function loadAccountOverview() {
  const data = await apiFetch("/api/account");
  renderAccountOverview(data);
}

async function loadDashboard(refresh = false) {
  const data = await apiFetch(`/api/dashboard${refresh ? "?refresh=true" : ""}`);
  renderDashboard(data);
}

async function loadHistory() {
  const params = new URLSearchParams();
  if (state.historyFilter.status) params.set("status", state.historyFilter.status);
  if (state.historyFilter.wasReadOrUsed !== "") params.set("wasReadOrUsed", state.historyFilter.wasReadOrUsed);
  if (state.historyFilter.library) params.set("library", state.historyFilter.library);
  if (state.historyFilter.search) params.set("search", state.historyFilter.search);

  const items = await apiFetch(`/api/checkouts?${params.toString()}`);
  state.lastHistoryItems = items;

  const list = $("history-list");
  if (!items.length) {
    list.innerHTML = `<div class="empty-state"><p class="muted">No matching checkout history records yet.</p></div>`;
    return;
  }
  list.innerHTML = items.map(renderCheckoutCard).join("");
}

async function loadCatalog() {
  const params = new URLSearchParams();
  if (state.catalogFilter.library) params.set("library", state.catalogFilter.library);
  if (state.catalogFilter.search) params.set("search", state.catalogFilter.search);

  const items = await apiFetch(`/api/catalog?${params.toString()}`);
  const list = $("catalog-list");
  if (!items.length) {
    list.innerHTML = `<div class="empty-state"><p class="muted">No catalogue entries saved for your family yet. Sync a library card to populate your catalogue.</p></div>`;
    return;
  }

  list.innerHTML = items.map((c) => {
    const libClass = c.libraryShortCode === "KPL" ? "badge-kpl" : "badge-wpl";
    const dateRange = c.lastCheckedOutOn
      ? `${formatDate(c.lastCheckedOutOn)}${c.lastReturnedOn ? ` → ${formatDate(c.lastReturnedOn)}` : " → Active"}`
      : "";
    return `
      <article class="item-card">
        <div class="card-top">
          <div>
            <h3 class="item-title">${escapeHtml(c.title)}</h3>
            ${c.author ? `<p class="item-author">${escapeHtml(c.author)}</p>` : ""}
          </div>
          <span class="badge ${libClass}">${escapeHtml(c.libraryShortCode)}</span>
        </div>
        <div class="badges-row">
          <span class="badge badge-media">${escapeHtml(c.mediaType)}</span>
          ${c.totalCheckouts > 0
            ? `<span class="badge badge-member">Borrowed ${c.totalCheckouts}×</span>`
            : `<span class="badge badge-hold">On Hold</span>`}
          ${c.isCurrentlyCheckedOut ? `<span class="badge badge-on_time">Currently Out</span>` : ""}
          ${c.averageRating ? `<span class="badge badge-rating">★ ${c.averageRating}/5</span>` : ""}
        </div>
        <div class="meta-row">
          ${dateRange ? `<span>${escapeHtml(dateRange)}</span>` : ""}
          ${c.isbn ? `<span>ISBN ${escapeHtml(c.isbn)}</span>` : ""}
          ${c.callNumber ? `<span>${escapeHtml(c.callNumber)}</span>` : ""}
          ${c.publisher ? `<span>${escapeHtml(c.publisher)}${c.publicationYear ? ` (${c.publicationYear})` : ""}</span>` : ""}
        </div>
        ${c.catalogUrl ? `<div class="card-actions"><a class="btn btn-ghost btn-sm" href="${escapeHtml(c.catalogUrl)}" target="_blank" rel="noopener noreferrer" style="text-decoration:none;">Catalogue ↗</a></div>` : ""}
      </article>
    `;
  }).join("");
}

function findCheckoutInMemory(checkoutId) {
  const pools = [
    ...(state.dashboard?.overdueItems || []),
    ...(state.dashboard?.almostDueItems || []),
    ...(state.dashboard?.onTimeItems || []),
    ...(state.dashboard?.recentReturns || []),
    ...(state.lastHistoryItems || [])
  ];
  return pools.find((x) => x.id === checkoutId);
}

// Feedback Modal Logic
function openFeedbackModal(checkoutId) {
  const item = findCheckoutInMemory(checkoutId);
  if (!item) return;

  state.feedbackDraft = {
    checkoutId,
    wasReadOrUsed: item.wasReadOrUsed,
    rating: item.rating
  };

  $("feedback-checkout-id").value = checkoutId;
  $("feedback-item-summary").innerHTML = `
    <strong>${escapeHtml(item.title)}</strong><br />
    <span class="muted">${escapeHtml(item.memberDisplayName)} • ${escapeHtml(formatDateRange(item))}</span>
  `;
  $("feedback-notes").value = item.notes || "";
  $("feedback-form-error").classList.add("hidden");
  syncFeedbackControls();
  $("feedback-modal").classList.remove("hidden");
}

function syncFeedbackControls() {
  const { wasReadOrUsed, rating } = state.feedbackDraft;

  document.querySelectorAll("#read-segmented .seg-btn").forEach((btn) => {
    const val = btn.dataset.value === "true" ? true : btn.dataset.value === "false" ? false : null;
    btn.classList.toggle("active", val === wasReadOrUsed);
  });

  const canRate = wasReadOrUsed === true;
  document.querySelectorAll("#stars-row .star-btn").forEach((btn) => {
    const starVal = Number(btn.dataset.rating);
    btn.disabled = !canRate;
    btn.classList.toggle("lit", canRate && rating != null && starVal <= rating);
  });

  $("rating-readout").textContent = !canRate
    ? (wasReadOrUsed === false ? "N/A (not read/used)" : "Select 'Yes' to rate")
    : (rating ? `${rating} / 5` : "Tap a star");
}

// Member Modal Logic
function openMemberModal(existingMember = null) {
  $("member-form-error").classList.add("hidden");
  if (existingMember) {
    $("member-modal-title").textContent = "Edit Library Card";
    $("member-id").value = existingMember.id;
    $("member-name").value = existingMember.displayName;
    $("member-fullname").value = "";
    $("member-fullname").required = false;
    $("member-fullname-hint").textContent = "Leave blank to keep existing encrypted First and Last Name.";
    $("member-library").value = existingMember.librarySystem;
    $("member-library").disabled = true;
    $("member-card").value = "";
    $("member-card").required = false;
    $("member-card-hint").textContent = `Current card: ${existingMember.maskedCardNumber}. Leave blank to keep unchanged.`;
    $("member-password").value = "";
    $("member-password").required = false;
    $("member-password-hint").textContent = "Leave blank to keep existing encrypted PIN.";
    $("member-autorenew").checked = existingMember.autoRenewAlmostDue;
    $("save-member-btn").textContent = "Save Changes";
  } else {
    $("member-modal-title").textContent = "Add Library Card";
    $("member-id").value = "";
    $("member-name").value = "";
    $("member-fullname").value = "";
    $("member-fullname").required = true;
    $("member-fullname-hint").textContent = "Required by KPL & WPL login. Encrypted with per-family AES-256-GCM at rest.";
    $("member-library").value = "Kpl";
    $("member-library").disabled = false;
    $("member-card").value = "";
    $("member-card").required = true;
    $("member-card-hint").textContent = "Spaces are stripped automatically and encrypted with AES-256-GCM.";
    $("member-password").value = "";
    $("member-password").required = true;
    $("member-password-hint").textContent = "Never displayed back or logged.";
    $("member-autorenew").checked = false;
    $("save-member-btn").textContent = "Save & Sync";
  }
  $("member-modal").classList.remove("hidden");
}

function switchTab(viewName) {
  document.querySelectorAll(".view").forEach((v) => v.classList.add("hidden"));
  $(`view-${viewName}`).classList.remove("hidden");
  document.querySelectorAll(".nav-tab").forEach((t) => {
    t.classList.toggle("active", t.dataset.view === viewName);
  });

  if (viewName === "history") loadHistory().catch((e) => showToast(e.message));
  if (viewName === "catalog") loadCatalog().catch((e) => showToast(e.message));
  if (viewName === "account") loadAccountOverview().catch((e) => showToast(e.message));
}

function wireEvents() {
  // Auth mode switcher
  document.querySelectorAll("#auth-mode-tabs .seg-btn").forEach((btn) => {
    btn.addEventListener("click", () => setAuthMode(btn.dataset.authMode));
  });

  // Sign In
  $("login-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("login-error").classList.add("hidden");
    const btn = $("btn-login-submit");
    btn.disabled = true;
    try {
      const res = await apiFetch("/api/auth/login", {
        method: "POST",
        body: JSON.stringify({
          email: $("login-email").value,
          password: $("login-password").value,
          rememberMe: $("login-remember").checked
        })
      });
      $("login-password").value = "";

      if (res.status === "mfa_required") {
        setAuthMode("mfa");
        return;
      }

      showAppShell(res.user);
      switchTab("dashboard");
      await loadDashboard(true);
    } catch (err) {
      $("login-error").textContent = err.message;
      $("login-error").classList.remove("hidden");
    } finally {
      btn.disabled = false;
    }
  });

  // Register Family / Join via Invite
  $("register-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("register-error").classList.add("hidden");
    const btn = $("btn-register-submit");
    btn.disabled = true;
    try {
      const inviteToken = $("register-invite-token").value.trim() || null;
      const res = await apiFetch("/api/auth/register", {
        method: "POST",
        body: JSON.stringify({
          email: $("register-email").value,
          password: $("register-password").value,
          displayName: $("register-name").value,
          familyName: inviteToken ? null : ($("register-family").value.trim() || null),
          inviteToken
        })
      });
      $("register-password").value = "";
      state.devVerificationToken = res.devVerificationToken || null;

      if (window.location.search.includes("invite=")) {
        window.history.replaceState({}, "", `${BASE_PATH || "/"}`);
      }

      if (res.status === "verification_required") {
        $("login-email").value = res.email || "";
        setAuthMode("login");
        showToast(res.message || "Check your email to verify your account before signing in.");
        return;
      }

      showAppShell(res.user);
      switchTab("dashboard");
      await loadDashboard(true);
      showToast(`Welcome to ${res.user.familyName}!`);
    } catch (err) {
      $("register-error").textContent = err.message;
      $("register-error").classList.remove("hidden");
    } finally {
      btn.disabled = false;
    }
  });

  // Forgot / Reset Password flows
  $("btn-show-forgot").addEventListener("click", () => setAuthMode("forgot"));
  $("btn-forgot-back").addEventListener("click", () => setAuthMode("login"));
  $("btn-reset-back").addEventListener("click", () => {
    if (window.location.search.includes("reset=")) {
      window.history.replaceState({}, "", `${BASE_PATH || "/"}`);
    }
    setAuthMode("login");
  });

  $("forgot-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("forgot-error").classList.add("hidden");
    $("forgot-result").classList.add("hidden");
    const btn = $("btn-forgot-submit");
    btn.disabled = true;
    try {
      const res = await apiFetch("/api/auth/forgot-password", {
        method: "POST",
        body: JSON.stringify({ email: $("forgot-email").value })
      });
      if (res.devResetToken) {
        const resetUrl = `${window.location.origin}${BASE_PATH || ""}/?reset=${encodeURIComponent(res.devResetToken)}`;
        $("forgot-result").innerHTML = `${escapeHtml(res.message)}<br /><br /><strong>Local Dev Reset Link:</strong> <a href="${escapeHtml(resetUrl)}">Open Reset Form</a>`;
      } else {
        $("forgot-result").textContent = res.message;
      }
      $("forgot-result").classList.remove("hidden");
    } catch (err) {
      $("forgot-error").textContent = err.message;
      $("forgot-error").classList.remove("hidden");
    } finally {
      btn.disabled = false;
    }
  });

  $("reset-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("reset-error").classList.add("hidden");
    const btn = $("btn-reset-submit");
    btn.disabled = true;
    try {
      const res = await apiFetch("/api/auth/reset-password", {
        method: "POST",
        body: JSON.stringify({
          token: $("reset-token").value,
          newPassword: $("reset-password").value
        })
      });
      $("reset-password").value = "";
      $("login-email").value = res.email || "";
      if (window.location.search.includes("reset=")) {
        window.history.replaceState({}, "", `${BASE_PATH || "/"}`);
      }
      setAuthMode("login");
      showToast("Password updated! Please sign in with your new password.");
    } catch (err) {
      $("reset-error").textContent = err.message;
      $("reset-error").classList.remove("hidden");
    } finally {
      btn.disabled = false;
    }
  });

  // MFA Verification during Login
  $("btn-toggle-recovery").addEventListener("click", () => {
    state.mfaUseRecovery = !state.mfaUseRecovery;
    syncMfaChallengeUi();
    $("mfa-code").value = "";
    $("mfa-code").focus();
  });

  $("btn-mfa-cancel").addEventListener("click", async () => {
    await apiFetch("/api/auth/logout", { method: "POST" }).catch(() => {});
    setAuthMode("login");
  });

  $("mfa-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("mfa-error").classList.add("hidden");
    const btn = $("btn-mfa-verify");
    btn.disabled = true;
    try {
      const res = await apiFetch("/api/auth/mfa/verify", {
        method: "POST",
        body: JSON.stringify({
          code: $("mfa-code").value,
          isRecoveryCode: state.mfaUseRecovery,
          rememberMe: $("login-remember").checked
        })
      });
      $("mfa-code").value = "";
      showAppShell(res.user);
      switchTab("dashboard");
      await loadDashboard(true);
      if (res.usedRecoveryCode) {
        showToast(`Signed in with recovery code (${res.remainingRecoveryCodes} remaining).`);
      }
    } catch (err) {
      $("mfa-error").textContent = err.message;
      $("mfa-error").classList.remove("hidden");
    } finally {
      btn.disabled = false;
    }
  });

  // Dev email verification one-click button
  $("btn-dev-verify-now").addEventListener("click", async () => {
    if (!state.devVerificationToken) return;
    try {
      await apiFetch("/api/auth/verify-email", {
        method: "POST",
        body: JSON.stringify({ token: state.devVerificationToken })
      });
      state.devVerificationToken = null;
      if (state.user) state.user.emailVerified = true;
      updateDevVerifyBanner();
      showToast("Email verified!");
      if (!$("view-account").classList.contains("hidden")) {
        await loadAccountOverview();
      }
    } catch (err) {
      showToast(err.message);
    }
  });

  // Logout
  $("btn-logout").addEventListener("click", async () => {
    await apiFetch("/api/auth/logout", { method: "POST" });
    state.devVerificationToken = null;
    showAuthGate("login");
  });

  // Bottom navigation
  document.querySelectorAll(".nav-tab").forEach((tab) => {
    tab.addEventListener("click", () => switchTab(tab.dataset.view));
  });

  // --- MFA Management Events ---

  $("btn-mfa-start").addEventListener("click", async () => {
    try {
      const setup = await apiFetch("/api/auth/mfa/setup", { method: "POST" });
      $("mfa-qr-container").innerHTML = setup.qrCodeSvg;
      $("mfa-manual-key").textContent = setup.manualEntryKey;
      $("mfa-confirm-code").value = "";
      $("mfa-confirm-error").classList.add("hidden");
      $("mfa-setup-box").classList.remove("hidden");
    } catch (err) {
      showToast(err.message);
    }
  });

  $("btn-copy-mfa-key").addEventListener("click", () => {
    copyText($("mfa-manual-key").textContent.replaceAll(" ", ""), "Setup key copied.");
  });

  $("mfa-confirm-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("mfa-confirm-error").classList.add("hidden");
    try {
      const res = await apiFetch("/api/auth/mfa/confirm", {
        method: "POST",
        body: JSON.stringify({ code: $("mfa-confirm-code").value })
      });
      $("mfa-confirm-code").value = "";
      showRecoveryCodes(res.recoveryCodes);
      showToast("Two-factor authentication is now enabled!");
      await loadAccountOverview();
    } catch (err) {
      $("mfa-confirm-error").textContent = err.message;
      $("mfa-confirm-error").classList.remove("hidden");
    }
  });

  $("btn-copy-recovery").addEventListener("click", () => {
    copyText(state.lastRecoveryCodes.join("\n"), "Recovery codes copied.");
  });

  $("btn-toggle-regen-codes").addEventListener("click", () => {
    $("mfa-regen-form").classList.toggle("hidden");
    $("mfa-disable-form").classList.add("hidden");
  });

  $("btn-toggle-disable-mfa").addEventListener("click", () => {
    $("mfa-disable-form").classList.toggle("hidden");
    $("mfa-regen-form").classList.add("hidden");
  });

  $("mfa-regen-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("regen-error").classList.add("hidden");
    try {
      const res = await apiFetch("/api/auth/mfa/recovery-codes/regenerate", {
        method: "POST",
        body: JSON.stringify({
          currentPassword: $("regen-password").value,
          code: $("regen-code").value
        })
      });
      $("regen-password").value = "";
      $("regen-code").value = "";
      $("mfa-regen-form").classList.add("hidden");
      showRecoveryCodes(res.recoveryCodes);
      showToast("Generated 8 new recovery codes.");
      await loadAccountOverview();
    } catch (err) {
      $("regen-error").textContent = err.message;
      $("regen-error").classList.remove("hidden");
    }
  });

  $("mfa-disable-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("disable-mfa-error").classList.add("hidden");
    try {
      await apiFetch("/api/auth/mfa/disable", {
        method: "POST",
        body: JSON.stringify({
          currentPassword: $("disable-mfa-password").value,
          code: $("disable-mfa-code").value,
          isRecoveryCode: $("disable-mfa-is-recovery").checked
        })
      });
      $("disable-mfa-password").value = "";
      $("disable-mfa-code").value = "";
      $("mfa-disable-form").classList.add("hidden");
      $("mfa-recovery-display").classList.add("hidden");
      showToast("Two-factor authentication disabled.");
      await loadAccountOverview();
    } catch (err) {
      $("disable-mfa-error").textContent = err.message;
      $("disable-mfa-error").classList.remove("hidden");
    }
  });

  // --- Family Invitations & Settings ---

  $("invite-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("invite-error").classList.add("hidden");
    try {
      const res = await apiFetch("/api/account/invitations", {
        method: "POST",
        body: JSON.stringify({
          email: $("invite-email").value,
          role: $("invite-role").value
        })
      });
      $("invite-email").value = "";
      if (res.devInviteToken) {
        const link = `${window.location.origin}${BASE_PATH || ""}/?invite=${encodeURIComponent(res.devInviteToken)}`;
        $("dev-invite-link").textContent = link;
        $("dev-invite-result").classList.remove("hidden");
      }
      showToast(`Invitation created for ${res.email}.`);
      await loadAccountOverview();
    } catch (err) {
      $("invite-error").textContent = err.message;
      $("invite-error").classList.remove("hidden");
    }
  });

  $("btn-copy-invite").addEventListener("click", () => {
    copyText($("dev-invite-link").textContent, "Invite link copied.");
  });

  $("family-settings-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    try {
      await apiFetch("/api/account/family", {
        method: "PUT",
        body: JSON.stringify({
          familyName: $("settings-family-name").value,
          almostDueThresholdDays: Number($("settings-threshold").value)
        })
      });
      showToast("Family settings saved.");
      await loadAccountOverview();
      await loadDashboard(true);
    } catch (err) {
      showToast(err.message);
    }
  });

  // --- Change Password, Export & Delete ---

  $("change-password-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("cp-error").classList.add("hidden");
    try {
      await apiFetch("/api/auth/change-password", {
        method: "POST",
        body: JSON.stringify({
          currentPassword: $("cp-current").value,
          newPassword: $("cp-new").value
        })
      });
      $("cp-current").value = "";
      $("cp-new").value = "";
      showToast("Password updated. Other sessions have been signed out.");
      await loadAccountOverview();
    } catch (err) {
      $("cp-error").textContent = err.message;
      $("cp-error").classList.remove("hidden");
    }
  });

  $("btn-export-data").addEventListener("click", () => {
    window.location.href = apiUrl("/api/account/export");
  });

  $("btn-toggle-delete-account").addEventListener("click", () => {
    $("delete-account-form").classList.toggle("hidden");
  });

  $("delete-account-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("delete-error").classList.add("hidden");
    const deleteAll = $("delete-entire-family").checked;
    const promptMsg = deleteAll
      ? "Permanently delete your ENTIRE family workspace, all logins, encrypted library cards, and history? This cannot be undone."
      : "Permanently delete your Book Look user account? This cannot be undone.";
    if (!confirm(promptMsg)) return;

    try {
      await apiFetch("/api/account/delete", {
        method: "POST",
        body: JSON.stringify({
          currentPassword: $("delete-password").value,
          deleteEntireFamily: deleteAll
        })
      });
      $("delete-password").value = "";
      showToast("Account deleted.");
      showAuthGate("register");
    } catch (err) {
      $("delete-error").textContent = err.message;
      $("delete-error").classList.remove("hidden");
    }
  });

  // --- Library Operations ---

  $("btn-sync-all").addEventListener("click", async () => {
    const btn = $("btn-sync-all");
    btn.disabled = true;
    try {
      const res = await apiFetch("/api/members/sync-all", { method: "POST" });
      await loadDashboard(true);
      if (!$("view-history").classList.contains("hidden")) await loadHistory();
      if (!$("view-catalog").classList.contains("hidden")) await loadCatalog();
      showToast(`Synced ${res.succeededCount}/${res.totalMembers} library cards.`);
    } catch (err) {
      showToast(err.message);
    } finally {
      btn.disabled = false;
    }
  });

  $("dashboard-library-filters").addEventListener("click", (e) => {
    const pill = e.target.closest(".pill");
    if (!pill) return;
    document.querySelectorAll("#dashboard-library-filters .pill").forEach((p) => p.classList.remove("active"));
    pill.classList.add("active");
    state.dashboardLibrary = pill.dataset.library || "";
    if (state.dashboard) {
      renderDashboard(state.dashboard);
    }
  });

  $("btn-renew-all-almost-due").addEventListener("click", async () => {
    const btn = $("btn-renew-all-almost-due");
    btn.disabled = true;
    try {
      const qs = state.dashboardLibrary ? `?library=${encodeURIComponent(state.dashboardLibrary)}` : "";
      const res = await apiFetch(`/api/checkouts/renew-almost-due${qs}`, { method: "POST" });
      await loadDashboard(true);
      showToast(`Renewed ${res.renewedCount} item(s); ${res.blockedOrSkippedCount} blocked/skipped.`);
    } catch (err) {
      showToast(err.message);
    } finally {
      btn.disabled = false;
    }
  });

  $("btn-add-card").addEventListener("click", () => openMemberModal());
  $("btn-empty-add-card").addEventListener("click", () => {
    switchTab("cards");
    openMemberModal();
  });

  $("close-member-modal").addEventListener("click", () => $("member-modal").classList.add("hidden"));
  $("cancel-member-modal").addEventListener("click", () => $("member-modal").classList.add("hidden"));

  $("member-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("member-form-error").classList.add("hidden");
    const id = $("member-id").value;

    try {
      if (id) {
        await apiFetch(`/api/members/${id}`, {
          method: "PUT",
          body: JSON.stringify({
            displayName: $("member-name").value,
            fullName: $("member-fullname").value || null,
            cardNumber: $("member-card").value || null,
            password: $("member-password").value || null,
            autoRenewAlmostDue: $("member-autorenew").checked,
            isActive: true
          })
        });
        showToast("Library card updated.");
      } else {
        const created = await apiFetch("/api/members", {
          method: "POST",
          body: JSON.stringify({
            displayName: $("member-name").value,
            fullName: $("member-fullname").value,
            librarySystem: $("member-library").value,
            cardNumber: $("member-card").value,
            password: $("member-password").value,
            autoRenewAlmostDue: $("member-autorenew").checked
          })
        });
        $("member-modal").classList.add("hidden");
        showToast("Card saved! Syncing checkouts...");
        try {
          await apiFetch(`/api/members/${created.memberId}/sync`, { method: "POST" });
          showToast(`Synced ${created.displayName}'s checkouts.`);
        } catch (syncErr) {
          showToast(`Card saved, but sync reported: ${syncErr.message}`);
        }
        await loadDashboard(true);
        return;
      }

      $("member-modal").classList.add("hidden");
      await loadDashboard(true);
    } catch (err) {
      $("member-form-error").textContent = err.message;
      $("member-form-error").classList.remove("hidden");
    }
  });

  $("close-feedback-modal").addEventListener("click", () => $("feedback-modal").classList.add("hidden"));
  $("cancel-feedback-modal").addEventListener("click", () => $("feedback-modal").classList.add("hidden"));

  document.querySelectorAll("#read-segmented .seg-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      const val = btn.dataset.value === "true" ? true : btn.dataset.value === "false" ? false : null;
      state.feedbackDraft.wasReadOrUsed = val;
      if (val !== true) {
        state.feedbackDraft.rating = null;
      }
      syncFeedbackControls();
    });
  });

  document.querySelectorAll("#stars-row .star-btn").forEach((btn) => {
    btn.addEventListener("click", () => {
      if (state.feedbackDraft.wasReadOrUsed !== true) return;
      state.feedbackDraft.rating = Number(btn.dataset.rating);
      syncFeedbackControls();
    });
  });

  $("feedback-form").addEventListener("submit", async (e) => {
    e.preventDefault();
    $("feedback-form-error").classList.add("hidden");
    const checkoutId = $("feedback-checkout-id").value;
    try {
      await apiFetch(`/api/checkouts/${checkoutId}/feedback`, {
        method: "PUT",
        body: JSON.stringify({
          wasReadOrUsed: state.feedbackDraft.wasReadOrUsed,
          rating: state.feedbackDraft.wasReadOrUsed === true ? state.feedbackDraft.rating : null,
          notes: $("feedback-notes").value || null
        })
      });
      $("feedback-modal").classList.add("hidden");
      showToast("Feedback saved.");
      await loadDashboard(true);
      if (!$("view-history").classList.contains("hidden")) {
        await loadHistory();
      }
    } catch (err) {
      $("feedback-form-error").textContent = err.message;
      $("feedback-form-error").classList.remove("hidden");
    }
  });

  // Delegated card & invite actions
  document.addEventListener("click", async (e) => {
    const btn = e.target.closest("[data-action]");
    if (!btn) return;

    const action = btn.dataset.action;
    const id = btn.dataset.id;

    if (action === "renew") {
      btn.disabled = true;
      try {
        const res = await apiFetch(`/api/checkouts/${id}/renew`, { method: "POST" });
        showToast(res.message || "Item renewed!");
        await loadDashboard(true);
        if (!$("view-history").classList.contains("hidden")) await loadHistory();
      } catch (err) {
        showToast(err.message);
        await loadDashboard(true);
      } finally {
        btn.disabled = false;
      }
    } else if (action === "feedback") {
      openFeedbackModal(id);
    } else if (action === "sync-member") {
      btn.disabled = true;
      try {
        const res = await apiFetch(`/api/members/${id}/sync`, { method: "POST" });
        showToast(`Synced ${res.memberName}: ${res.activeCheckoutCount} active item(s).`);
        await loadDashboard(true);
      } catch (err) {
        showToast(err.message);
        await loadDashboard(true);
      } finally {
        btn.disabled = false;
      }
    } else if (action === "edit-member") {
      const m = state.dashboard?.members.find((x) => x.id === id);
      if (m) openMemberModal(m);
    } else if (action === "delete-member") {
      if (!confirm("Remove this library card and its synced checkout history from Book Look?")) return;
      try {
        await apiFetch(`/api/members/${id}`, { method: "DELETE" });
        showToast("Library card removed.");
        await loadDashboard(true);
      } catch (err) {
        showToast(err.message);
      }
    } else if (action === "revoke-invite") {
      try {
        await apiFetch(`/api/account/invitations/${id}`, { method: "DELETE" });
        showToast("Invitation revoked.");
        await loadAccountOverview();
      } catch (err) {
        showToast(err.message);
      }
    }
  });

  // History filters & search
  $("history-filters").addEventListener("click", (e) => {
    const pill = e.target.closest(".pill");
    if (!pill) return;
    document.querySelectorAll("#history-filters .pill").forEach((p) => p.classList.remove("active"));
    pill.classList.add("active");

    state.historyFilter.status = pill.dataset.status || "all";
    state.historyFilter.wasReadOrUsed = pill.dataset.read ?? "";
    state.historyFilter.library = pill.dataset.library || "";
    loadHistory().catch((err) => showToast(err.message));
  });

  $("history-search").addEventListener("input", (e) => {
    state.historyFilter.search = e.target.value;
    clearTimeout(loadHistory._debounce);
    loadHistory._debounce = setTimeout(() => loadHistory().catch((err) => showToast(err.message)), 220);
  });

  // Catalog filters & search
  $("catalog-filters").addEventListener("click", (e) => {
    const pill = e.target.closest(".pill");
    if (!pill) return;
    document.querySelectorAll("#catalog-filters .pill").forEach((p) => p.classList.remove("active"));
    pill.classList.add("active");
    state.catalogFilter.library = pill.dataset.library || "";
    loadCatalog().catch((err) => showToast(err.message));
  });

  $("catalog-search").addEventListener("input", (e) => {
    state.catalogFilter.search = e.target.value;
    clearTimeout(loadCatalog._debounce);
    loadCatalog._debounce = setTimeout(() => loadCatalog().catch((err) => showToast(err.message)), 220);
  });
}

async function init() {
  wireEvents();

  if ("serviceWorker" in navigator) {
    navigator.serviceWorker.register(apiUrl("/sw.js")).catch(() => {});
  }

  const { hasInvite, resetToken, verifyToken } = applyUrlActionParams();

  if (verifyToken) {
    try {
      await apiFetch("/api/auth/verify-email", {
        method: "POST",
        body: JSON.stringify({ token: verifyToken })
      });
      showToast("Email address verified!");
    } catch (err) {
      showToast(err.message);
    } finally {
      window.history.replaceState({}, "", `${BASE_PATH || "/"}`);
    }
  }

  if (resetToken) {
    showAuthGate("reset");
    return;
  }

  try {
    const auth = await apiFetch("/api/auth/status");
    if (auth.isAuthenticated && auth.user) {
      showAppShell(auth.user);
      await loadDashboard();
      return;
    }

    if (auth.mfaPending) {
      showAuthGate("mfa");
      return;
    }

    showAuthGate(hasInvite ? "register" : "login");
  } catch (err) {
    showAuthGate(hasInvite ? "register" : "login");
    showToast(err.message);
  }
}

init();
