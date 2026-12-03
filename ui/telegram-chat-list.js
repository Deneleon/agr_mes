(() => {
  const compact = (node, excluded = '') => {
    if (!node) return '';
    const copy = node.cloneNode(true);
    if (excluded) copy.querySelectorAll(excluded).forEach(part => part.remove());
    return copy.textContent.replace(/\p{Co}|\uFFFC|\uFFFD/gu, '').replace(/\s+/g, ' ').trim();
  };
  const results = [];
  const seen = new Set();
  const now = new Date();
  const messageLookups = window.__agrMesTelegramMessageLookups ??= new WeakMap();
  const proxy = window.apiManagerProxy;
  const managers = window.appDialogsManager?.managers ?? window.appImManager?.managers;
  const serverDates = window.__agrMesTelegramServerDates ??= new Map();
  const pendingLookups = [];
  const hasTextSignature = message => message?.fromId && typeof message.message === 'string' &&
    message.message.trim() && message.message.length <= 4000 && !message.media;
  const storedMessage = (row, peer, signature) => {
    let lookup = messageLookups.get(row);
    if (!lookup || lookup.signature !== signature || (!lookup.pending && now.getTime() - lookup.started > 2000)) {
      const previous = lookup?.signature === signature ? lookup.message : null;
      lookup = { signature, started: now.getTime(), pending: true, message: previous };
      messageLookups.set(row, lookup);
      const request = lookup;
      pendingLookups.push(Promise.resolve().then(() => managers?.appMessagesManager?.getDialogOnly?.(Number(peer))).then(dialog => {
        const mid = dialog?.top_message;
        request.message = (dialog?.topMessage?.mid === mid ? dialog?.topMessage : null) ??
          (mid && proxy?.getMessageByPeer?.(Number(peer), mid)) ?? null;
        const message = request.message;
        if (proxy?.getPeer?.(Number(peer))?._ === 'chat' && hasTextSignature(message) &&
            Number.isSafeInteger(message.id) && message.id > 0 && messageLookups.get(row) === request) {
          return { peer, id: message.id };
        }
      }).catch(() => null).finally(() => { request.pending = false; }));
    }
    return lookup;
  };
  const sentTime = (time, label) => {
    const dateTime = time?.getAttribute('datetime') ?? '';
    if (dateTime.includes('T')) {
      const parsed = Date.parse(dateTime);
      if (Number.isFinite(parsed)) return parsed;
    }
    // Web K's date label can retain the original Date in its localization layer.
    const date = window.I18n?.weakMap?.get(time?.firstElementChild)?.date;
    if (date instanceof Date && Number.isFinite(date.getTime())) return date.getTime();

    // Web K displays a clock without a date for today's messages.
    const clock = /^(\d{1,2}):([0-5]\d)(?:\s*([ap]m))?$/i.exec(label.replace(/\p{Cf}/gu, ''));
    if (!clock) return 0;
    let hours = Number(clock[1]);
    if (clock[3]) {
      if (hours < 1 || hours > 12) return 0;
      hours = hours % 12 + (clock[3].toLowerCase() === 'pm' ? 12 : 0);
    }
    if (hours > 23) return 0;
    const today = new Date(now);
    today.setHours(hours, Number(clock[2]), 0, 0);
    return today.getTime() <= now.getTime() ? today.getTime() : 0;
  };
  const chatKind = (peer, chat) => {
    if (!peer.startsWith('-')) return 'direct';
    if (chat?._ === 'chat' || chat?.pFlags?.megagroup || chat?.pFlags?.gigagroup) return 'group';
    if (chat?._ === 'channel' && chat.pFlags?.broadcast) return 'channel';
    return null;
  };
  const unreadCount = row => {
    const badges = row.querySelectorAll('.dialog-subtitle-badge-unread, .dialog-subtitle-badge-mention, .dialog-subtitle-badge-gram, .avatar-badge.unread, .badge-unread, .dialog-subtitle-badge.unread');
    let count = 0;
    for (const badge of badges) {
      if (badge.closest('[hidden], [aria-hidden="true"], .is-held-in-place') || !badge.getClientRects().length) continue;
      const text = compact(badge);
      if (text === '0') continue;
      count = Math.max(count, /^[1-9]\d{0,8}\+?$/.test(text) ? Number.parseInt(text, 10) : 1);
    }
    if (badges.length) return count;
    // Older layouts use the same generic class for several different badges.
    for (const badge of row.querySelectorAll('.dialog-subtitle-badge:not(.tgico-chatspinned)')) {
      if (badge.closest('[hidden], [aria-hidden="true"]') || !badge.getClientRects().length) continue;
      const text = compact(badge);
      if (/^[1-9]\d{0,8}$/.test(text)) count = Math.max(count, Number(text));
    }
    return count;
  };
  for (const row of document.querySelectorAll('#column-left .chatlist .rp[data-peer-id], #column-left .chatlist .chatlist-chat[data-peer-id], #column-left a[href^="#"][data-peer-id]')) {
    const peer = row.dataset.peerId;
    const title = row.querySelector('.dialog-title .peer-title, .dialog-title .user-title, .dialog-title-row .peer-title') ?? row.querySelector('.dialog-title');
    if (!/^-?[1-9]\d{0,15}$/.test(peer) || !title || seen.has(peer) || !row.getClientRects().length) continue;
    seen.add(peer);
    const unread = unreadCount(row);
    const time = unread ? (row.querySelector('.message-time') ?? row.querySelector('time, .dialog-time, .dialog-time-pill')) : null;
    const sentLabel = compact(time, '[class*="tgico-"], svg');
    const preview = row.querySelector('.dialog-subtitle-message, .dialog-last-message, .dialog-subtitle > .message') ?? row.querySelector('.dialog-subtitle');
    const previewText = unread ? compact(preview, '.dialog-subtitle-badge, .badge-unread, [class*="tgico-"], svg') : '';
    const sharedChat = peer.startsWith('-') ? peer : null;
    const stored = unread && sharedChat ? storedMessage(row, peer, JSON.stringify([peer, unread, sentLabel, previewText])) : null;
    const message = stored?.message;
    const messageId = Number.isSafeInteger(message?.id) && message.id > 0 ? String(message.id) : null;
    const exactTime = Number.isSafeInteger(message?.date) && message.date > 0 ? message.date * 1000 : 0;
    // Web K's synchronous getter reads the peer already mirrored into the page.
    const chat = sharedChat && proxy?.getPeer?.(Number(peer));
    const serverDate = serverDates.get(peer);
    const signatureTime = chat?._ === 'channel' ? exactTime :
      serverDate?.id === message?.id ? serverDate?.date : null;
    const groupingPending = Boolean(sharedChat && (!messageId ||
      (chat?._ !== 'channel' && chat?._ !== 'chat') ||
      (chat._ === 'chat' && hasTextSignature(message) && !signatureTime)));
    const author = message?.fromId;
    const body = message?.message;
    results.push({
      Peer: peer,
      Kind: chatKind(peer, chat),
      Title: unread ? compact(title, '.dialog-title-details, .dialog-time, time, [class*="tgico-"], svg') : '',
      Text: previewText,
      SentLabel: sentLabel,
      LastMessageTime: exactTime || sentTime(time, sentLabel),
      LastMessageId: messageId,
      SharedChat: sharedChat,
      SharedMessageId: chat?._ === 'channel' ? messageId : null,
      MessageSignature: signatureTime && hasTextSignature(message) ? JSON.stringify([author, signatureTime, body]) : null,
      GroupingPending: groupingPending,
      Unread: unread,
    });
  }
  if (pendingLookups.length) {
    void Promise.all(pendingLookups).then(async matches => {
      const requested = new Map();
      for (const match of matches) {
        if (!match) continue;
        const previous = serverDates.get(match.peer);
        if (previous?.id === match.id && (previous.pending || previous.date || Date.now() < previous.retryAt)) continue;
        const entry = { id: match.id, pending: true };
        requested.set(match.peer, entry);
        serverDates.set(match.peer, entry);
      }
      if (!requested.size) return;
      // Basic groups have account-local message IDs. Ask once per message for the
      // original date because Web K adjusts cached dates using each session's clock.
      try {
        const id = [...requested.values()].map(entry => ({ _: 'inputMessageID', id: entry.id }));
        const result = await managers?.apiManager?.invokeApi?.('messages.getMessages', { id }, { noErrorBox: true });
        for (const message of result?.messages ?? []) {
          if (message.peer_id?._ !== 'peerChat') continue;
          const entry = requested.get(String(-message.peer_id.chat_id));
          if (entry?.id === message.id && Number.isSafeInteger(message.date) && message.date > 0) {
            entry.date = message.date * 1000;
          }
        }
      } catch {
        // The current preview remains usable if Telegram is offline.
      } finally {
        for (const entry of requested.values()) {
          entry.pending = false;
          entry.retryAt = Date.now() + 30_000;
        }
      }
    });
  }
  return results.length ? results : null;
})();
