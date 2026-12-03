(selector, rowSelector, readChats, allowScroll) => {
  const key = '__agrMesChatListScan';
  let state = window[key];
  const now = Date.now();

  // Recheck periodically in case the site replaces the entire sidebar.
  if (!state || now >= state.refreshAt || state.roots.some(root => !root.isConnected)) {
    if (state) state.observer.disconnect();
    const roots = [...document.querySelectorAll(selector)];
    state = { ...state, roots, refreshAt: now + 5000, dirty: true };
    const scan = state;
    state.observer = new MutationObserver(() => { state.dirty = true; });
    for (const root of roots) {
      state.observer.observe(root, {
        subtree: true,
        childList: true,
        characterData: true,
        attributes: true,
        attributeFilter: ['class', 'aria-label', 'aria-hidden', 'aria-expanded', 'data-unread', 'data-peer-id', 'data-peer', 'data-peer-type', 'data-conversation-type', 'href', 'hidden'],
      });
    }
    window[key] = state;
    if (!scan.listening) {
      state.returnToUser = () => {
        const current = window[key];
        if (current.restoreTo == null) return;
        if (current.scroller?.isConnected) {
          current.scroller.scrollTo({ top: current.restoreTo, behavior: 'instant' });
        }
        current.restoreTo = null;
        current.started = false;
        current.bottomSince = null;
        current.dirty = true;
      };
      const pause = event => {
        if (!event.isTrusted) return;
        const current = window[key];
        current.pausedUntil = Date.now() + 10000;
        // Once the user takes over, keep their current scroll position.
        current.restoreTo = null;
        current.started = false;
        current.bottomSince = null;
      };
      for (const event of ['wheel', 'pointerdown', 'keydown', 'touchstart']) {
        window.addEventListener(event, pause, { capture: true, passive: true });
      }
      state.listening = true;
    }
  }

  if (allowScroll && (!state.scroller?.isConnected || !state.scroller.getClientRects().length)) {
    state.scroller = null;
    for (const row of document.querySelectorAll(rowSelector)) {
      if (!row.getClientRects().length) continue;
      for (let node = row.parentElement; node && node !== document.body; node = node.parentElement) {
        if (node.clientHeight > 0 && node.scrollHeight > node.clientHeight + 2 && /auto|scroll|overlay/.test(getComputedStyle(node).overflowY)) {
          state.scroller = node;
          break;
        }
      }
      if (state.scroller) break;
    }
    if (state.scroller) {
      state.nextSweepAt = 0;
      state.started = false;
      state.bottomSince = null;
      state.restoreTo = null;
    }
  }

  const scroller = state.scroller;
  const sweepDue = now >= (state.nextSweepAt ?? 0) ||
    scroller?.scrollHeight > state.finishedHeight + 2;
  const moving = allowScroll && scroller?.isConnected && sweepDue && now >= (state.pausedUntil ?? 0);
  if (!moving && !state.dirty && state.roots.length) return false;
  // Capture the current slice before advancing. Virtual lists can recycle it on scroll.
  const chats = state.dirty || !state.roots.length ? readChats() : false;
  state.dirty = false;
  if (!moving) return chats;

  const bottom = scroller.scrollHeight - scroller.clientHeight;
  const position = scroller.scrollTop;
  if (state.restoreTo == null) state.restoreTo = position;
  if (!state.started) {
    state.started = true;
    if (position > 2) {
      scroller.scrollTo({ top: 0, behavior: 'instant' });
      state.dirty = true;
      return chats;
    }
  }
  if (position < bottom - 2) {
    state.bottomSince = null;
    scroller.scrollTo({ top: Math.min(bottom, position + Math.max(1, scroller.clientHeight * 0.75)), behavior: 'instant' });
    state.dirty = true;
  } else {
    // Scroll height alone can stay constant while a virtualized list swaps rows.
    const rows = scroller.querySelectorAll(rowSelector);
    const last = rows[rows.length - 1];
    const end = `${bottom}:${rows.length}:${last?.dataset.peerId ?? last?.dataset.peer ?? last?.getAttribute('href') ?? ''}`;
    if (end !== state.end || state.bottomSince == null) {
      state.end = end;
      state.bottomSince = now;
    } else if (now - state.bottomSince >= 4000) {
      // Unmounted rows can change without changing the scroll height or observed DOM.
      state.nextSweepAt = now + 60000;
      state.finishedHeight = scroller.scrollHeight;
      scroller.scrollTo({ top: state.restoreTo, behavior: 'instant' });
      state.restoreTo = null;
      state.started = false;
      state.bottomSince = null;
      state.dirty = true;
    }
  }
  return chats;
}
