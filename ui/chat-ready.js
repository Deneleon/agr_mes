(service, peer) => {
  const visible = node => node.getClientRects().length && getComputedStyle(node).visibility === 'visible';
  const has = selector => [...document.querySelectorAll(selector)].some(visible);
  if (service === 'Discord') {
    if (location.pathname !== peer || document.readyState === 'loading') return false;
    const search = '[class*="quickswitcher" i] input, input[class*="quickswitcher" i], [aria-label="Quick Switcher"] input';
    if (has(search)) return false;
    const channelId = peer.split('/').pop();
    const renderedChannel = node => {
      const declared = node.closest('[data-channel-id]')?.dataset.channelId;
      if (declared) return declared;
      const key = Object.keys(node).find(name => name.startsWith('__reactFiber$'));
      let fiber = key && node[key];
      for (let depth = 0; fiber && depth < 9; depth++, fiber = fiber.return) {
        const props = fiber.memoizedProps;
        const id = props?.channel?.id ?? props?.channelId;
        if (typeof id === 'string' && /^[1-9]\d{15,19}$/.test(id)) return id;
      }
      return null;
    };
    const lists = document.querySelectorAll('main [data-list-id="chat-messages"], [role="main"] [data-list-id="chat-messages"]');
    for (const list of lists) {
      if (!visible(list)) continue;
      const messages = [...list.querySelectorAll('[id^="chat-messages-"]')];
      if (messages.length) {
        if (messages.some(message => message.id.startsWith(`chat-messages-${channelId}-`))) return true;
        continue;
      }
      // A new DM has no message rows, so verify the mounted list or composer is bound to the channel.
      const panel = list.closest('main, [role="main"]');
      const listedChannel = renderedChannel(list);
      if (listedChannel && listedChannel !== channelId) continue;
      const composers = panel?.querySelectorAll('[contenteditable="true"][role="textbox"]') ?? [];
      if ([...composers].some(input => visible(input) && (renderedChannel(input) ?? listedChannel) === channelId)) return true;
    }
    return false;
  }
  if (service === 'Telegram') {
    if (document.readyState !== 'complete') return false;
    const chat = [...document.querySelectorAll('#column-center .chat.active')].find(visible);
    if (!chat || (chat.dataset.peerId && chat.dataset.peerId !== peer)) return false;
    return [...chat.querySelectorAll('.bubbles .bubbles-inner')].some(visible) &&
      ![...chat.querySelectorAll('.bubbles > .preloader, .bubbles > .preloader-container')].some(visible);
  }
  if (document.readyState === 'loading') return false;
  const path = location.pathname.replace(/\/$/, '');
  const query = new URLSearchParams(location.search);
  const target = path === '/im' || path === '/messenger' ? query.get('sel') ?? query.get('peer') :
    path.match(/^\/(?:write|im\/convo\/)(-?[1-9]\d*|c[1-9]\d*)$/)?.[1];
  const currentPeer = Number(target) > 2000000000 ? 'c' + (Number(target) - 2000000000) : target;
  if (currentPeer !== peer) return false;
  return !has('[class*="MessageList"] [class*="skeleton" i], [class*="Conversation"] [class*="skeleton" i]') &&
    has('.im-page--history, [class*="MessageList"], #im_editable, .im-chat-input [contenteditable], ' +
      '[contenteditable="true"][role="textbox"], [class*="Composer"] [contenteditable="true"]');
}
