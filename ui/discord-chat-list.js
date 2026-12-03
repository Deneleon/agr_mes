(() => {
  const chats = [];
  const seen = new Set();
  const dmRowsByName = new Map();
  const compact = (node, max) => (node?.textContent ?? '').replace(/\s+/g, ' ').trim().slice(0, max);
  const badgeCount = node => {
    const count = compact(node, 10);
    return /^[1-9]\d{0,7}\+?$/.test(count) ? Number.parseInt(count, 10) : 0;
  };
  const dmBadges = new Map();
  const dmStrip = document.querySelector('#guild-list-unread-dms');
  const rememberDmBadge = label => {
    const match = label.trim().match(/^(.+?)\s*,\s*([1-9]\d{0,7})\+?\s+(?:unread messages?|непрочитанн\p{L}* сообщени\p{L}*)$/iu);
    if (!match) return;
    const name = match[1].trim();
    const count = Number(match[2]);
    dmBadges.set(name, Math.max(dmBadges.get(name) ?? 0, count));
  };
  if (dmStrip) {
    for (const node of dmStrip.querySelectorAll('[aria-label]')) rememberDmBadge(node.getAttribute('aria-label') ?? '');
    const labels = document.createTreeWalker(dmStrip, NodeFilter.SHOW_TEXT);
    while (labels.nextNode()) rememberDmBadge(labels.currentNode.nodeValue ?? '');
  }
  // Reuse Discord's loaded read-state store when it is accessible. The sidebar remains a fallback.
  let readState = window.__agrMesDiscordReadState;
  if (!readState && Date.now() >= (window.__agrMesDiscordStoreRetry ?? 0)) {
    window.__agrMesDiscordStoreRetry = Date.now() + 15000;
    const chunks = window.webpackChunkdiscord_app;
    if (chunks && chunks.push !== Array.prototype.push) {
      let modules;
      try { chunks.push([[`agr-mes-${Date.now()}`], {}, runtime => { modules = runtime.c; }]); } catch { }
      for (const module of Object.values(modules ?? {})) {
        const exported = module?.exports;
        if (!exported || (typeof exported !== 'object' && typeof exported !== 'function')) continue;
        try {
          for (const candidate of [exported, ...Object.values(exported)]) {
            if (typeof candidate?.lastMessageId === 'function' && typeof candidate.hasUnread === 'function' &&
              typeof candidate.getUnreadCount === 'function') {
              readState = window.__agrMesDiscordReadState = candidate;
              break;
            }
          }
        } catch { }
        if (readState) break;
      }
    }
  }
  const serverList = document.querySelector('[data-list-id="guildsnav"]');
  const serverBadges = new Set();
  for (const icon of serverList?.querySelectorAll('[data-list-item-id^="guildsnav___"]') ?? []) {
    if (!/^guildsnav___[1-9]\d{15,19}$/.test(icon.dataset.listItemId)) continue;
    const folder = icon.matches('[aria-expanded]') ? icon : icon.querySelector('[class*="folderButton"][aria-expanded]');
    if (folder && folder.getAttribute('aria-expanded') !== 'false') continue;
    const item = icon.closest('[class*="listItem_"]') ?? icon;
    const badge = item.querySelector('[class*="lowerBadge"] [class*="numberBadge"], [class*="mentionsBadge"]');
    if (badge) serverBadges.add(badge);
  }
  const links = document.querySelectorAll('a[href^="/channels/@me/"], nav a[href^="/channels/"], [role="navigation"] a[href^="/channels/"], #channels a[href^="/channels/"]');
  for (const link of links) {
    const route = link.pathname.match(/^\/channels\/(@me|[1-9]\d{15,19})\/([1-9]\d{15,19})$/);
    if (!route || seen.has(route[0]) || link.closest('main, [role="main"]')) continue;
    const direct = route[1] === '@me';
    const container = link.closest('li, [role="listitem"], [class*="dm__"], [class*="channel__"], [class*="containerDefault__"]');
    const row = container && container.querySelectorAll('a[href^="/channels/"]').length <= 1 ? container : link;
    const hasUnreadClass = element => [...element.classList].some(name => /^unread(?:[A-Z][A-Za-z]*)?(?:_|-)/.test(name));
    const badge = row.querySelector('[class*="numberBadge"], [data-testid="mention-count"]');
    const hasUnread = row.dataset.unread === 'true' || link.dataset.unread === 'true' || hasUnreadClass(row) || hasUnreadClass(link) ||
      [...row.querySelectorAll('[class*="unread"], [data-unread="true"]')].some(marker => marker.dataset.unread === 'true' || hasUnreadClass(marker)) ||
      [row, link, ...row.querySelectorAll('[aria-label]')].some(node => /\bunread\b|не\s*прочитан/i.test(node.getAttribute('aria-label') ?? ''));
    let unread = badgeCount(badge) || Number(hasUnread);
    let lastMessageId = null;
    let lastMessageTime = 0;
    if (readState) {
      try {
        const id = readState.lastMessageId(route[2]);
        if (typeof id === 'string' && /^[1-9]\d{15,19}$/.test(id)) {
          lastMessageId = id;
          lastMessageTime = Number((BigInt(id) >> 22n) + 1420070400000n);
          unread = readState.hasUnread(route[2]) ? Math.max(1, readState.getUnreadCount(route[2]) || 0) : 0;
        }
      } catch { }
    }
    const title = link.querySelector(direct
      ? '[data-testid="channel-name"], [class*="username_"], [class*="name_"] [class*="overflow_"], [class*="name_"]'
      : '[class*="name__"], [class*="overflow__"], [data-testid="channel-name"]');
    const name = compact(title, 100) || (link.getAttribute('aria-label') ?? row.getAttribute('aria-label') ?? '').trim().slice(0, 100);
    const preview = row.querySelector('[class*="messagePreview"], [class*="lastMessage"], [data-testid="message-preview"]');
    seen.add(route[0]);
    const chat = {
      Peer: route[0],
      Kind: direct ? 'direct' : 'server',
      Title: unread ? (name || (direct ? 'Личное сообщение Discord' : 'Канал Discord')) : '',
      Text: unread ? compact(preview) : '',
      Unread: unread,
      LastMessageId: lastMessageId,
      LastMessageTime: lastMessageTime,
      SharedChat: route[0],
      SharedMessageId: lastMessageId,
    };
    chats.push(chat);
    if (direct && name) dmRowsByName.set(name, dmRowsByName.has(name) ? null : chat);
  }
  // Discord places the actual DM counters in the server rail. Match those labels only to a unique DM.
  for (const [name, count] of dmBadges) {
    const chat = dmRowsByName.get(name);
    if (!chat) continue;
    chat.Unread = Math.max(chat.Unread, count);
    chat.Title = name;
  }
  return { Chats: chats, ServerMentions: [...serverBadges].reduce((total, badge) => total + badgeCount(badge), 0) };
})();
