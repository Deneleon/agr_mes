((target, phase, expectedUserId) => {
  if (location.origin !== 'https://discord.com' || !location.pathname.startsWith('/channels/')) return null;
  const dmRoute = /^\/channels\/@me\/([1-9]\d{15,19})$/;
  const snowflake = value => typeof value === 'string' && /^[1-9]\d{15,19}$/.test(value);
  const username = value => typeof value === 'string' && /^[a-z0-9_.]{2,32}$/i.test(value) ? value.toLowerCase() : null;
  const visible = node => Boolean(node?.getClientRects().length);
  const search = () => [...document.querySelectorAll('[class*="quickswitcher" i] input, input[class*="quickswitcher" i], [aria-label="Quick Switcher"] input')].find(visible);
  const reactProps = function* (node, limit) {
    const key = Object.keys(node).find(name => name.startsWith('__reactFiber$'));
    let fiber = key && node[key];
    for (let depth = 0; fiber && depth < limit; depth++, fiber = fiber.return) yield fiber.memoizedProps;
  };

  if (['route', 'capture-dm', 'confirm-dm', 'recipient'].includes(phase)) {
    const active = dmRoute.exec(location.pathname);
    const requested = phase === 'recipient' ? dmRoute.exec(target) : phase === 'route' ? null : active;
    if (phase !== 'route' && !requested || phase === 'capture-dm' && visible(search())) return null;

    let stores = window.__agrMesDiscordContactStores;
    if (!stores || (!stores.users || !stores.channels) && Date.now() >= stores.retryAt) {
      stores = { ...stores, retryAt: Date.now() + 5000 };
      window.__agrMesDiscordContactStores = stores;
      const chunks = window.webpackChunkdiscord_app;
      let modules;
      if (chunks && chunks.push !== Array.prototype.push) {
        try { chunks.push([[`agr-mes-contact-${Date.now()}`], {}, runtime => { modules = runtime.c; }]); } catch { }
      }
      for (const module of Object.values(modules ?? {})) {
        const exported = module?.exports;
        if (!exported || !['object', 'function'].includes(typeof exported)) continue;
        try {
          for (const store of [exported, ...Object.values(exported)]) {
            if (typeof store?.getUser === 'function' && typeof store.getCurrentUser === 'function') stores.users = store;
            if (typeof store?.getChannel === 'function' &&
                (typeof store.getDMFromUserId === 'function' || typeof store.getPrivateChannels === 'function' ||
                 typeof store.getMutablePrivateChannels === 'function')) stores.channels = store;
          }
        } catch { }
        if (stores.users && stores.channels) break;
      }
    }
    const recipientOf = (channel, routeId, user) => {
      if (channel?.id !== routeId || channel.type !== 1 || channel.recipients?.length !== 1) return null;
      const recipient = channel.recipients[0];
      const id = typeof recipient === 'string' ? recipient : recipient?.id;
      if (!snowflake(id)) return null;
      const stored = stores.users?.getUser(id);
      return { id, handle: (stored?.id === id && username(stored.username)) ||
        (user?.id === id && username(user.username)) || username(recipient?.username) };
    };
    const accepts = recipient => recipient && (expectedUserId ? recipient.id === expectedUserId : recipient.handle === target);
    const recipients = new Map();
    if (requested) {
      const channel = stores.channels?.getChannel(requested[1]);
      // A known group channel must never fall back to sidebar markup.
      if (channel && (channel.id !== requested[1] || channel.type !== 1)) return null;
      recipients.set(requested[1], recipientOf(channel, requested[1]));
    } else {
      const privateChannels = stores.channels?.getMutablePrivateChannels?.() ?? stores.channels?.getPrivateChannels?.();
      const entries = privateChannels instanceof Map ? privateChannels.values() : Object.values(privateChannels ?? {});
      for (const entry of entries) {
        const channel = snowflake(entry) ? stores.channels?.getChannel(entry) : entry;
        if (snowflake(channel?.id)) recipients.set(channel.id, recipientOf(channel, channel.id));
      }
      const channelId = expectedUserId && stores.channels?.getDMFromUserId?.(expectedUserId);
      if (snowflake(channelId)) {
        recipients.set(channelId, recipientOf(stores.channels.getChannel(channelId), channelId));
      }
    }
    // React state can supply the same typed channel data while the store is still loading.
    for (const link of document.querySelectorAll('a[href^="/channels/@me/"]')) {
      const match = dmRoute.exec(link.pathname);
      if (!match || requested && match[1] !== requested[1] || recipients.get(match[1])?.handle) continue;
      const stored = recipientOf(stores.channels?.getChannel(match[1]), match[1]);
      if (stored) recipients.set(match[1], stored);
      if (stored?.handle) continue;
      for (const props of reactProps(link, 14)) {
        const recipient = recipientOf(props?.channel, match[1], props?.user ?? props?.recipient);
        const known = recipients.get(match[1]);
        if (recipient && (!known || recipient.id === known.id)) {
          recipients.set(match[1], recipient);
          break;
        }
      }
    }
    if (requested) {
      const recipient = recipients.get(requested[1]);
      if (!recipient) return null;
      if (phase === 'recipient') return JSON.stringify({ Id: recipient.id, Handle: recipient.handle });
      if (phase === 'capture-dm' || accepts(recipient)) return requested[0];
      return null;
    }
    const matches = [...recipients].filter(([, recipient]) => accepts(recipient));
    return matches.length === 1 ? '/channels/@me/' + matches[0][0] : null;
  }

  const field = search();
  if (phase === 'search-state') return visible(field) ? 'open' : 'closed';
  if (phase === 'fill') {
    if (!visible(field)) {
      const control = document.querySelector('button[class*="searchBarComponent"], [class*="searchBar"] button');
      if (visible(control)) {
        control.click();
        return 'opening';
      }
      return 'waiting';
    }
    if (field.value !== '@' + target) {
      field.focus();
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value').set.call(field, '@' + target);
      field.dispatchEvent(new Event('input', { bubbles: true }));
    }
    return 'searching';
  }
  if (phase !== 'select' || !visible(field) || field.value.toLowerCase() !== '@' + target) return 'waiting';

  const dialog = field.closest('[role="dialog"]') ?? field.parentElement?.closest('[class*="quickswitcher" i]') ?? document;
  const matches = new Map();
  for (const node of dialog.querySelectorAll('[role="option"], [class*="result_"]')) {
    const row = node.closest('[role="option"]') ?? node;
    if (!visible(row)) continue;
    for (const props of reactProps(node, 8)) {
      const user = [props?.result?.record, props?.result?.user, props?.user].find(candidate =>
        snowflake(candidate?.id) && (expectedUserId ? candidate.id === expectedUserId : username(candidate.username) === target));
      if (user && !matches.has(user.id)) matches.set(user.id, row);
    }
  }
  if (matches.size !== 1) return 'waiting';
  const [[userId, row]] = matches;
  row.click();
  return userId;
})
