// Guided setup: pick a game, connect Twitch, add the overlay to OBS, send a test reveal. The game is created
// when step 1 is left, so closing the app part-way loses nothing; Home shows what is still missing.
// Loaded before app.js, whose helpers it uses once the page is running.
const SETUP_OWN = "own";
const SETUP_ORIGINAL = "circuit";
const SETUP_PREVIEW_WIDTH = 1500;
const SETUP_PREVIEW_HEIGHT = 206;

// Words and colors for the ready-made games, by the pack's collection key.
const setupLooks = {
  cloudberry_cafe: {
    about: "Cozy cafe: warm drinks, pastries and celebration treats.",
    colors: { backgroundColor: "#2a1a16", panelColor: "#3a231b", accentColor: "#ffb86b", textColor: "#fff6ec", mutedColor: "#d8b9a3", labelColor: "#ffb86b", barColor: "#ffb86b" }
  },
  wayfarers_cache: {
    about: "Fantasy loot: lanterns, curios and legendary treasures.",
    colors: { backgroundColor: "#1a1430", panelColor: "#2a2048", accentColor: "#c9a6ff", textColor: "#f7f2ff", mutedColor: "#b9abd6", labelColor: "#c9a6ff", barColor: "#c9a6ff" }
  },
  quiet_orbit: {
    about: "Space discoveries: survey finds, artifacts and distant wonders.",
    colors: { backgroundColor: "#071c2e", panelColor: "#0d2f4a", accentColor: "#7fd0ff", textColor: "#f1f9ff", mutedColor: "#9dbdd4", labelColor: "#7fd0ff", barColor: "#7fd0ff" }
  }
};

const setupFields = {
  gameName: "wizardGameName",
  redemptionName: "wizardRedemptionName",
  itemSingular: "wizardItemSingular",
  itemPlural: "wizardItemPlural",
  collectionSingular: "wizardCollectionSingular",
  collectionPlural: "wizardCollectionPlural",
  currencyName: "wizardCurrencyName"
};

let setupStep = 1;
let setupChoice = "";
let setupGames = null;
let setupStarted = false;

function setupIsOpen() {
  return !document.getElementById("firstRunWizard").hidden;
}

function setSetupMessage(message = "", type = "error") {
  const box = document.getElementById("wizardError");
  box.hidden = !message;
  box.className = `notice ${type}`;
  box.textContent = message;
}

function ownListProfile() {
  return {
    ...clone(defaultSystemProfile),
    gameName: "My Collection Game",
    adminName: "Control panel",
    redemptionName: "Collect an Item",
    itemSingular: "item",
    itemPlural: "items",
    commands: { ...defaultSystemProfile.commands, inventory: "inventory", duplicates: "duplicates", balance: "balance" }
  };
}

// "Scan complete" belongs to the electronics game; every other game gets neutral wording.
function plainRedeemMessage() {
  return "@{viewer} found {item} [{collection}]. Progress: {owned}/{total}.{duplicateText}";
}

function setupGameFromPack(pack) {
  const [key, collection] = Object.entries(pack.collections || {})[0] || [];
  if (!collection?.parts?.length || !pack.profile?.gameName) return null;
  const look = setupLooks[key];
  const profile = {
    ...clone(defaultSystemProfile),
    ...clone(pack.profile),
    adminName: "Control panel",
    commands: { ...defaultSystemProfile.commands, ...pack.profile.commands },
    messages: { ...defaultSystemProfile.messages, redeemSuccess: plainRedeemMessage(), ...pack.profile.messages }
  };
  if (look) profile.accent = look.colors.accentColor;
  return {
    id: key, name: pack.profile.gameName, about: look?.about || `${collection.parts.length} ${profile.itemPlural}`,
    colors: look?.colors || null, labels: pack.overlayLabels || {}, profile, sample: collection,
    configuration: { components: { collections: clone(pack.collections) }, boost: { enabled: false, displayName: "Featured Boost", collectionMultipliers: {} } }
  };
}

function setupOriginalGame() {
  const collections = Object.values(firstRunStarterConfiguration?.components?.collections || {});
  const sample = collections.find(collection => collection.parts?.length);
  if (!sample) return null;
  return {
    id: SETUP_ORIGINAL, name: defaultSystemProfile.gameName, about: "The original electronics game: resistors, relays and rare chips.",
    colors: null, labels: {}, profile: clone(defaultSystemProfile), sample, configuration: clone(firstRunStarterConfiguration)
  };
}

async function loadSetupGames() {
  let packs = [];
  try {
    const response = await fetch("/api/starter-games", { cache: "no-store" });
    if (response.ok) packs = (await response.json()).games || [];
  } catch { /* The original game and "my own list" still work. */ }
  setupGames = [...packs.map(setupGameFromPack), setupOriginalGame()].filter(Boolean);
  renderSetupGames();
  chooseSetupGame(setupGames[0]?.id || SETUP_OWN);
}

