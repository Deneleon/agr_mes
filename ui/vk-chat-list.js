(() => {
  const rowSelector = '[data-testid="vkme_convo_list_item"][data-peer-id], ._im_dialog, [data-testid="conversation-list-item"], [class*="ConversationListItem__root"], [class*="ConversationListItem_root"]';
  const rows = document.querySelectorAll(
    `${rowSelector}, a[href*="/im?sel="], a[href*="/im?peer="]`,
  );
  const compact = (node, max) => (node?.textContent ?? '').replace(/\s+/g, ' ').trim().slice(0, max);
  const titleSelector = 'h1, h2, h3, h4, [role="heading"], .ConvoListItem__title, .im-dialog--name, ._im_dialog_link, [data-testid="conversation-title"], [class*="ConversationListItem"][class*="title"]';
  const conversationTitle = row => {
    const headerName = row.querySelector('.ConvoListItem__header span[title]');
    const name = compact(headerName, 100) || (headerName?.getAttribute('title') ?? '').trim().slice(0, 100);
    if (name) return name;
    for (const candidate of row.querySelectorAll(titleSelector)) {
      const text = compact(candidate, 100);
      if (text) return text;
    }
    return '';
  };
  const timeSelector = 'time, .ConvoListItem__date, .ConvoListItem__time, .ConvoListItem__timestamp, .im-dialog--date, [data-testid="conversation-timestamp"]';
  const relativeTime = /^(\d+)\s*(мин(?:ут[аы]?)?|ч(?:ас(?:а|ов)?)?|д(?:ень|ня|ней)?)(?:\s*назад)?(?=\s|\d|$)/iu;
  const previewText = (preview, time) => {
    if (!preview) return '';
    const copy = preview.cloneNode(true);
    const dates = copy.querySelectorAll(timeSelector);
    dates.forEach(date => date.remove());
    const text = compact(copy);
    const clock = /^(?:[·•.]\s*)*(\d+)\s*([мчд])/iu.exec(compact(time));
    const suffix = /(\d+)\s+(минут[аы]?|час(?:а|ов)?|день|дня|дней)\s+назад$/iu.exec(text);
    if (clock && suffix && clock[1] === suffix[1] &&
        clock[2].toLowerCase() === suffix[2][0].toLowerCase()) {
      const body = text.slice(0, suffix.index);
      // VK can append the expanded accessibility label directly after the message.
      if (/[^\s\d]$/.test(body) || (dates.length && /[·•]\s*$/.test(body))) {
        return body.replace(/\s*[·•]?\s*$/, '');
      }
    }
    return dates.length ? text.replace(/\s*[·•]\s*$/, '') : text;
  };
  const exactTime = value => {
    if (/^\d{10}(?:\d{3})?$/.test(value)) return Number(value) * (value.length === 10 ? 1000 : 1);
    return /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/.test(value) ? Date.parse(value) || 0 : 0;
  };
  const now = Date.now();
  const messageTime = time => {
    if (!time) return { sentAt: 0, label: '', precise: false };
    const source = time.matches('time') ? time : time.querySelector('time') ?? time;
    const dateTime = source.getAttribute('datetime') ?? '';
    const metadata = [dateTime, source.dataset.timestamp, time.dataset.timestamp, source.title, time.title];
    for (const value of metadata) {
      const sentAt = exactTime(value ?? '');
      if (sentAt > 0 && sentAt <= now + 60000) {
        const precise = /^\d+$/.test(value) || /T\d\d:\d\d:\d\d/.test(value);
        return { sentAt, label: '', precise };
      }
    }

    const text = compact(time).replace(/^(?:[·•.]\s*)+/, '');
    const clock = /^(\d{1,2}):([0-5]\d)(?=\s|$)/.exec(text);
    if (clock && Number(clock[1]) < 24) {
      const date = new Date(now);
      date.setHours(Number(clock[1]), Number(clock[2]), 0, 0);
      if (date.getTime() <= now) return { sentAt: date.getTime(), label: '', precise: false };
    }
    const relative = relativeTime.exec(text);
    if (relative) {
      const unit = { м: 60000, ч: 3600000, д: 86400000 }[relative[2][0].toLowerCase()];
      const elapsed = Number(relative[1]) * unit;
      if (elapsed < now) {
        // A relative label only gives an estimate. Keep it out of sorting and message signatures.
        const estimate = new Date(Math.floor((now - elapsed) / unit) * unit);
        return { sentAt: 0, label: '≈' + estimate.toISOString(), precise: false };
      }
    }
    return { sentAt: 0, label: text.slice(0, 48), precise: false };
  };
  const peerFor = row => {
    const link = row.matches('a[href]') ? row : row.querySelector('a[href*="/im?"]');
    const url = link ? new URL(link.href, location.href) : null;
    if (url && (url.origin !== location.origin || !/^\/im\/?$/.test(url.pathname))) return null;
    const peer = url?.searchParams.get('sel') ?? url?.searchParams.get('peer') ?? row.dataset.peerId ?? row.dataset.peer;
    return /^\d{10}$/.test(peer ?? '') && Number(peer) > 2000000000 ? `c${Number(peer) - 2000000000}` : peer;
  };
  const channelPeers = new Set();
  for (const tab of document.querySelectorAll('[role="tab"], [id^="folders__"][id$="_label"]')) {
    if (!/^(?:Каналы|Channels)(?:\s|\d|$)/iu.test(compact(tab, 40))) continue;
    const label = tab.closest('[role="tab"]') ?? tab;
    const panelId = label.getAttribute('aria-controls') || tab.getAttribute('aria-controls') || tab.id.replace(/_label$/, '');
    const panel = document.getElementById(panelId) ?? (tab.id && document.querySelector(`[aria-labelledby~="${CSS.escape(tab.id)}"]`));
    if (!panel?.matches('[role="tabpanel"], [role="list"]')) continue;
    for (const element of panel.querySelectorAll(`${rowSelector}, a[href*="/im?sel="], a[href*="/im?peer="]`)) {
      channelPeers.add(peerFor(element.closest(rowSelector) ?? element));
    }
  }
  const chats = new Map();
  for (const element of rows) {
    const row = element.closest(rowSelector) ?? element;
    const peer = peerFor(row);
    if (!/^(?:-?[1-9]\d{0,15}|c[1-9]\d{0,15})$/.test(peer ?? '') || chats.has(peer)) continue;
    const badge = row.querySelector('.UnreadCounter, ._im_dialog_unread, .im-dialog--unread, [data-testid="unread-count"], [class*="ConversationListItem"][class*="unreadCount"]');
    const count = compact(badge, 12);
    const hasUnread = row.matches('.im-dialog_unread, ._im_dialog_unread, [data-unread="true"], [class*="ConversationListItem"][class*="unread"]') ||
      Boolean(badge && !badge.hidden && badge.getAttribute('aria-hidden') !== 'true' && count !== '0');
    const unread = /^[1-9]\d{0,8}$/.test(count) ? Number(count) : Number(hasUnread);
    const preview = row.querySelector('.ConvoListItem__message, .ConvoListItem__text, .ConvoListItem__subtitle, ._im_dialog_message, .im-dialog--text, [data-testid="conversation-preview"], [class*="ConversationListItem"][class*="preview"]');
    const time = unread ? row.querySelector(timeSelector) : null;
    const channel = channelPeers.has(peer) || row.matches('[data-peer-type="channel"], [data-conversation-type="channel"], .ConvoListItem--channel');
    const conversationUuid = row.dataset.conversationUuid ?? row.dataset.chatUuid;
    const sharedChat = /^[a-f\d]{8}(?:-[a-f\d]{4}){3}-[a-f\d]{12}$/i.test(conversationUuid ?? '') ? conversationUuid.toLowerCase() :
      channel && /^-[1-9]\d{0,15}$/.test(peer) ? peer : null;
    const message = row.querySelector('[data-conversation-message-id]');
    const conversationMessageId = row.dataset.conversationMessageId ?? message?.dataset.conversationMessageId;
    const { sentAt, label, precise } = messageTime(time);
    const author = message?.dataset.senderId ?? preview?.dataset.senderId;
    const body = previewText(preview, time);
    chats.set(peer, {
      Peer: peer,
      Kind: channel
        ? 'channel'
        : /^[1-9]\d{0,9}$/.test(peer) && Number(peer) < 2000000000 ? 'direct' : null,
      Title: unread ? conversationTitle(row) : '',
      Text: unread ? body : '',
      LastMessageTime: sentAt,
      SharedChat: sharedChat,
      SharedMessageId: sharedChat && /^[1-9]\d{0,15}$/.test(conversationMessageId ?? '') ? conversationMessageId : null,
      MessageSignature: sharedChat && precise && /^-?[1-9]\d{0,15}$/.test(author ?? '') && body && body.length <= 4000 && !body.endsWith('…')
        ? JSON.stringify([author, sentAt, body]) : null,
      SentLabel: label,
      Unread: unread,
    });
  }
  return chats.size ? [...chats.values()] : null;
})();
