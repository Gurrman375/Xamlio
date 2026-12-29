(() => {
  'use strict';
  if (window.__xamlioTrailerBridge) return;
  window.__xamlioTrailerBridge = true;

  const keyCodes = {
    ArrowLeft: 37,
    ArrowUp: 38,
    ArrowRight: 39,
    ArrowDown: 40,
    Enter: 13,
    Escape: 27
  };

  function post(type, detail) {
    try {
      if (window.chrome && chrome.webview)
        chrome.webview.postMessage(Object.assign({ type: type }, detail || {}));
    } catch (_) { }
  }

  function fire(type, key) {
    const code = keyCodes[key] || 0;
    const event = new KeyboardEvent(type, {
      key: key,
      code: key,
      keyCode: code,
      which: code,
      bubbles: true,
      cancelable: true
    });
    try {
      Object.defineProperty(event, 'keyCode', { get: () => code });
      Object.defineProperty(event, 'which', { get: () => code });
    } catch (_) { }
    (document.activeElement || document.body).dispatchEvent(event);
  }

  function tap(key) {
    fire('keydown', key);
    fire('keyup', key);
  }

  window.__xamlioKey = key => tap(key);
  window.__xamlioBack = () => tap('Escape');

  let guestModeSelected = false;
  let profileSelectionAttempted = false;
  let profileSelectionTimer = 0;
  let authStateReported = '';

  function visibleText(element) {
    if (!element) return '';
    const style = window.getComputedStyle(element);
    if (style.display === 'none' || style.visibility === 'hidden') return '';
    return (element.innerText || element.textContent || '')
      .replace(/\s+/g, ' ')
      .trim()
      .toLowerCase();
  }

  function isAddAccount(element) {
    if (!element || element === document.body ||
        element === document.documentElement) return false;
    const text = visibleText(element);
    const label = (element && element.getAttribute('aria-label') || '')
      .replace(/\s+/g, ' ')
      .trim()
      .toLowerCase();
    return text === 'add account' || label === 'add account';
  }

  function isGuestChoice(element) {
    if (!element || element === document.body ||
        element === document.documentElement) return false;
    const text = visibleText(element);
    const label = (element.getAttribute('aria-label') || '')
      .replace(/\s+/g, ' ')
      .trim()
      .toLowerCase();
    return text === 'watch as guest' || text === 'continue as guest' ||
      text === 'guest' || label === 'watch as guest' ||
      label === 'continue as guest' || label === 'guest';
  }

  function isPickerChoice(element, matcher) {
    let current = element;
    for (let depth = 0; current && depth < 5; depth++, current = current.parentElement) {
      if (matcher(current)) return true;
    }
    return false;
  }

  function selectAccountProfile() {
    if (profileSelectionAttempted || !document.body) return;

    const pageText = visibleText(document.body);
    const hasGuestChoice = pageText.includes('watch as guest') ||
      pageText.includes('continue as guest');
    const hasAccountChoice = pageText.includes('add account') ||
      pageText.includes("who's watching") ||
      pageText.includes('who is watching');
    if (!hasGuestChoice || !hasAccountChoice) return;

    profileSelectionAttempted = true;
    const focused = document.activeElement;
    if (window.__xamlioKnownSignedIn === false) {
      if (isPickerChoice(focused, isGuestChoice)) {
        tap('Enter');
        return;
      }

      // The signed-out picker can put Watch as guest in the second slot.
      // Move once from Add account or the first profile, then select it.
      tap('ArrowDown');
      profileSelectionTimer = window.setTimeout(() => tap('Enter'), 250);
      return;
    }

    if (isPickerChoice(focused, isAddAccount)) {
      // Add account is above the guest option in the TV picker.
      tap('ArrowDown');
      profileSelectionTimer = window.setTimeout(() => tap('Enter'), 250);
      return;
    }

    // YouTube TV normally focuses the first available profile when the
    // picker opens. Move from that first profile to the preferred profile,
    // then select it without clicking arbitrary page elements.
    let remaining = Math.max(
      0,
      Math.min(9, Number(window.__xamlioProfileIndex || 1)) - 1);
    const selectPreferredProfile = () => {
      if (remaining <= 0) {
        tap('Enter');
        return;
      }

      tap('ArrowRight');
      remaining--;
      profileSelectionTimer = window.setTimeout(
        selectPreferredProfile,
        150);
    };
    selectPreferredProfile();
  }

  function reportAuthState() {
    if (!window.__xamlioReportAuthState || !document.body) return;

    const pageText = visibleText(document.body);
    const picker = pageText.includes('watch as guest') ||
      pageText.includes('continue as guest') ||
      pageText.includes('add account') ||
      pageText.includes("who's watching") ||
      pageText.includes('who is watching');
    if (picker) {
      reportAuthStateValue(
        window.__xamlioKnownSignedIn ? 'signed-out' : 'picker');
      return;
    }

    const labels = Array.from(document.querySelectorAll('[aria-label]'))
      .map(element => (element.getAttribute('aria-label') || '').toLowerCase());
    const hasAccountControl = labels.some(label =>
      label === 'account' || label.includes('account menu') ||
      label.includes('profile'));
    const hasHomeContent = pageText.includes('home') ||
      pageText.includes('library') || pageText.includes('subscriptions');
    if (hasAccountControl && hasHomeContent) {
      reportAuthStateValue('signed-in');
    }
  }

  function reportAuthStateValue(state) {
    if (authStateReported === state) return;
    authStateReported = state;
    post('auth-state', { state: state });
  }

  function selectGuestMode() {
    if (guestModeSelected || !document.body) return;

    const pageText = visibleText(document.body);
    if (pageText.includes('watch as guest') &&
        (pageText.includes('add account') ||
         pageText.includes("who's watching") ||
         pageText.includes('who is watching'))) {
      // Let the profile picker routine select the focused profile or the
      // guest option. Do not click a second control during that transition.
      return;
    }

    const candidates = document.querySelectorAll(
      'button, [role="button"], a, tp-yt-paper-button, yt-button-renderer');
    for (const element of candidates) {
      const text = (element.innerText || element.textContent || '')
        .replace(/\s+/g, ' ')
        .trim()
        .toLowerCase();
      const label = (element.getAttribute('aria-label') || '')
        .replace(/\s+/g, ' ')
        .trim()
        .toLowerCase();
      const guest = text === 'watch as guest' ||
        text === 'continue as guest' ||
        text === 'guest' ||
        label === 'watch as guest' ||
        label === 'continue as guest' ||
        label === 'guest';
      if (!guest) continue;

      const style = window.getComputedStyle(element);
      if (style.display === 'none' || style.visibility === 'hidden') continue;

      guestModeSelected = true;
      element.click();
      return;
    }
  }

  if (window.__xamlioEnableGuestAutoSelect !== false) {
    setInterval(selectAccountProfile, 250);
    setInterval(selectGuestMode, 250);
    selectAccountProfile();
    selectGuestMode();
  }
  if (window.__xamlioReportAuthState) {
    setInterval(reportAuthState, 500);
    reportAuthState();
  }

  let lastTrustedKey = '';
  let lastTrustedAt = 0;
  window.addEventListener('keydown', event => {
    lastTrustedKey = event.key;
    lastTrustedAt = Date.now();
  }, true);

  function duplicateOfBrowserInput(key) {
    return lastTrustedKey === key && Date.now() - lastTrustedAt < 120;
  }

  const held = {};
  const repeats = [450, 180];
  let previousA = false;
  let previousView = false;

  function poll(now) {
    const wanted = {};
    const pads = navigator.getGamepads ? navigator.getGamepads() : [];
    for (const pad of pads) {
      if (!pad) continue;
      const buttons = pad.buttons || [];
      if (buttons[12] && buttons[12].pressed) wanted.ArrowUp = true;
      if (buttons[13] && buttons[13].pressed) wanted.ArrowDown = true;
      if (buttons[14] && buttons[14].pressed) wanted.ArrowLeft = true;
      if (buttons[15] && buttons[15].pressed) wanted.ArrowRight = true;
      const a = buttons[0] && buttons[0].pressed;
      if (a && !previousA) wanted.Enter = true;
      previousA = !!a;

      // Standard Gamepad mapping: View/Back is button 8. Forward it to the
      // host because WebView2 can consume the native CoreWindow key event.
      const view = buttons[8] && buttons[8].pressed;
      if (view && !previousView) post('view');
      previousView = !!view;

      const x = pad.axes && pad.axes.length > 0 ? pad.axes[0] || 0 : 0;
      const y = pad.axes && pad.axes.length > 1 ? pad.axes[1] || 0 : 0;
      if (Math.abs(x) >= Math.abs(y) && Math.abs(x) > 0.6)
        wanted[x < 0 ? 'ArrowLeft' : 'ArrowRight'] = true;
      else if (Math.abs(y) > 0.6)
        wanted[y < 0 ? 'ArrowUp' : 'ArrowDown'] = true;
    }

    Object.keys(wanted).forEach(key => {
      if (duplicateOfBrowserInput(key)) return;
      const state = held[key];
      if (!state) {
        held[key] = { start: now, last: now };
        tap(key);
      } else if (key !== 'Enter' && now - state.start >= repeats[0] &&
                 now - state.last >= repeats[1]) {
        state.last = now;
        tap(key);
      }
    });

    Object.keys(held).forEach(key => {
      if (!wanted[key]) delete held[key];
    });

    requestAnimationFrame(poll);
  }

  function bindVideo() {
    const video = document.querySelector('video');
    if (!video || video.__xamlioTrailerBound) return;
    video.__xamlioTrailerBound = true;
    video.addEventListener('ended', () => post('ended'));
    video.addEventListener('error', () => post('error', { detail: 'video-element-error' }));
  }

  let unavailableReported = false;
  function normalizedText(element) {
    if (!element) return '';
    return (element.innerText || element.textContent || '')
      .replace(/\s+/g, ' ')
      .trim()
      .toLowerCase();
  }

  function unavailableReason(text) {
    const reasons = [
      'not available in your country',
      'not available in your region',
      'video unavailable',
      'this video is unavailable',
      'sign in to confirm you\'re not a bot'
    ];
    return reasons.find(value => text.includes(value));
  }

  function indexedUnavailableReason() {
    if (document.readyState === 'loading') return '';

    const formattedStrings = document.getElementsByTagName('yt-formatted-string');
    if (formattedStrings.length <= 5) return '';

    const message = (formattedStrings[5].innerText || '')
      .replace(/\s+/g, ' ')
      .trim();
    if (message === 'The uploader has not made this video available in your country') {
      return message.toLowerCase();
    }
    return '';
  }

  function unavailableOverlayText() {
    const selectors = [
      '[id^="header:"] > yt-formatted-string.VgWPP',
      'ytlr-overlay-panel-header-renderer > yt-formatted-string.VgWPP',
      '.AmQJbe yt-formatted-string.VgWPP',
      '.AmQJbe'
    ];
    for (const selector of selectors) {
      const text = normalizedText(document.querySelector(selector));
      if (text) return text;
    }
    return '';
  }

  function reportUnavailableVideo() {
    if (unavailableReported || !document.body) return;
    const onWatchPage = location.href.toLowerCase().includes('/watch') ||
      location.hash.toLowerCase().includes('/watch');
    if (!onWatchPage) return;

    const reason = indexedUnavailableReason() ||
      unavailableReason(unavailableOverlayText()) ||
      unavailableReason(visibleText(document.body));
    if (!reason) return;

    unavailableReported = true;
    post('unavailable', { detail: reason });
  }

  setInterval(() => {
    bindVideo();
    reportUnavailableVideo();
  }, 250);
  requestAnimationFrame(poll);
})();
