((service) => {
  if (service === 'Telegram') {
    if (document.querySelector('#auth-pages:not(.hide)')?.getClientRects().length) return 'signed-out';
    if (!document.querySelector('#column-left .chatlist')) return null;
    const manager = window.appImManager;
    const root = manager?.rootScope ?? window.rootScope;
    const id = root?.myId ?? root?.myPeerId;
    return id ? String(id) : null;
  }
  if (service === 'ВКонтакте') {
    if (document.querySelector('input[type="password"], input[autocomplete="one-time-code"]')) return 'signed-out';
    const id = window.vk?.id;
    return id ? String(id) : null;
  }
  if (service !== 'Discord' || !/^\/channels\//.test(location.pathname)) return null;
  const chunks = window.webpackChunkdiscord_app;
  if (!chunks || chunks.push === Array.prototype.push) return null;
  let state = window.__agrMesIdentityStore;
  if (!state?.store && Date.now() >= (state?.retryAt ?? 0)) {
    state = window.__agrMesIdentityStore = { retryAt: Date.now() + 5000 };
    let modules;
    chunks.push([[`agr-mes-identity-${Date.now()}`], {}, runtime => { modules = runtime.c; }]);
    for (const module of Object.values(modules ?? {})) {
      const value = module?.exports;
      if (!value || typeof value !== 'object') continue;
      try {
        state.store = [value, ...Object.values(value)].find(store =>
          typeof store?.getCurrentUser === 'function' && typeof store.getUser === 'function');
      } catch { continue; }
      if (state.store) break;
    }
  }
  try { return state?.store?.getCurrentUser()?.id ?? null; }
  catch { return null; }
})
