// "Am I ready to go live?": live Twitch, reward and OBS status, the test reveal, the help report and
// the update notice. Loaded after app.js and shares its page-level helpers.
const STREAM_CHECK_INTERVAL = 3000;
let streamCheck = null;
let streamCheckFailed = false;
let testRevealId = "";
let testRevealTimer = null;

function streamCheckTime(value) {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? "" : date.toLocaleTimeString([], { hour: "numeric", minute: "2-digit" });
}

// Turns the raw status into the three cards and one headline. Each problem carries exactly one fix.
function describeStreamCheck(check) {
  const { twitch, reward, overlay } = check;
  const since = streamCheckTime(twitch.since);
  const account = twitch.login ? `Signed in as @${twitch.login}` : "";
  const twitchCard = {
    listening: { tone: "good", title: "Twitch is listening", detail: twitch.chatReady ? account : `${account}. Chat commands are off until you sign in again.` },
    connecting: { tone: "wait", title: "Connecting to Twitch", detail: account },
    retrying: { tone: "bad", title: "Twitch is not connected", detail: `${twitch.detail || "The connection dropped."} Trying again on its own since ${since}.`, action: "help" },
    "sign-in": { tone: "bad", title: "Twitch needs you to sign in again", detail: `${twitch.detail || "Your Twitch sign-in ended."} Since ${since}.`, action: "signIn" },
    idle: { tone: "wait", title: "Twitch is waiting for a reward", detail: account },
    "signed-out": { tone: "todo", title: "Twitch is not signed in", detail: "Sign in with the account you stream on.", action: "signIn", next: "sign in with Twitch" }
  }[twitch.state] || { tone: "wait", title: "Checking Twitch", detail: "" };

  const price = reward.cost ? `, ${Number(reward.cost).toLocaleString()} points` : "";
  const rewardCard = {
    ready: { tone: "good", title: "Reward is set up", detail: `${reward.title}${price}` },
    waiting: { tone: "wait", title: "Reward is waiting for Twitch", detail: reward.title },
    problem: { tone: "bad", title: "Reward has a problem", detail: reward.detail, action: "reward" },
    off: { tone: "todo", title: "Rewards are off for this game", detail: "Viewers can't redeem until you turn them on.", action: "turnOn", next: "turn on rewards for this game" }
  }[reward.state] || { tone: "wait", title: "Checking the reward", detail: "" };

  const lastSeen = overlay.lastSeenSeconds == null ? ""
    : overlay.lastSeenSeconds < 10 ? " Last seen just now."
    : overlay.lastSeenSeconds < 60 ? ` Last seen ${overlay.lastSeenSeconds} seconds ago.`
      : ` Last seen ${Math.round(overlay.lastSeenSeconds / 60).toLocaleString()} minutes ago.`;
  const overlayCard = {
    obs: { tone: "good", title: "OBS has the overlay open", detail: `${lastSeen.trim()}` },
    browser: { tone: "todo", title: "The overlay is open in a browser, not OBS", detail: "Add it to OBS as a Browser Source.", action: "obs", next: "add the overlay to OBS" },
    disabled: { tone: "bad", title: "The overlay is turned off", detail: "Reveals won't show until you turn it on.", action: "overlay" },
    missing: { tone: "todo", title: "OBS hasn't opened the overlay", detail: `Open OBS. If the overlay is already there, refresh its Browser Source once.${lastSeen}`, action: "obs", next: "open the overlay in OBS" }
  }[overlay.state] || { tone: "wait", title: "Checking OBS", detail: "" };

  const cards = [twitchCard, rewardCard, overlayCard];
  const bad = cards.find(card => card.tone === "bad");
  const todo = cards.find(card => card.tone === "todo");
  const waiting = cards.find(card => card.tone === "wait");
  const headline = check.ready ? { tone: "good", title: "Ready to go live", detail: "Keep CircuitOS open while you stream." }
    : bad ? { tone: "bad", title: bad.title, detail: bad.detail, action: bad.action }
      : todo ? { tone: "todo", title: "Not ready to go live yet", detail: `Next: ${todo.next}.` }
        : { tone: "wait", title: "Almost ready", detail: waiting ? `${waiting.title}…` : "" };
  return { headline, cards };
}

function streamCheckActions() {
  return {
    signIn: ["Sign in with Twitch", async button => { button.textContent = "Waiting for Twitch…"; await signInFromStreamCheck(); }],
    turnOn: ["Turn on rewards", async () => {
      const profile = (profilesData.profiles || []).find(item => item.id === streamCheck.profileId);
      if (profile) await toggleProfileLive(profile.id, profile.name, true);
    }],
    reward: ["Open Twitch settings", () => { closeSetup(); switchView("twitch"); }],
    obs: ["Show me how", () => openSetup(3)],
    overlay: ["Open Overlay Editor", () => { closeSetup(); switchView("overlay"); }],
    help: ["Copy help report", copyHelpReport]
  };
}

