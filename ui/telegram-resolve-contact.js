((handle, request) => {
  if (location.origin !== 'https://web.telegram.org' || location.pathname !== '/k/') return null;
  const manager = window.appImManager;
  const matches = user => user?._ === 'user' &&
    [user.username, ...(user.usernames ?? []).filter(item => item.pFlags?.active).map(item => item.username)]
      .some(value => value?.toLowerCase() === handle);
  const users = manager?.managers?.appUsersManager;
  if (typeof users?.resolveUsername !== 'function') return null;
  if (window.__agrMesTelegramContact?.request !== request) {
    const lookup = { request, result: null };
    window.__agrMesTelegramContact = lookup;
    Promise.resolve().then(() => users.resolveUsername(handle)).then(
      user => { lookup.result = matches(user) && /^[1-9]\d{0,15}$/.test(String(user.id)) ? String(user.id) : 'not-found'; },
      error => { lookup.result = ['USERNAME_NOT_OCCUPIED', 'USERNAME_INVALID'].includes(error?.type) ? 'not-found' : 'unavailable'; }
    );
  }
  return window.__agrMesTelegramContact.result;
})
