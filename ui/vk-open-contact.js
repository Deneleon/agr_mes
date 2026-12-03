(handle => {
  const host = location.hostname;
  const profile = '/' + handle;
  const onShortLink = host === 'vk.me' && location.pathname.replace(/\/$/, '').toLowerCase() === profile;
  const onProfile = /^(?:www\.)?vk\.(?:com|ru)$/.test(host) &&
    location.pathname.replace(/\/$/, '').toLowerCase() === profile;
  if (!onShortLink && !onProfile) return null;

  const visible = node => Boolean(node.getClientRects().length);
  const peers = new Set();
  const action = /^(?:написать(?: сообщение)?|сообщение|message|write message|send message)$/i;
  for (const link of document.querySelectorAll('main a[href], #page_body a[href], main button[data-peer-id], #page_body button[data-peer-id]')) {
    if (!visible(link) || !action.test((link.getAttribute('aria-label') || link.textContent).trim())) continue;
    const declaredPeer = link.dataset.peerId;
    if (/^[1-9]\d{0,9}$/.test(declaredPeer ?? '') && Number(declaredPeer) < 2000000000) peers.add(declaredPeer);
    if (!/^(?:www\.)?vk\.(?:com|ru)$/.test(link.hostname) || link.protocol !== 'https:') continue;
    const params = new URL(link.href).searchParams;
    const peer = link.pathname.match(/^\/(?:write|im\/convo\/)([1-9]\d{0,9})\/?$/)?.[1] ??
      (/^\/(?:im|messenger)\/?$/.test(link.pathname) ? params.get('sel') ?? params.get('peer') : null);
    if (/^[1-9]\d{0,9}$/.test(peer ?? '') && Number(peer) < 2000000000) peers.add(peer);
  }
  if (peers.size === 1) return [...peers][0];
  return null;
})