async function signInFromStreamCheck() {
  await loginTwitch();
}

function streamCheckButton(action, primary = false) {
  const entry = streamCheckActions()[action];
  if (!entry) return null;
  const button = element("button", `button small ${primary ? "primary" : "secondary"}`, entry[0]);
  button.type = "button";
  button.addEventListener("click", async () => {
    button.disabled = true;
    try { await entry[1](button); } finally { await refreshStreamCheck(true); }
  });
  return button;
}

let renderedStreamCheck = "";
function renderStreamCheck(force = false) {
  const headline = document.getElementById("streamCheckHeadline");
  const list = document.getElementById("streamCheckCards");
  if (!headline || !list) return;
  if (streamCheckFailed || !streamCheck) {
    const text = streamCheckFailed ? "CircuitOS isn't answering" : "Checking your stream…";
    headline.dataset.tone = streamCheckFailed ? "bad" : "wait";
    headline.querySelector("h2").textContent = text;
    headline.querySelector("p").textContent = streamCheckFailed ? "Close CircuitOS and open it again." : "";
    document.querySelectorAll(".stream-check-cards").forEach(node => node.replaceChildren());
    renderedStreamCheck = "";
    if (setupIsOpen()) updateSetupButtons();
    return;
  }
  const view = describeStreamCheck(streamCheck);
  // Rebuild only on change, so a button isn't replaced under the pointer every few seconds.
  const signature = JSON.stringify(view);
  if (!force && signature === renderedStreamCheck) return;
  renderedStreamCheck = signature;
  headline.dataset.tone = view.headline.tone;
  headline.querySelector("h2").textContent = view.headline.title;
  headline.querySelector("p").textContent = view.headline.detail || "";
  // While something is broken, its fix is the button that should stand out.
  const testButton = document.getElementById("testRevealButton");
  testButton.classList.toggle("primary", view.headline.tone !== "bad");
  testButton.classList.toggle("secondary", view.headline.tone === "bad");
  renderStreamCards(list, view.cards);
  document.querySelectorAll("[data-setup-checks]").forEach(node => renderStreamCards(node, setupChecksForStep(view.cards, Number(node.dataset.setupChecks))));
  if (setupIsOpen()) updateSetupButtons();
}

function renderStreamCards(list, cards) {
  list.replaceChildren(...cards.map(card => {
    const item = element("li", "stream-check-card");
    item.dataset.tone = card.tone;
    const word = { good: "Working", bad: "Needs fixing", todo: "To do", wait: "Waiting" }[card.tone];
    item.append(element("span", "stream-check-state", word), element("strong", "", card.title), element("p", "", card.detail || ""));
    const button = card.action ? streamCheckButton(card.action, card.tone === "bad" || (card.tone === "todo" && list.dataset.setupChecks)) : null;
    if (button) item.append(button);
    return item;
  }));
}

async function refreshStreamCheck(force = false) {
  try {
    const response = await fetch("/api/stream-check", { cache: "no-store" });
    const result = await response.json();
    if (!response.ok || !result.ok) throw new Error("Stream check failed.");
    const twitchChanged = streamCheck?.twitch.state !== result.twitch.state;
    streamCheck = result;
    streamCheckFailed = false;
    if (twitchChanged) renderTwitchSettings();
  } catch {
    streamCheckFailed = true;
  }
  renderStreamCheck(force);
  confirmTestReveal();
  if (document.getElementById("overviewView").classList.contains("active")) await refreshLatestReveals();
}

