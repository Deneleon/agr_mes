(service => {
  if (service === 'Telegram') {
    const manager = window.appImManager;
    const active = [...document.querySelectorAll('#column-center .chat.active')]
      .find(node => node.getClientRects().length && getComputedStyle(node).visibility === 'visible');
    if (!active) return null;
    const shown = active.dataset.peerId || active.querySelector('.topbar [data-peer-id]')?.dataset.peerId;
    const current = String(manager?.chat?.peerId ?? '');
    if (shown && current && shown !== current) return null;
    const peer = shown || current;
    if (!/^[1-9]\d{0,15}$/.test(peer)) return null;

    const previous = window.__agrMesActiveTelegram;
    if (previous?.peer !== peer || (!previous.pending && Date.now() >= previous.retryAt)) {
      const activeUser = { peer, handles: previous?.peer === peer ? previous.handles : [], pending: true };
      window.__agrMesActiveTelegram = activeUser;
      const users = manager?.managers?.appUsersManager ?? window.appUsersManager;
      Promise.resolve().then(() => users?.getUser?.(Number(peer))).then(user => {
        if (user?._ !== 'user' || String(user.id) !== peer) return;
        activeUser.handles = [user.username, ...(user.usernames ?? []).filter(item => item.pFlags?.active).map(item => item.username)]
          .filter(Boolean).map(name => '@' + name.toLowerCase());
        activeUser.retryAt = Date.now() + 30_000;
      }).catch(() => {}).finally(() => {
        activeUser.pending = false;
        activeUser.retryAt ??= Date.now() + 1000;
      });
    }
    const { handles } = window.__agrMesActiveTelegram;
    return JSON.stringify({ peer, handles });
  }

  const handles = new Set();
  for (const link of document.querySelectorAll('.im-page--header a[href], .im-page--title a[href], [data-testid="conversation-header"] a[href]')) {
    if (link.origin !== location.origin || !link.getClientRects().length) continue;
    const handle = link.pathname.match(/^\/([a-z][a-z0-9_.]{1,63})\/?$/i)?.[1];
    if (handle) handles.add('@' + handle.toLowerCase());
  }
  return handles.size === 1 ? [...handles][0] : null;
})