function renderSetupGames() {
  document.getElementById("setupGames").replaceChildren(...setupGames.map(game => {
    const button = element("button", "setup-game");
    button.type = "button";
    button.dataset.game = game.id;
    if (game.colors) {
      button.style.setProperty("--game-back", game.colors.backgroundColor);
      button.style.setProperty("--game-ink", game.colors.textColor);
      button.style.setProperty("--game-accent", game.colors.accentColor);
    }
    const items = element("span", "setup-game-items");
    items.append(...game.sample.parts.slice(0, 3).map(part => element("span", "", part.name)));
    button.append(element("strong", "", game.name), element("span", "", game.about), items);
    button.addEventListener("click", () => chooseSetupGame(game.id));
    return button;
  }));
}

function chooseSetupGame(id) {
  setupChoice = id;
  const own = id === SETUP_OWN;
  document.querySelectorAll("#setupGames .setup-game").forEach(button => button.setAttribute("aria-pressed", String(button.dataset.game === id)));
  document.getElementById("setupReady").hidden = own;
  document.getElementById("setupOwn").hidden = !own;
  setSetupMessage();
  updateSetupButtons();
  if (!own) renderSetupPreview();
}

// The preview is the real overlay page showing one item from the chosen game.
function renderSetupPreview() {
  const game = setupGames?.find(item => item.id === setupChoice);
  const frame = document.getElementById("setupPreviewFrame");
  if (!game || !frame) return;
  const sample = {
    viewerName: "mossy_fern", partName: game.sample.parts[0].name, collectionName: game.sample.displayName,
    ownedCount: 1, totalCount: game.sample.parts.length, variantLabels: [], tierLabel: ""
  };
  const base = overlayConfig || {};
  frame.contentWindow?.postMessage({
    type: "overlayPreviewConfig",
    config: {
      ...base, enabled: true,
      layout: { ...base.layout, width: SETUP_PREVIEW_WIDTH - 20, offsetX: 0, offsetY: 12 },
      appearance: { ...base.appearance, ...game.colors },
      labels: { ...base.labels, ...game.labels }
    },
    sample
  }, location.origin);
  const wrap = frame.parentElement;
  const scale = wrap.clientWidth / SETUP_PREVIEW_WIDTH;
  frame.style.transform = `scale(${scale})`;
  wrap.style.height = `${Math.round(SETUP_PREVIEW_HEIGHT * scale)}px`;
  const words = { viewer: sample.viewerName, item: sample.partName, collection: sample.collectionName, owned: 1, total: sample.totalCount, duplicateText: "" };
  document.getElementById("setupPreviewChat").textContent = `In chat: ${game.profile.messages.redeemSuccess.replace(/\{(\w+)\}/g, (match, key) => words[key] ?? match)}`;
}

function setupItemNames() {
  return document.getElementById("wizardItems").value.split(/\r?\n/).map(value => value.trim()).filter(Boolean);
}

function validateOwnGame() {
  for (const id of [...Object.values(setupFields), "wizardCollectionName"]) {
    const input = document.getElementById(id);
    if (input.value.trim()) continue;
    const details = input.closest("details");
    if (details) details.open = true;
    input.focus();
    return `Enter ${input.closest("label")?.querySelector("span")?.textContent || "the missing name"} before continuing.`;
  }
  return setupItemNames().length ? "" : "Enter at least one item.";
}

function buildOwnGame() {
  const profile = ownListProfile();
  for (const [field, id] of Object.entries(setupFields)) profile[field] = document.getElementById(id).value.trim();
  const accent = document.getElementById("wizardAccent").value;
  profile.accent = accent;
  profile.messages.redeemSuccess = plainRedeemMessage();
  const displayName = document.getElementById("wizardCollectionName").value.trim();
  const collectionKey = wizardSlug(displayName, "starter_collection");
  const usedIds = new Set();
  const parts = setupItemNames().map((name, index) => {
    const base = `${collectionKey}_${wizardSlug(name, `item_${index + 1}`)}`;
    let id = base;
    for (let suffix = 2; usedIds.has(id); suffix++) id = `${base}_${suffix}`;
    usedIds.add(id);
    return { id, name };
  });
  return {
    profile, colors: { accentColor: accent, labelColor: accent, barColor: accent },
    configuration: {
      components: { collections: { [collectionKey]: { displayName, type: "permanent", weight: 100, salvageValue: 1, parts } } },
      boost: { enabled: false, displayName: "Featured Boost", collectionMultipliers: {} }
    }
  };
}

async function createSetupGame() {
  const own = setupChoice === SETUP_OWN;
  const problem = own ? validateOwnGame() : "";
  if (problem) { setSetupMessage(problem); return; }
  const button = document.getElementById("wizardNextButton");
  button.disabled = true;
  button.textContent = "Creating…";
  setSetupMessage();
  try {
    const game = own ? buildOwnGame() : setupGames.find(item => item.id === setupChoice);
    const response = await fetch("/api/first-run", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ profile: { ...game.profile, theme: DEFAULT_THEME }, configuration: game.configuration, overlayColors: game.colors })
    });
    const result = await response.json();
    if (!response.ok) throw new Error((result.errors || ["The game could not be created."]).join(" "));
    setSetupStep(2);
    await loadConfiguration(true);
    await refreshStreamCheck(true);
  } catch (error) {
    setSetupMessage(error.message);
  } finally {
    button.disabled = false;
    updateSetupButtons();
  }
}

