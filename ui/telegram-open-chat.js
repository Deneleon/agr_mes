(peer, open) => {
  if (location.origin !== 'https://web.telegram.org' || location.pathname !== '/k/') return false;
  const manager = window.appImManager;
  const isOpen = () => String(manager?.chat?.peerId ?? '') === peer ||
    [...document.querySelectorAll('#column-center .chat.active[data-peer-id], #column-center .topbar [data-peer-id]')]
      .some(node => node.dataset.peerId === peer && node.getClientRects().length);
  if (!open || isOpen()) return isOpen();

  if (typeof manager?.setPeer === 'function') {
    try {
      Promise.resolve(manager.setPeer({ peerId: Number(peer) })).catch(() => {});
      return true;
    } catch { /* Try the chat row if the client handler is unavailable. */ }
  }
  const row = [...document.querySelectorAll('#column-left .chatlist a[data-peer-id], #column-left .chatlist .chatlist-chat[data-peer-id]')]
    .find(node => node.dataset.peerId === peer && node.getClientRects().length);
  if (!row) return false;
  row.click();
  return true;
}
