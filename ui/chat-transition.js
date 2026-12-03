(request, show) => {
  if (window !== window.top) return;
  const id = 'agrmes-chat-transition';
  if (!show) window.__agrMesClosedChatTransition = Math.max(request, window.__agrMesClosedChatTransition ?? 0);
  function update() {
    const current = document.getElementById(id);
    if (!show) {
      if (current?.dataset.request === String(request)) current.remove();
      return;
    }
    if (request <= (window.__agrMesClosedChatTransition ?? 0)) return;
    if (current) {
      current.dataset.request = String(Math.max(request, Number(current.dataset.request)));
      return;
    }
    const cover = document.createElement('div');
    cover.id = id;
    cover.dataset.request = String(request);
    cover.setAttribute('aria-hidden', 'true');
    const styles = {
      position: 'fixed', inset: '0', 'z-index': '2147483647',
      'backdrop-filter': 'blur(16px)', background: 'rgba(39, 39, 43, 0.16)',
      'pointer-events': 'auto', 'touch-action': 'none', cursor: 'wait'
    };
    for (const [name, value] of Object.entries(styles)) cover.style.setProperty(name, value, 'important');
    document.documentElement.append(cover);
  }
  if (document.documentElement) update();
  else if (show) {
    const observer = new MutationObserver(() => {
      if (!document.documentElement) return;
      observer.disconnect();
      update();
    });
    observer.observe(document, { childList: true });
  }
}