function revealAge(value, now = Date.now()) {
  const minutes = Math.floor((now - new Date(value).getTime()) / 60000);
  if (!Number.isFinite(minutes)) return "";
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${minutes} min ago`;
  if (minutes < 1440) return `${Math.floor(minutes / 60)} hr ago`;
  const days = Math.floor(minutes / 1440);
  return `${days} day${days === 1 ? "" : "s"} ago`;
}

function revealOutcome(reveal) {
  if (reveal.newlyCompleted) return { text: "Collection complete", tone: "good" };
  if (reveal.rareLabel) return { text: reveal.rareLabel, tone: "rare" };
  if (reveal.isDuplicate) return { text: `Duplicate x${Math.max(2, Number(reveal.quantity) || 2)}`, tone: "" };
  return { text: "New", tone: "good" };
}

let renderedReveals = "";
async function refreshLatestReveals() {
  let reveals;
  try {
    const response = await fetch("/api/overlay/recent", { cache: "no-store" });
    if (!response.ok) return;
    reveals = (await response.json()).reveals || [];
  } catch { return; }
  const rows = reveals.slice(0, 5).map(reveal => ({ ...reveal, age: revealAge(reveal.updatedAtUtc), outcome: revealOutcome(reveal) }));
  const signature = JSON.stringify(rows);
  if (signature === renderedReveals) return;
  renderedReveals = signature;
  const list = document.getElementById("homeReveals");
  if (!rows.length) {
    list.replaceChildren(element("li", "home-reveals-empty", "Nothing yet. Each reveal shows up here when a viewer redeems your reward."));
    return;
  }
  list.replaceChildren(...rows.map(reveal => {
    const row = element("li", "home-reveal");
    const outcome = element("span", "home-reveal-outcome", reveal.outcome.text);
    outcome.dataset.tone = reveal.outcome.tone;
    const item = [...(Array.isArray(reveal.variantLabels) ? reveal.variantLabels : []), reveal.partName].filter(Boolean).join(" ");
    row.append(element("strong", "", reveal.viewerName || "Viewer"), element("span", "", item), outcome, element("small", "", reveal.age));
    return row;
  }));
}

function setTestRevealStatus(text) {
  document.querySelectorAll("[data-test-reveal-status]").forEach(node => { node.textContent = text; });
}

async function sendTestReveal() {
  const buttons = document.querySelectorAll("[data-test-reveal]");
  buttons.forEach(button => { button.disabled = true; });
  window.clearTimeout(testRevealTimer);
  setTestRevealStatus("Sending…");
  try {
    const response = await fetch("/api/overlay/test", { method: "POST" });
    const result = await response.json();
    if (!response.ok || !result.ok) throw new Error((result.errors || ["The test reveal failed."]).join(" "));
    testRevealId = result.revealId;
    setTestRevealStatus("Sent. Watch your OBS scene.");
    testRevealTimer = window.setTimeout(() => {
      if (!testRevealId) return;
      testRevealId = "";
      setTestRevealStatus("OBS didn't show it. Check that the overlay's Browser Source is in your scene, then refresh it.");
    }, 15000);
    for (const wait of [900, 900, 1200]) {
      await new Promise(resolve => setTimeout(resolve, wait));
      if (!testRevealId) break;
      await refreshStreamCheck();
    }
  } catch (error) {
    testRevealId = "";
    setTestRevealStatus(error.message);
  } finally {
    buttons.forEach(button => { button.disabled = false; });
  }
}

function confirmTestReveal() {
  if (!testRevealId || streamCheck?.overlay.shownRevealId !== testRevealId) return;
  testRevealId = "";
  window.clearTimeout(testRevealTimer);
  setTestRevealStatus("OBS showed the test reveal.");
}

// Plain text for a support message. The log is cleaned of names and ids before it is written.
async function copyHelpReport() {
  let lines = [];
  try { lines = (await (await fetch("/api/log", { cache: "no-store" })).json()).lines || []; } catch { }
  const check = streamCheck;
  const report = [
    "CircuitOS help report",
    `Version ${runtimeInfo.version}, ${lastSession.mode} data`,
    `Created ${new Date().toISOString()}`,
    check ? `Twitch: ${check.twitch.state}. ${check.twitch.detail}`.trim() : "Stream check: no answer",
    check ? `Chat commands: ${check.twitch.chatReady ? "on" : "off"}` : "",
    check ? `Reward: ${check.reward.state}. ${check.reward.detail}`.trim() : "",
    check ? `OBS overlay: ${check.overlay.state}, last seen ${check.overlay.lastSeenSeconds ?? "never"}${check.overlay.lastSeenSeconds == null ? "" : " seconds ago"}` : "",
    `Collections: ${collections.length}, viewers: ${Number(analytics.summary?.viewerCount || 0)}, catalog errors: ${validateModel().length}`,
    "",
    "Recent log",
    ...(lines.length ? lines : ["(empty)"])
  ].filter((line, index) => line || index > 6).join("\n");
  try {
    await navigator.clipboard.writeText(report);
    showNotice("Help report copied. It has no viewer names or passwords.", "success");
  } catch {
    showNotice("The report couldn't be copied. Use Download Diagnostics instead.", "error");
  }
}

// Quiet by design: a small button appears only when an update is really available.
async function checkForUpdateQuietly() {
  const button = document.getElementById("updateReadyButton");
  try {
    const result = await (await fetch("/api/updates/check", { method: "POST" })).json();
    button.hidden = !result.available;
    if (result.available) button.textContent = `Update ready: ${result.latestVersion}`;
  } catch { button.hidden = true; }
}

function initializeStreamCheck() {
  document.querySelectorAll("[data-test-reveal]").forEach(button => button.addEventListener("click", sendTestReveal));
  document.getElementById("copyHelpReportButton").addEventListener("click", copyHelpReport);
  document.getElementById("updateReadyButton").addEventListener("click", () => { switchView("settings"); checkForUpdates(); });
  renderStreamCheck();
  refreshStreamCheck();
  window.setInterval(() => { if (document.visibilityState === "visible") refreshStreamCheck(); }, STREAM_CHECK_INTERVAL);
  window.setTimeout(checkForUpdateQuietly, 4000);
  window.setInterval(checkForUpdateQuietly, 6 * 60 * 60 * 1000);
}

initializeStreamCheck();