function setSetupStep(step) {
  setupStep = Math.max(1, Math.min(4, step));
  document.querySelectorAll("[data-wizard-step]").forEach(section => {
    section.hidden = Number(section.dataset.wizardStep) !== setupStep;
  });
  document.querySelectorAll("[data-wizard-progress]").forEach(progress => {
    const value = Number(progress.dataset.wizardProgress);
    progress.classList.toggle("active", value === setupStep);
    if (value === setupStep) progress.setAttribute("aria-current", "step"); else progress.removeAttribute("aria-current");
  });
  setSetupMessage();
  if (setupStep === 3) document.getElementById("setupObsPath").textContent = overlayFilePath || "(loading…)";
  updateSetupButtons();
  if (setupStep > 1) renderStreamCheck(true);
}

// Which of the three live checks a step is about: Twitch and the reward, OBS, or all of them.
function setupChecksForStep(cards, step) {
  if (step === 2) return cards.slice(0, 2);
  // The step itself is the "show me how" for OBS.
  if (step === 3) return cards.slice(2).map(card => card.action === "obs" ? { ...card, action: "" } : card);
  return step === 4 ? cards : [];
}

function setupStepDone(step) {
  if (step === 1) return setupStep > 1;
  const checks = streamCheck ? setupChecksForStep(describeStreamCheck(streamCheck).cards, step) : [];
  return step < 4 && checks.length > 0 && checks.every(card => card.tone === "good");
}

function updateSetupButtons() {
  const next = document.getElementById("wizardNextButton");
  const back = document.getElementById("wizardBackButton");
  document.getElementById("setupCloseButton").hidden = setupStep === 1;
  // A tick means the live check passed, not that the step was visited.
  document.querySelectorAll("[data-wizard-progress]").forEach(progress =>
    progress.classList.toggle("complete", setupStepDone(Number(progress.dataset.wizardProgress))));
  const done = setupStep === 1 || setupStep === 4 || setupStepDone(setupStep);
  next.classList.toggle("primary", done);
  next.classList.toggle("secondary", !done);
  if (setupStep === 1) {
    const own = setupChoice === SETUP_OWN;
    back.hidden = own && !setupGames?.length;
    back.textContent = own ? "Pick a ready-made game" : "Start with my own list";
    const game = setupGames?.find(item => item.id === setupChoice);
    next.textContent = own ? "Create my game" : game ? `Use ${game.name}` : "Loading games…";
    next.disabled = !own && !game;
    return;
  }
  // The game exists from step 2 on, so there is no way back to picking one.
  back.hidden = setupStep === 2;
  back.textContent = "Back";
  next.disabled = false;
  next.textContent = setupStep === 4 ? "Finish setup" : done ? "Next" : "Do this later";
}

function openSetup(step = 2) {
  const overlay = document.getElementById("firstRunWizard");
  overlay.hidden = false;
  const appShell = document.querySelector(".app-shell");
  appShell.inert = true;
  appShell.setAttribute("aria-hidden", "true");
  setSetupStep(step);
  overlay.querySelector(".wizard-shell").focus();
}

// Called on first launch, when no game has been set up yet.
function initializeFirstRunWizard() {
  if (setupStarted) return;
  setupStarted = true;
  openSetup(1);
  loadSetupGames();
}

function closeSetup() {
  document.getElementById("firstRunWizard").hidden = true;
  const appShell = document.querySelector(".app-shell");
  appShell.inert = false;
  appShell.removeAttribute("aria-hidden");
}

function finishSetup() {
  closeSetup();
  switchView("overview");
}

function initializeSetup() {
  document.getElementById("wizardNextButton").addEventListener("click", () => {
    if (setupStep === 1) createSetupGame();
    else if (setupStep === 4) finishSetup();
    else setSetupStep(setupStep + 1);
  });
  document.getElementById("wizardBackButton").addEventListener("click", () => {
    if (setupStep > 1) setSetupStep(setupStep - 1);
    else chooseSetupGame(setupChoice === SETUP_OWN ? setupGames[0].id : SETUP_OWN);
  });
  document.getElementById("setupCloseButton").addEventListener("click", finishSetup);
  document.getElementById("openSetupButton").addEventListener("click", () => openSetup(2));
  document.getElementById("setupPreviewFrame").addEventListener("load", () => window.setTimeout(renderSetupPreview, 150));
  window.addEventListener("resize", () => { if (setupIsOpen() && setupStep === 1 && setupChoice !== SETUP_OWN) renderSetupPreview(); });
  document.getElementById("copySetupPathButton").addEventListener("click", async () => {
    try { await navigator.clipboard.writeText(overlayFilePath); setSetupMessage("Path copied. Paste it into the Browser Source in OBS.", "success"); }
    catch { setSetupMessage("The path couldn't be copied. Select it and press Ctrl+C."); }
  });
}

initializeSetup();
