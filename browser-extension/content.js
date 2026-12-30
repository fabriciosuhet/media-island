(() => {
  if (window.__mediaIslandSpotifyBridgeLoaded) return;
  window.__mediaIslandSpotifyBridgeLoaded = true;

  let activeSearchToken = 0;
  let lastStateJson = "";
  let lastPushTime = 0;

  // Keep track of search-result tracks so Next / Prev & Autoplay ALWAYS work even after playing a single search result
  let lastSearchResults = [];
  let lastSearchPlayedIndex = -1;
  let lastObservedPlaying = false;
  let lastObservedPosSec = 0;
  let lastObservedDurSec = 0;
  let autoAdvanceCooldownUntil = 0;

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    if (!msg || !msg.type) return;

    if (msg.type === "GET_PLAYER_STATE") {
      sendResponse({ ok: true, state: readPlayerState() });
      return true;
    }

    if (msg.type === "PLAYER_CONTROL") {
      executePlayerControl(msg.action, msg.seekRatio, msg.volumeLevel)
        .then((res) => {
          setTimeout(() => pushStateIfChanged(true), msg.action === "volume" || msg.action === "mute" ? 90 : 220);
          sendResponse(res);
        })
        .catch((err) => sendResponse({ ok: false, debug: "err:" + String(err) }));
      return true;
    }

    if (msg.type === "SEARCH_LIST" && msg.query) {
      const token = ++activeSearchToken;
      searchTrackList(msg.query, token)
        .then((result) => sendResponse({ ok: true, items: result.items, debug: result.debug }))
        .catch((err) => sendResponse({ ok: false, items: [], debug: "exception:" + String(err) }));
      return true;
    }

    if (msg.type === "PLAY_TRACK") {
      const ok = playMatchingTrack(msg.trackHref, msg.index, msg.title);
      setTimeout(() => pushStateIfChanged(true), 450);
      sendResponse({ ok });
      return true;
    }
  });

  const footerObserver = new MutationObserver(() => {
    pushStateIfChanged(false);
  });

  function startStateTracking() {
    const target = document.querySelector('[data-testid="now-playing-bar"], footer') || document.body;
    if (target) {
      footerObserver.observe(target, {
        childList: true,
        subtree: true,
        attributes: true,
        attributeFilter: ["aria-label", "aria-checked", "src", "value", "style", "aria-valuenow"]
      });
    }
    const onVolumeDomChange = (ev) => {
      const el = ev.target;
      if (el && typeof el.closest === "function" && el.closest('[data-testid="volume-bar"]')) {
        pushStateIfChanged(false);
      }
    };
    document.addEventListener("input", onVolumeDomChange, true);
    document.addEventListener("change", onVolumeDomChange, true);
    pushStateIfChanged(true);
    setInterval(() => {
      pushStateIfChanged(false);
      checkAutoAdvanceFromSearch();
    }, 1500);
  }

  function pushStateIfChanged(force) {
    try {
      const state = readPlayerState();
      const json = JSON.stringify({
        t: state.title,
        a: state.artist,
        p: state.isPlaying,
        img: state.artworkUrl,
        dur: Math.round(state.durationSec),
        sh: state.isShuffle,
        rp: state.repeatMode,
        hv: state.hasVolume,
        vol: state.hasVolume ? Math.round(state.volume * 100) : -1,
        mut: state.isMuted
      });

      const now = Date.now();
      if (force || json !== lastStateJson || now - lastPushTime > 3500) {
        lastStateJson = json;
        lastPushTime = now;
        chrome.runtime.sendMessage({ type: "SPOTIFY_STATE_UPDATE", state }).catch(() => {});
      }
    } catch {}
  }

  // If a single track played from Search finishes and Spotify stops instead of autoplaying, seamlessly play the next search track
  function checkAutoAdvanceFromSearch() {
    try {
      const state = readPlayerState();
      const wasNearEnd = lastObservedPlaying && lastObservedDurSec > 10 && lastObservedPosSec >= lastObservedDurSec - 3;
      const stoppedAtEnd = !state.isPlaying && (state.positionSec === 0 || state.positionSec >= state.durationSec - 2);

      if (
        wasNearEnd &&
        stoppedAtEnd &&
        state.repeatMode !== "one" &&
        lastSearchResults.length > 1 &&
        lastSearchPlayedIndex >= 0 &&
        Date.now() > autoAdvanceCooldownUntil
      ) {
        autoAdvanceCooldownUntil = Date.now() + 5000;
        advanceInSearchResults(1, state.isShuffle);
      }

      lastObservedPlaying = state.isPlaying;
      lastObservedPosSec = state.positionSec;
      lastObservedDurSec = state.durationSec;
    } catch {}
  }

  function readPlayerState() {
    const widget =
      document.querySelector('[data-testid="now-playing-widget"]') ||
      document.querySelector('[data-testid="now-playing-bar"]') ||
      document.querySelector("footer");

    const titleEl =
      widget?.querySelector('[data-testid="context-item-info-title"] a') ||
      widget?.querySelector('[data-testid="context-item-link"]') ||
      widget?.querySelector('a[href*="/track/"]');

    const artistEls = widget
      ? Array.from(widget.querySelectorAll('[data-testid="context-item-info-artist"], [data-testid="context-item-info-subtitles"] a, a[href*="/artist/"]'))
      : [];

    const title = (titleEl?.textContent || "").trim();
    const artist = artistEls
      .map((el) => (el.textContent || "").trim())
      .filter(Boolean)
      .filter((v, idx, arr) => arr.indexOf(v) === idx)
      .join(", ");

    const coverImg =
      widget?.querySelector('[data-testid="cover-art-image"]') ||
      widget?.querySelector('img[src*="scdn.co"], img[src*="spotifycdn"]') ||
      widget?.querySelector("img");

    const artworkUrl = coverImg?.currentSrc || coverImg?.src || "";

    const playBtn = findPlayPauseButton();
    const playLabel = (playBtn?.getAttribute("aria-label") || "").toLowerCase();
    const isPlaying = playLabel.includes("paus");

    const shuffleBtn = findShuffleButton();
    const isShuffle = detectShuffleActive(shuffleBtn);

    const repeatBtn = findRepeatButton();
    const repeatMode = detectRepeatMode(repeatBtn);

    const posText = document.querySelector('[data-testid="playback-position"]')?.textContent?.trim() || "";
    const durText = document.querySelector('[data-testid="playback-duration"]')?.textContent?.trim() || "";
    const volState = readVolumeState();

    return {
      title,
      artist,
      artworkUrl,
      isPlaying,
      isShuffle,
      repeatMode,
      positionSec: parseTimeToSeconds(posText),
      durationSec: parseTimeToSeconds(durText),
      hasVolume: volState.hasVolume,
      volume: volState.volume,
      isMuted: volState.isMuted
    };
  }

  function findVolumeBarRoot() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('[data-testid="volume-bar"]') ||
      root.querySelector('button[data-testid="volume-bar-toggle-mute-button"]')?.parentElement ||
      null
    );
  }

  function findVolumeRangeInput() {
    const volRoot = findVolumeBarRoot();
    if (volRoot) {
      const input = volRoot.querySelector('input[type="range"]');
      if (input) return input;
    }
    const root = getPlayerBarRoot();
    return root.querySelector('input[type="range"][aria-label*="volume" i]') || null;
  }

  function findMuteButton() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('button[data-testid="volume-bar-toggle-mute-button"]') ||
      findVolumeBarRoot()?.querySelector("button") ||
      root.querySelector('button[aria-label*="mudo" i]') ||
      root.querySelector('button[aria-label*="mute" i]') ||
      root.querySelector('button[aria-label*="som" i]') ||
      root.querySelector('button[aria-label*="silenciar" i]')
    );
  }

  function readVolumeState() {
    let hasVolume = false;
    let volume = 1;

    const rangeInput = findVolumeRangeInput();
    if (rangeInput) {
      const minRaw = parseFloat(rangeInput.min);
      const min = Number.isFinite(minRaw) ? minRaw : 0;
      const maxRaw = parseFloat(rangeInput.max);
      const max = Number.isFinite(maxRaw) && maxRaw > min ? maxRaw : 1;
      const val = parseFloat(rangeInput.value);
      if (Number.isFinite(val)) {
        volume = Math.max(0, Math.min(1, (val - min) / (max - min)));
        hasVolume = true;
      }
    }

    if (!hasVolume) {
      const volRoot = findVolumeBarRoot();
      const bar = volRoot?.querySelector('[data-testid="progress-bar"]');
      const transform = bar ? getComputedStyle(bar).getPropertyValue("--progress-bar-transform") : "";
      const m = transform && transform.match(/translateX\(\s*(-?[\d.]+)%\s*\)/i);
      if (m) {
        const pct = parseFloat(m[1]);
        if (Number.isFinite(pct)) {
          volume = Math.max(0, Math.min(1, 1 + pct / 100));
          hasVolume = true;
        }
      }
    }

    const muteBtn = findMuteButton();
    const muteLabel = (muteBtn?.getAttribute("aria-label") || "").toLowerCase();
    const labelIndicatesMuted =
      muteLabel.includes("ativar som") ||
      muteLabel.includes("desativar mudo") ||
      muteLabel.includes("reativar") ||
      muteLabel.includes("unmute");

    const isMuted = hasVolume ? (volume <= 0.001 || labelIndicatesMuted) : false;
    return { hasVolume, volume, isMuted };
  }

  function parseTimeToSeconds(text) {
    if (!text) return 0;
    const parts = text.split(":").map((p) => parseInt(p, 10));
    if (parts.some((n) => Number.isNaN(n))) return 0;
    if (parts.length === 2) return parts[0] * 60 + parts[1];
    if (parts.length === 3) return parts[0] * 3600 + parts[1] * 60 + parts[2];
    return 0;
  }

  function getPlayerBarRoot() {
    return document.querySelector('[data-testid="now-playing-bar"], footer') || document;
  }

  function findPlayPauseButton() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('button[data-testid="control-button-playpause"]') ||
      root.querySelector('button[aria-label*="Pausar" i]') ||
      root.querySelector('button[aria-label*="Pause" i]') ||
      root.querySelector('button[aria-label*="Tocar" i]') ||
      root.querySelector('button[aria-label*="Reproduzir" i]') ||
      root.querySelector('button[aria-label*="Play" i]')
    );
  }

  function findNextButton() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('button[data-testid="control-button-skip-forward"]') ||
      root.querySelector('button[aria-label*="Avançar" i]') ||
      root.querySelector('button[aria-label*="Próxima" i]') ||
      root.querySelector('button[aria-label*="Next" i]')
    );
  }

  function findPrevButton() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('button[data-testid="control-button-skip-back"]') ||
      root.querySelector('button[aria-label*="Voltar" i]') ||
      root.querySelector('button[aria-label*="Anterior" i]') ||
      root.querySelector('button[aria-label*="Previous" i]')
    );
  }

  function findShuffleButton() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('button[data-testid="control-button-shuffle"]') ||
      root.querySelector('button[aria-label*="aleatóri" i]') ||
      root.querySelector('button[aria-label*="shuffle" i]')
    );
  }

  function findRepeatButton() {
    const root = getPlayerBarRoot();
    return (
      root.querySelector('button[data-testid="control-button-repeat"]') ||
      root.querySelector('button[aria-label*="repetir" i]') ||
      root.querySelector('button[aria-label*="repeat" i]')
    );
  }

  function isSpotifyGreen(el) {
    if (!el) return false;
    try {
      const candidates = [el, el.querySelector("svg"), el.querySelector("path")].filter(Boolean);
      for (const node of candidates) {
        const style = getComputedStyle(node);
        for (const prop of [style.color, style.fill]) {
          const m = prop && prop.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)/);
          if (m) {
            const r = parseInt(m[1], 10);
            const g = parseInt(m[2], 10);
            const b = parseInt(m[3], 10);
            // Spotify active green is around rgb(29, 185, 84) / rgb(30, 215, 96) / rgb(26, 178, 107)
            if (g > 130 && g > r + 40 && g > b + 20) return true;
          }
        }
      }
    } catch {}
    return false;
  }

  function detectShuffleActive(btn) {
    if (!btn) return false;
    const checked = (btn.getAttribute("aria-checked") || "").toLowerCase();
    const pressed = (btn.getAttribute("aria-pressed") || "").toLowerCase();
    if (checked === "true" || pressed === "true") return true;

    const label = (btn.getAttribute("aria-label") || "").toLowerCase();
    if (label.includes("desativar") || label.includes("disable")) return true;

    return isSpotifyGreen(btn);
  }

  function detectRepeatMode(btn) {
    if (!btn) return "off";
    const checked = (btn.getAttribute("aria-checked") || "").toLowerCase();
    const label = (btn.getAttribute("aria-label") || "").toLowerCase();

    if (checked === "mixed") return "one";

    // Spotify PT-BR / EN aria-label describes the NEXT action on click:
    // Off -> "Ativar a repetição" / "Enable repeat"
    // All -> "Ativar a repetição de uma faixa" / "Enable repeat one"
    // One -> "Desativar a repetição" / "Disable repeat"
    if (label.includes("desativar") || label.includes("disable")) {
      return "one";
    }
    if (label.includes("uma") || label.includes("one") || label.includes("faixa")) {
      return "all";
    }
    if (checked === "true") return "all";
    if (isSpotifyGreen(btn)) return "all";
    return "off";
  }

  function isButtonEnabled(btn) {
    if (!btn) return false;
    if (btn.disabled) return false;
    if (btn.getAttribute("aria-disabled") === "true") return false;
    return true;
  }

  async function executePlayerControl(action, seekRatio, volumeLevel) {
    if (action === "playpause") {
      const btn = findPlayPauseButton();
      if (btn) { btn.click(); return { ok: true, debug: "playpause_clicked" }; }
      return { ok: false, debug: "playpause_not_found" };
    }

    if (action === "shuffle") {
      const btn = findShuffleButton();
      if (btn) {
        const beforeLabel = btn.getAttribute("aria-label") || "";
        const beforeState = detectShuffleActive(btn);
        btn.click();
        await sleep(140);
        const afterLabel = btn.getAttribute("aria-label") || "";
        const afterState = detectShuffleActive(btn);
        return { ok: true, debug: `shuffle ${beforeState}->${afterState} label="${beforeLabel}"->"${afterLabel}"` };
      }
      return { ok: false, debug: "shuffle_not_found" };
    }

    if (action === "repeat") {
      const btn = findRepeatButton();
      if (btn) {
        const beforeLabel = btn.getAttribute("aria-label") || "";
        const beforeState = detectRepeatMode(btn);
        btn.click();
        await sleep(140);
        const afterLabel = btn.getAttribute("aria-label") || "";
        const afterState = detectRepeatMode(btn);
        return { ok: true, debug: `repeat ${beforeState}->${afterState} label="${beforeLabel}"->"${afterLabel}"` };
      }
      return { ok: false, debug: "repeat_not_found" };
    }

    if (action === "next") {
      const before = readPlayerState();
      const btn = findNextButton();
      const enabled = isButtonEnabled(btn);
      if (enabled) {
        btn.click();
        await sleep(420);
        const after = readPlayerState();
        if (after.title !== before.title || after.positionSec < before.positionSec - 2) {
          return { ok: true, debug: `next_native ${before.title}->${after.title}` };
        }
      }

      // Fallback: if single-track search queue didn't advance, scrape current page rows if needed and advance!
      const fellBack = advanceInSearchResults(1, before.isShuffle, before.title);
      return { ok: fellBack, debug: `next_fallback=${fellBack} nativeFound=${Boolean(btn)} nativeEnabled=${enabled} rows=${lastSearchResults.length}` };
    }

    if (action === "prev") {
      const before = readPlayerState();
      const btn = findPrevButton();
      const enabled = isButtonEnabled(btn);
      if (enabled) {
        btn.click();
        await sleep(420);
        const after = readPlayerState();
        if (after.title !== before.title || before.positionSec > 4) {
          return { ok: true, debug: `prev_native ${before.title}->${after.title}` };
        }
      }

      const fellBack = advanceInSearchResults(-1, before.isShuffle, before.title);
      return { ok: fellBack, debug: `prev_fallback=${fellBack} nativeFound=${Boolean(btn)} nativeEnabled=${enabled} rows=${lastSearchResults.length}` };
    }

    if (action === "seek") {
      const ratio = Math.max(0, Math.min(1, Number(seekRatio) || 0));
      const rangeInput = document.querySelector('[data-testid="playback-progressbar"] input[type="range"]');
      if (rangeInput) {
        const min = parseFloat(rangeInput.min) || 0;
        const max = parseFloat(rangeInput.max) || 100;
        const val = String(Math.round(min + (max - min) * ratio));
        setReactInputValue(rangeInput, val);
        rangeInput.dispatchEvent(new Event("input", { bubbles: true }));
        rangeInput.dispatchEvent(new Event("change", { bubbles: true }));
        return { ok: true, debug: "seek_range" };
      }

      const bar = document.querySelector('[data-testid="progress-bar"]') || document.querySelector('[data-testid="playback-progressbar"]');
      if (bar) {
        const rect = bar.getBoundingClientRect();
        if (rect.width > 0) {
          const clientX = rect.left + rect.width * ratio;
          const clientY = rect.top + rect.height / 2;
          bar.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, clientX, clientY }));
          bar.dispatchEvent(new MouseEvent("mouseup", { bubbles: true, clientX, clientY }));
          bar.dispatchEvent(new MouseEvent("click", { bubbles: true, clientX, clientY }));
          return { ok: true, debug: "seek_bar" };
        }
      }
      return { ok: false, debug: "seek_not_found" };
    }

    if (action === "mute") {
      const btn = findMuteButton();
      if (btn) {
        const before = readVolumeState();
        btn.click();
        await sleep(100);
        const after = readVolumeState();
        return { ok: true, debug: `mute ${before.isMuted}->${after.isMuted} vol=${after.volume.toFixed(2)}` };
      }
      return { ok: false, debug: "mute_not_found" };
    }

    if (action === "volume") {
      const ratio = Math.max(0, Math.min(1, Number(volumeLevel)));
      if (!Number.isFinite(ratio)) {
        return { ok: false, debug: "volume_invalid" };
      }

      const rangeInput = findVolumeRangeInput();
      if (rangeInput) {
        const minRaw = parseFloat(rangeInput.min);
        const min = Number.isFinite(minRaw) ? minRaw : 0;
        const maxRaw = parseFloat(rangeInput.max);
        const max = Number.isFinite(maxRaw) && maxRaw > min ? maxRaw : 1;
        const stepRaw = parseFloat(rangeInput.step);

        let raw = min + (max - min) * ratio;
        if (Number.isFinite(stepRaw) && stepRaw > 0) {
          raw = Math.round(raw / stepRaw) * stepRaw;
        }
        raw = Math.max(min, Math.min(max, raw));
        const val = max <= 1 ? String(Number(raw.toFixed(4))) : String(Math.round(raw));

        setReactInputValue(rangeInput, val);
        rangeInput.dispatchEvent(new Event("input", { bubbles: true }));
        rangeInput.dispatchEvent(new Event("change", { bubbles: true }));

        await sleep(40);
        const after = readVolumeState();
        if (ratio > 0.001 && after.isMuted) {
          const muteBtn = findMuteButton();
          if (muteBtn) {
            muteBtn.click();
            await sleep(40);
            setReactInputValue(rangeInput, val);
            rangeInput.dispatchEvent(new Event("input", { bubbles: true }));
            rangeInput.dispatchEvent(new Event("change", { bubbles: true }));
          }
        }
        return { ok: true, debug: `volume_range target=${ratio.toFixed(2)} applied=${val} now=${readVolumeState().volume.toFixed(2)}` };
      }

      const volRoot = findVolumeBarRoot();
      const bar = volRoot?.querySelector('[data-testid="progress-bar"]') || volRoot?.querySelector('[data-testid="progress-bar-background"]');
      if (bar) {
        const rect = bar.getBoundingClientRect();
        if (rect.width > 0) {
          const clientX = rect.left + rect.width * ratio;
          const clientY = rect.top + rect.height / 2;
          bar.dispatchEvent(new MouseEvent("mousedown", { bubbles: true, clientX, clientY }));
          bar.dispatchEvent(new MouseEvent("mouseup", { bubbles: true, clientX, clientY }));
          bar.dispatchEvent(new MouseEvent("click", { bubbles: true, clientX, clientY }));
          return { ok: true, debug: `volume_bar target=${ratio.toFixed(2)}` };
        }
      }

      return { ok: false, debug: "volume_not_found" };
    }

    return { ok: false, debug: "unknown_action" };
  }

  function advanceInSearchResults(direction, isShuffle, currentTitle) {
    // Even after F5, auto-populate from visible rows on the current Spotify page!
    if (lastSearchResults.length <= 1) {
      const liveRows = scrapeTrackRows(15);
      if (liveRows.length > 1) {
        lastSearchResults = liveRows;
      }
    }

    if (lastSearchResults.length <= 1) return false;

    if (lastSearchPlayedIndex < 0 && currentTitle) {
      const lower = currentTitle.toLowerCase();
      const idx = lastSearchResults.findIndex((item) => item.title.toLowerCase() === lower);
      if (idx >= 0) lastSearchPlayedIndex = idx;
    }

    let nextIdx;
    if (isShuffle && direction > 0) {
      const candidates = lastSearchResults.map((_, i) => i).filter((i) => i !== lastSearchPlayedIndex);
      nextIdx = candidates[Math.floor(Math.random() * candidates.length)];
    } else {
      const base = lastSearchPlayedIndex >= 0 ? lastSearchPlayedIndex : 0;
      nextIdx = (base + direction + lastSearchResults.length) % lastSearchResults.length;
    }

    const nextItem = lastSearchResults[nextIdx];
    if (!nextItem) return false;

    lastSearchPlayedIndex = nextIdx;
    return playMatchingTrack(nextItem.trackHref, nextItem.index, nextItem.title);
  }

  async function searchTrackList(query, token) {
    const t0 = Date.now();
    const normalizedQuery = query.trim();
    const targetPath = buildSearchPath(normalizedQuery);

    if (decodeSafe(location.pathname).toLowerCase() === decodeSafe(targetPath).toLowerCase()) {
      const existing = scrapeTrackRows(8);
      if (existing.length > 0) {
        lastSearchResults = existing;
        return {
          items: existing,
          debug: `method=cache ms=${Date.now() - t0} count=${existing.length} url=${location.pathname}`
        };
      }
    }

    const previousSignature = getFirstResultSignature();

    const input = findSearchInput();
    if (input) {
      setReactInputValue(input, normalizedQuery);
      input.dispatchEvent(new InputEvent("input", {
        bubbles: true,
        cancelable: true,
        data: normalizedQuery,
        inputType: "insertText"
      }));
    }

    if (decodeSafe(location.pathname).toLowerCase() !== decodeSafe(targetPath).toLowerCase()) {
      window.history.pushState({}, "", targetPath);
      window.dispatchEvent(new PopStateEvent("popstate"));
    }

    const changed = await waitForDomChange(
      () => {
        const sig = getFirstResultSignature();
        if (!sig) return false;
        if (previousSignature && sig === previousSignature) return false;
        return true;
      },
      previousSignature ? 2400 : 4500,
      token
    );

    if (token !== activeSearchToken) return { items: [], debug: "cancelled" };

    await sleep(80);
    if (token !== activeSearchToken) return { items: [], debug: "cancelled" };

    const items = scrapeTrackRows(8);
    if (items.length > 0) {
      lastSearchResults = items;
      lastSearchPlayedIndex = -1;
    }
    const ms = Date.now() - t0;
    return {
      items,
      debug: `method=fast-spa changed=${changed} ms=${ms} count=${items.length} url=${location.pathname}`
    };
  }

  function buildSearchPath(query) {
    const encoded = encodeURIComponent(query);
    const prefix = location.pathname.startsWith("/intl-")
      ? "/" + location.pathname.split("/")[1]
      : "";
    return `${prefix}/search/${encoded}`;
  }

  function decodeSafe(str) {
    try { return decodeURIComponent(str); } catch { return str; }
  }

  function waitForDomChange(predicate, timeoutMs, token) {
    if (predicate()) return Promise.resolve(true);

    return new Promise((resolve) => {
      let done = false;
      const finish = (val) => {
        if (done) return;
        done = true;
        observer.disconnect();
        clearTimeout(timer);
        clearInterval(cancelCheck);
        resolve(val);
      };

      const check = () => {
        if (token !== activeSearchToken) {
          finish(false);
          return;
        }
        if (predicate()) {
          finish(true);
        }
      };

      const observer = new MutationObserver(check);
      observer.observe(document.body, { childList: true, subtree: true });

      const cancelCheck = setInterval(check, 250);
      const timer = setTimeout(() => finish(false), timeoutMs);
    });
  }

  function findSearchInput() {
    return (
      document.querySelector('input[data-testid="search-input"]') ||
      document.querySelector('form[role="search"] input') ||
      document.querySelector('input[type="search"]') ||
      document.querySelector('input[placeholder*="ouvir" i]') ||
      document.querySelector('input[placeholder*="tocar" i]') ||
      document.querySelector('input[placeholder*="play" i]') ||
      document.querySelector('input[placeholder*="search" i]') ||
      document.querySelector('input[placeholder*="buscar" i]') ||
      document.querySelector('input[placeholder*="pesquisar" i]') ||
      document.querySelector('header input[type="text"]') ||
      document.querySelector('#global-nav-bar input')
    );
  }

  function getCandidateRows() {
    let rows = Array.from(document.querySelectorAll('[data-testid="tracklist-row"]'));
    if (rows.length > 0) return rows;

    rows = Array.from(document.querySelectorAll('[data-testid="track-list"] [role="row"]'));
    if (rows.length > 0) return rows;

    return Array.from(document.querySelectorAll('main [role="grid"] [role="row"]')).filter(
      (r) => r.querySelector('a[href*="/track/"]') || r.querySelector('img')
    );
  }

  function scrapeTrackRows(maxItems) {
    const rows = getCandidateRows();
    const items = [];
    const seen = new Set();

    for (let i = 0; i < rows.length && items.length < maxItems; i++) {
      const row = rows[i];
      const trackLink =
        row.querySelector('a[href*="/track/"]') ||
        row.querySelector('[data-testid="internal-track-link"]');

      const trackHref = trackLink?.getAttribute("href") || "";
      let title = (trackLink?.textContent || "").trim();

      if (!title) {
        const autoDir = row.querySelector('div[dir="auto"]');
        title = (autoDir?.textContent || "").trim();
      }
      if (!title) continue;

      const dedupeKey = trackHref || title.toLowerCase();
      if (seen.has(dedupeKey)) continue;
      seen.add(dedupeKey);

      const artistLinks = Array.from(row.querySelectorAll('a[href*="/artist/"]'));
      let artist = artistLinks
        .map((a) => (a.textContent || "").trim())
        .filter(Boolean)
        .filter((v, idx, arr) => arr.indexOf(v) === idx)
        .join(", ");

      if (!artist) {
        const spans = Array.from(row.querySelectorAll('span a, span[class*="Text"], a[href*="/album/"]'))
          .map((el) => (el.textContent || "").trim())
          .filter((t) => t && t !== title && t.length < 60);
        artist = spans[0] || "Spotify";
      }

      const img = row.querySelector("img");
      const artworkUrl = img?.currentSrc || img?.src || "";

      items.push({
        index: i,
        trackHref,
        title,
        artist,
        artworkUrl
      });
    }

    return items;
  }

  function playMatchingTrack(trackHref, index, title) {
    const rows = getCandidateRows();
    if (rows.length === 0) return false;

    let targetRow = null;

    if (trackHref) {
      targetRow = rows.find((r) => r.querySelector(`a[href="${CSS.escape(trackHref)}"]`));
    }
    if (!targetRow && title) {
      const lowerTitle = title.toLowerCase();
      targetRow = rows.find((r) => (r.textContent || "").toLowerCase().includes(lowerTitle));
    }
    if (!targetRow && typeof index === "number" && index >= 0 && index < rows.length) {
      targetRow = rows[index];
    }

    targetRow = targetRow || rows[0];
    if (!targetRow) return false;

    // Remember which search result index we played for seamless Next / Prev / Auto-advance
    const matchedSearchIdx = lastSearchResults.findIndex(
      (item) => (trackHref && item.trackHref === trackHref) || (title && item.title === title)
    );
    if (matchedSearchIdx >= 0) {
      lastSearchPlayedIndex = matchedSearchIdx;
    }

    const playBtn =
      targetRow.querySelector('button[data-testid="play-button"]') ||
      targetRow.querySelector('button[aria-label*="Tocar" i]') ||
      targetRow.querySelector('button[aria-label*="Reproduzir" i]') ||
      targetRow.querySelector('button[aria-label*="Play" i]');

    if (playBtn) {
      playBtn.click();
      return true;
    }

    targetRow.dispatchEvent(new MouseEvent("mouseover", { bubbles: true }));
    targetRow.dispatchEvent(new MouseEvent("dblclick", { bubbles: true, cancelable: true }));
    return true;
  }

  function getFirstResultSignature() {
    const rows = getCandidateRows();
    if (rows.length === 0) return null;
    const row = rows[0];
    const link = row.querySelector('a[href*="/track/"]');
    return link?.getAttribute("href") || row.textContent?.trim().slice(0, 80) || null;
  }

  function setReactInputValue(input, value) {
    const lastValue = input.value;
    const descriptor = Object.getOwnPropertyDescriptor(window.HTMLInputElement.prototype, "value");
    if (descriptor && descriptor.set) {
      descriptor.set.call(input, value);
    } else {
      input.value = value;
    }
    const tracker = input._valueTracker;
    if (tracker) {
      tracker.setValue(lastValue === value ? "" : lastValue);
    }
  }

  function sleep(ms) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  startStateTracking();
})();
