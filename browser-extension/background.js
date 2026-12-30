const BRIDGE_URL = "http://127.0.0.1:47621";
const KEEPALIVE_ALARM = "media-island-keepalive";

let polling = false;
let lastHandledId = 0;

function detectBrowserName() {
  const ua = (navigator.userAgent || "").toLowerCase();
  if (ua.includes("edg/")) return "msedge";
  if (ua.includes("opr/") || ua.includes("opera")) return "opera";
  if (ua.includes("vivaldi")) return "vivaldi";
  if (ua.includes("firefox")) return "firefox";
  return "chrome";
}

function ensureKeepAliveAlarm() {
  chrome.alarms.create(KEEPALIVE_ALARM, { periodInMinutes: 0.5 });
}

chrome.runtime.onInstalled.addListener(() => {
  ensureKeepAliveAlarm();
  startPollLoop();
  syncSpotifyStateFromTab();
});

chrome.runtime.onStartup.addListener(() => {
  ensureKeepAliveAlarm();
  startPollLoop();
  syncSpotifyStateFromTab();
});

chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === KEEPALIVE_ALARM) {
    startPollLoop();
    syncSpotifyStateFromTab();
  }
});

// Receive live now-playing updates pushed by content.js inside Spotify Web
chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  if (msg?.type === "SPOTIFY_STATE_UPDATE" && msg.state) {
    postState({
      hasTab: true,
      browser: detectBrowserName(),
      ...msg.state
    });
    sendResponse({ ok: true });
    return true;
  }
});

// If user closes the last Spotify Web tab, notify Media Island immediately
chrome.tabs.onRemoved.addListener(async () => {
  const tab = await findSpotifyTab();
  if (!tab) {
    await postState({ hasTab: false });
  }
});

ensureKeepAliveAlarm();
startPollLoop();
syncSpotifyStateFromTab();

async function startPollLoop() {
  if (polling) return;
  polling = true;

  try {
    while (true) {
      try {
        const res = await fetch(`${BRIDGE_URL}/next`, { cache: "no-store" });
        if (res.status === 200) {
          const cmd = await res.json();
          if (cmd && cmd.id && cmd.id !== lastHandledId) {
            lastHandledId = cmd.id;
            await handleCommand(cmd);
          }
        } else if (res.status !== 204) {
          await sleep(1500);
        } else {
          // On long-poll cycle, also refresh Spotify state so widget never loses track
          syncSpotifyStateFromTab();
        }
      } catch {
        await sleep(2500);
      }
    }
  } finally {
    polling = false;
  }
}

async function handleCommand(cmd) {
  if (cmd.type === "search" && cmd.query) {
    const { items, debug } = await searchTracksInSpotifyTab(cmd.query);
    await postResults(cmd.id, items, debug);
    return;
  }

  if (cmd.type === "play") {
    await playTrackInSpotifyTab(cmd);
    setTimeout(syncSpotifyStateFromTab, 600);
    return;
  }

  if (
    cmd.type === "playpause" ||
    cmd.type === "next" ||
    cmd.type === "prev" ||
    cmd.type === "seek" ||
    cmd.type === "shuffle" ||
    cmd.type === "repeat" ||
    cmd.type === "volume" ||
    cmd.type === "mute"
  ) {
    const tab = await findSpotifyTab();
    if (!tab?.id) {
      await postControlLog({ action: cmd.type, ok: false, reason: "no_spotify_tab" });
      return;
    }
    const resp = await ensureContentScriptAndSend(tab.id, {
      type: "PLAYER_CONTROL",
      action: cmd.type,
      seekRatio: cmd.seekRatio || 0,
      volumeLevel: typeof cmd.volumeLevel === "number" ? cmd.volumeLevel : 0
    });
    await postControlLog({ action: cmd.type, ok: Boolean(resp?.ok), debug: resp?.debug || "no_resp" });
    setTimeout(syncSpotifyStateFromTab, cmd.type === "volume" || cmd.type === "mute" ? 120 : 350);
  }
}

async function syncSpotifyStateFromTab() {
  const tab = await findSpotifyTab();
  if (!tab?.id) {
    await postState({ hasTab: false });
    return;
  }

  const res = await ensureContentScriptAndSend(tab.id, { type: "GET_PLAYER_STATE" });
  if (res?.ok && res.state) {
    await postState({
      hasTab: true,
      browser: detectBrowserName(),
      ...res.state
    });
  }
}

async function findSpotifyTab() {
  let tabs = await chrome.tabs.query({ url: "*://open.spotify.com/*" });
  if (tabs.length === 0) {
    const allTabs = await chrome.tabs.query({});
    tabs = allTabs.filter((t) => typeof t.url === "string" && t.url.includes("open.spotify.com"));
  }
  if (tabs.length === 0) return null;
  return tabs.find((t) => t.audible) || tabs[0];
}

async function ensureContentScriptAndSend(tabId, message) {
  const firstTry = await trySendToTab(tabId, message);
  if (firstTry !== null) return firstTry;

  try {
    await chrome.scripting.executeScript({
      target: { tabId },
      files: ["content.js"]
    });
    await sleep(300);
    return await trySendToTab(tabId, message);
  } catch (err) {
    return { ok: false, items: [], debug: "inject_err:" + String(err) };
  }
}

async function searchTracksInSpotifyTab(query) {
  const tab = await findSpotifyTab();
  if (!tab?.id) {
    return { items: [], debug: "no_spotify_tab_found" };
  }

  const response = await ensureContentScriptAndSend(tab.id, {
    type: "SEARCH_LIST",
    query
  });

  if (response && Array.isArray(response.items)) {
    return { items: response.items, debug: response.debug || `tab=${tab.id} ok` };
  }
  return { items: [], debug: `no_response tab=${tab.id} url=${tab.url || ""}` };
}

async function playTrackInSpotifyTab(cmd) {
  const tab = await findSpotifyTab();
  if (!tab?.id) return;

  await ensureContentScriptAndSend(tab.id, {
    type: "PLAY_TRACK",
    trackHref: cmd.trackHref || "",
    index: typeof cmd.index === "number" ? cmd.index : 0,
    title: cmd.title || ""
  });
}

async function postResults(id, items, debug) {
  try {
    await fetch(`${BRIDGE_URL}/results`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ id, items, debug })
    });
  } catch {}
}

async function postState(statePayload) {
  try {
    await fetch(`${BRIDGE_URL}/state`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(statePayload)
    });
  } catch {}
}

async function postControlLog(payload) {
  try {
    await fetch(`${BRIDGE_URL}/control-log`, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
  } catch {}
}

async function trySendToTab(tabId, message) {
  try {
    return await chrome.tabs.sendMessage(tabId, message);
  } catch {
    return null;
  }
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}
