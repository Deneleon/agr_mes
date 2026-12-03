const host = window.chrome.webview;
const accounts = document.querySelector('#accounts');
const activity = document.querySelector('#activity');
const empty = document.querySelector('#empty');
const chatOpenStatus = document.querySelector('#chat-open-status');
const moreActivity = document.querySelector('#more-activity');
const hiddenChatList = document.querySelector('#hidden-chats');
const hiddenChatEmpty = document.querySelector('#hidden-chats-empty');
const hideSenders = document.querySelector('#hide-senders');
const followClient = document.querySelector('#follow-client');
const form = document.querySelector('#add-account');
const error = document.querySelector('#error');
const themeButtons = document.querySelectorAll('.themes button');
const serviceIcons = new Map([['Telegram', 'telegram'], ['ВКонтакте', 'vk'], ['Discord', 'discord']]);
const categoryLabels = new Map([
  ['Telegram', {direct: 'Личные сообщения', group: 'Группы', channel: 'Каналы', unknown: 'Без категории'}],
  ['ВКонтакте', {direct: 'Личные сообщения', channel: 'Каналы', unknown: 'Без категории'}],
  ['Discord', {direct: 'Личные сообщения', server: 'Серверы', unknown: 'Без категории'}],
]);
const filterKey = 'inbox-hidden-categories';
const hiddenCategories = new Set();
try {
  const saved = JSON.parse(localStorage.getItem(filterKey));
  if (Array.isArray(saved)) saved.forEach(key => hiddenCategories.add(key));
} catch { /* Default to showing everything if the saved value is invalid. */ }
const hiddenChats = new Map();
const accountColorKey = 'account-colors';
const defaultAccountColor = '#b1aa9c';
const accountPalette = [
  ['Красный', '#d34f52'], ['Розовый', '#c34d86'], ['Фуксия', '#ad56ac'],
  ['Фиолетовый', '#9366cc'], ['Индиго', '#687bd0'], ['Синий', '#357fc0'],
  ['Голубой', '#25849c'], ['Бирюзовый', '#23856e'], ['Зелёный', '#458447'],
  ['Оливковый', '#6c802b'], ['Золотой', '#a27816'], ['Оранжевый', '#bc682b'],
];
const accountColors = new Map();
try {
  const saved = JSON.parse(localStorage.getItem(accountColorKey));
  for (const [id, color] of Object.entries(saved ?? {})) {
    if (/^#[\da-f]{6}$/i.test(color)) accountColors.set(id, color);
  }
} catch { /* Use default colors if the saved value is invalid. */ }
let latestActivity = [];
let selectedAccountId;
let inboxRowSources = new Map();
let hiddenChatFocus;
const inboxPageSize = 100;
let inboxVisible = inboxPageSize;
moreActivity.addEventListener('click', () => {
  inboxVisible += inboxPageSize;
  renderActivity();
});

hideSenders.addEventListener('change', () => activity.classList.toggle('show-hide-actions', hideSenders.checked));

const filterPanel = document.querySelector('#inbox-filters');
for (const [service, categories] of categoryLabels) {
  const group = document.createElement('fieldset');
  const legend = document.createElement('legend');
  legend.textContent = service;
  group.append(legend);
  for (const [kind, caption] of Object.entries(categories)) {
    const key = `${service}:${kind}`;
    const label = document.createElement('label');
    const input = document.createElement('input');
    input.type = 'checkbox';
    input.checked = !hiddenCategories.has(key);
    input.addEventListener('change', () => {
      if (input.checked) hiddenCategories.delete(key);
      else hiddenCategories.add(key);
      localStorage.setItem(filterKey, JSON.stringify([...hiddenCategories]));
      renderActivity();
    });
    label.append(input, caption);
    group.append(label);
  }
  filterPanel.append(group);
}

function makeRow(title, detail, action, id, current, extra, service) {
  const item = document.createElement('li');
  const button = document.createElement('button');
  button.type = 'button';
  button.className = action === 'open-event' ? 'row event' : 'row';
  button.dataset.id = id;
  if (current) button.setAttribute('aria-current', 'true');
  const heading = document.createElement('strong');
  heading.textContent = title;
  const metadata = document.createElement('span');
  metadata.className = 'row-detail';
  metadata.textContent = detail;
  const content = document.createElement('span');
  content.append(heading, metadata);
  const icon = serviceIcons.get(service);
  if (icon) {
    button.classList.add('account-row');
    const mark = document.createElement('span');
    mark.className = `service-icon ${icon}`;
    mark.setAttribute('aria-hidden', 'true');
    button.append(mark);
  }
  button.append(content);
  if (extra) {
    const preview = document.createElement('span');
    preview.className = 'row-preview';
    preview.textContent = extra;
    content.append(preview);
  }
  if (action === 'open-event') {
    let expandTimer;
    const expand = () => {
      if (!button.querySelector('.row-preview')) return;
      clearTimeout(expandTimer);
      expandTimer = setTimeout(() => button.classList.add('preview-expanded'), 650);
    };
    const collapse = () => {
      clearTimeout(expandTimer);
      button.classList.remove('preview-expanded');
    };
    button.addEventListener('pointerenter', expand);
    button.addEventListener('pointerleave', collapse);
    button.addEventListener('focus', () => { if (button.matches(':focus-visible')) expand(); });
    button.addEventListener('blur', collapse);
    button.addEventListener('keydown', event => { if (event.key === 'Escape') collapse(); });
  }
  button.addEventListener('click', () => {
    const sources = action === 'open-event' && inboxRowSources.get(id);
    const source = sources && (sources.find(event => event.CanOpenChat && event.AccountId === selectedAccountId) ??
      sources.find(event => event.CanOpenChat) ?? sources[0]);
    host.postMessage({ Action: action, Id: source ? source.Id : id });
  });
  item.append(button);
  return item;
}

function replaceRows(list, rows) {
  const existing = new Map([...list.children].map(item => [item.firstElementChild.dataset.id, item]));
  let next = list.firstElementChild;
  for (const incoming of rows) {
    const fresh = incoming.firstElementChild;
    const item = existing.get(fresh.dataset.id) ?? incoming;
    const button = item.firstElementChild;
    if (item !== incoming) {
      item.style.setProperty('--account-accent', incoming.style.getPropertyValue('--account-accent'));
      if (button.innerHTML !== fresh.innerHTML) button.replaceChildren(...fresh.childNodes);
      if (fresh.hasAttribute('aria-current')) button.setAttribute('aria-current', 'true');
      else button.removeAttribute('aria-current');
    }
    existing.delete(fresh.dataset.id);
    if (item !== next) list.insertBefore(item, next);
    next = item.nextElementSibling;
  }
  for (const stale of existing.values()) stale.remove();
}

function makeAccountRow(account, selected) {
  const row = makeRow(account.Name, `${account.Service} · ${account.Status}`, 'select', account.Id, account.Id === selected, null, account.Service);
  const disclosure = document.createElement('details');
  disclosure.className = 'account-palette';
  const toggle = document.createElement('summary');
  toggle.className = 'account-color';
  toggle.title = `Цвет аккаунта ${account.Service} · ${account.Name}`;
  toggle.setAttribute('aria-label', toggle.title);
  const panel = document.createElement('div');
  panel.className = 'account-color-panel';
  const custom = document.createElement('form');
  custom.className = 'account-custom-color';
  const hex = document.createElement('input');
  hex.value = accountColors.get(account.Id) ?? defaultAccountColor;
  hex.setAttribute('aria-label', 'Код цвета HEX');
  hex.pattern = '#?[0-9a-fA-F]{6}';
  hex.required = true;
  hex.maxLength = 7;
  hex.spellcheck = false;
  const apply = document.createElement('button');
  apply.type = 'submit';
  apply.textContent = 'Применить';
  custom.append(hex, apply);
  row.style.setProperty('--account-accent', hex.value);

  const choose = color => {
    accountColors.set(account.Id, color);
    localStorage.setItem(accountColorKey, JSON.stringify(Object.fromEntries(accountColors)));
    row.style.setProperty('--account-accent', color);
    hex.value = color;
    for (const swatch of swatches.children) swatch.setAttribute('aria-pressed', String(swatch.dataset.color === color));
    renderActivity();
  };
  custom.addEventListener('submit', event => {
    event.preventDefault();
    choose(`#${hex.value.replace(/^#/, '').toLowerCase()}`);
  });
  const swatches = document.createElement('div');
  swatches.className = 'account-swatches';
  swatches.setAttribute('role', 'group');
  swatches.setAttribute('aria-label', 'Готовые цвета');
  for (const [name, color] of accountPalette) {
    const swatch = document.createElement('button');
    swatch.type = 'button';
    swatch.title = name;
    swatch.dataset.color = color;
    swatch.setAttribute('aria-label', name);
    swatch.setAttribute('aria-pressed', String(hex.value.toLowerCase() === color));
    swatch.style.setProperty('--account-accent', color);
    swatch.addEventListener('click', () => choose(color));
    swatches.append(swatch);
  }
  toggle.addEventListener('click', () => {
    if (disclosure.open) return;
    for (const other of accounts.querySelectorAll('.account-palette[open]')) other.open = false;
  });
  disclosure.addEventListener('keydown', event => {
    if (event.key !== 'Escape' || !disclosure.open) return;
    disclosure.open = false;
    toggle.focus();
  });
  panel.append(custom, swatches);
  disclosure.append(toggle, panel);
  row.className = 'account-entry';
  row.append(disclosure);
  return row;
}

const messageClock = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' });
const messageDate = new Intl.DateTimeFormat('ru-RU', { day: 'numeric', month: 'short', year: 'numeric' });

function sentTime(event) {
  const rawLabel = event.SentLabel || '';
  const label = event.Service === 'ВКонтакте' ? rawLabel.replace(/^\s*(?:[·•.]\s*)+/, '') : rawLabel;
  const estimated = !event.SentAt && event.Service === 'ВКонтакте' && label.startsWith('≈');
  if (!event.SentAt && !estimated) return label;
  const date = new Date(estimated ? label.slice(1) : event.SentAt);
  if (!Number.isFinite(date.getTime())) return '';
  const clock = messageClock.format(date);
  const formatted = date.toDateString() === new Date().toDateString() ? clock : `${messageDate.format(date)}, ${clock}`;
  return estimated ? `≈ ${formatted}` : formatted;
}

function groupInboxEvents(events) {
  const fingerprints = new Map();
  const fingerprintOf = event => event.SharedChat && event.MessageSignature &&
    JSON.stringify([event.Service, event.SharedChat, event.MessageSignature]);
  for (const event of events) {
    const key = fingerprintOf(event);
    if (!key) continue;
    const matches = fingerprints.get(key) ?? [];
    matches.push(event);
    fingerprints.set(key, matches);
  }

  const fallbackKeys = new Map();
  for (const [key, matches] of fingerprints) {
    if (matches.length < 2 || new Set(matches.map(event => event.AccountId)).size !== matches.length) continue;
    const knownIds = new Set(matches.map(event => event.SharedMessageId).filter(Boolean));
    if (knownIds.size > 1) continue;
    const knownId = [...knownIds][0];
    const match = matches[0];
    fallbackKeys.set(key, knownId ? JSON.stringify([match.Service, match.SharedChat, knownId]) : `fingerprint:${key}`);
  }

  const grouped = new Map();
  for (const event of events) {
    const exact = event.SharedChat && event.SharedMessageId && JSON.stringify([event.Service, event.SharedChat, event.SharedMessageId]);
    const key = exact || fallbackKeys.get(fingerprintOf(event)) || event.Id;
    const sources = grouped.get(key) ?? [];
    // A source contributes at most once to any combined card.
    if (sources.some(source => source.AccountId === event.AccountId)) grouped.set(event.Id, [event]);
    else {
      sources.push(event);
      grouped.set(key, sources);
    }
  }
  return [...grouped.values()];
}

function renderActivity() {
  const rows = [];
  const eligible = latestActivity.filter(event => {
    const labels = categoryLabels.get(event.Service);
    const kind = labels && Object.hasOwn(labels, event.Kind) ? event.Kind : 'unknown';
    return !hiddenCategories.has(`${event.Service}:${kind}`) && !hiddenChats.has(event.ChatKey);
  });
  const grouped = groupInboxEvents(eligible);
  inboxRowSources = new Map();
  for (const sources of grouped.slice(0, inboxVisible)) {
    const event = sources[0];
    const names = sources.map(source => source.Name).join(' / ');
    const time = sources.find(source => source.SentAt) ?? event;
    const preview = sources.find(source => source.Preview)?.Preview;
    const detail = [event.Service, names, sentTime(time), sources.every(source => source.Cached) && 'Проверяется',
      !sources.some(source => source.CanOpenChat) && 'Открыть аккаунт'].filter(Boolean).join(' · ');
    const row = makeRow(event.Title || 'Новое уведомление', detail, 'open-event', event.Id, false, preview);
    inboxRowSources.set(event.Id, sources);
    if (sources.length === 1) row.style.setProperty('--account-accent', accountColors.get(event.AccountId) ?? '');
    else {
      const stripes = document.createElement('span');
      stripes.className = 'inbox-source-stripes';
      stripes.setAttribute('aria-hidden', 'true');
      for (const source of sources) {
        const stripe = document.createElement('span');
        stripe.style.setProperty('--account-accent', accountColors.get(source.AccountId) ?? defaultAccountColor);
        stripes.append(stripe);
      }
      row.firstElementChild.prepend(stripes);
    }
    if (sources.some(source => source.ChatKey)) {
      row.classList.add('chat-event');
      const hide = document.createElement('button');
      hide.type = 'button';
      hide.className = 'chat-action inbox-hide-action';
      hide.textContent = 'Скрыть';
      hide.setAttribute('aria-label', 'Скрыть чат из входящих');
      hide.addEventListener('click', () => {
        const ids = (inboxRowSources.get(event.Id) ?? []).filter(chat => chat.ChatKey).map(chat => chat.Id);
        if (ids.length) {
          hiddenChatFocus = 'hide';
          host.postMessage({ Action: 'hide-chats', Ids: ids });
        }
      });
      row.append(hide);
    }
    rows.push(row);
  }
  replaceRows(activity, rows);
  moreActivity.hidden = grouped.length <= inboxVisible;
  empty.hidden = rows.length > 0;
  empty.textContent = latestActivity.length
    ? 'Нет входящих по выбранным фильтрам.'
    : 'Здесь появятся непрочитанные чаты и новые уведомления.';
}

function renderHiddenChats() {
  hiddenChatList.replaceChildren();
  hiddenChatEmpty.hidden = hiddenChats.size > 0;
  for (const chat of hiddenChats.values()) {
    const row = document.createElement('li');
    const name = document.createElement('strong');
    name.textContent = chat.title;
    const account = document.createElement('div');
    account.className = 'row-detail';
    account.textContent = chat.account;
    const restore = document.createElement('button');
    restore.type = 'button';
    restore.className = 'chat-action';
    restore.textContent = 'Вернуть';
    restore.setAttribute('aria-label', `Вернуть чат «${chat.title}» во входящие`);
    restore.addEventListener('click', () => {
      hiddenChatFocus = 'restore';
      host.postMessage({ Action: 'restore-chat', Id: chat.key });
    });
    row.append(name, account, restore);
    hiddenChatList.append(row);
  }
}

renderHiddenChats();

const updateButton = document.querySelector('#install-update');
document.querySelector('#personal-data').addEventListener('click', () => host.postMessage({ action: 'personal-data' }));
updateButton.addEventListener('click', () => host.postMessage({ action: 'install-update' }));

host.addEventListener('message', ({ data }) => {
  if (data.appUpdate) {
    updateButton.disabled = !data.appUpdate.available;
    updateButton.textContent = data.appUpdate.installing ? 'Загрузка…' : 'Обновить';
    updateButton.title = data.appUpdate.status || '';
    return;
  }
  if (data.clientState || data.closeClients || 'clientNotice' in data) return;
  if (typeof data.chatOpenStatus === 'string') {
    chatOpenStatus.textContent = data.chatOpenStatus;
    chatOpenStatus.hidden = !data.chatOpenStatus;
    return;
  }
  if (data.error) {
    hiddenChatFocus = null;
    error.textContent = data.error;
    error.hidden = false;
    return;
  }
  if (!Array.isArray(data.accounts) || !Array.isArray(data.activity)) return;
  selectedAccountId = data.selected;
  const accountState = JSON.stringify([data.selected, data.accounts]);
  if (accountState !== accounts.dataset.state) {
    accounts.dataset.state = accountState;
    replaceRows(accounts, data.accounts.map(account => makeAccountRow(account, data.selected)));
  }
  const savedHidden = Array.isArray(data.hiddenChats) ? data.hiddenChats : [];
  const activityState = JSON.stringify([data.activity, savedHidden]);
  if (activityState === activity.dataset.state) return;
  activity.dataset.state = activityState;
  latestActivity = data.activity;
  const hiddenState = JSON.stringify(savedHidden);
  if (hiddenState !== hiddenChatList.dataset.state) {
    hiddenChatList.dataset.state = hiddenState;
    hiddenChats.clear();
    for (const chat of savedHidden) hiddenChats.set(chat.key, chat);
    renderHiddenChats();
  }
  renderActivity();
  if (hiddenChatFocus === 'hide')
    (activity.querySelector('.inbox-hide-action') ?? hiddenChatList.closest('details.inbox-filters').firstElementChild).focus();
  if (hiddenChatFocus === 'restore')
    (hiddenChatList.querySelector('button') ?? hiddenChatList.parentElement.firstElementChild).focus();
  hiddenChatFocus = null;
});

form.addEventListener('submit', event => {
  event.preventDefault();
  error.hidden = true;
  const fields = new FormData(form);
  const name = fields.get('name').trim();
  if (!name) {
    error.textContent = 'Введите название аккаунта.';
    error.hidden = false;
    return;
  }
  host.postMessage({ Action: 'add', Name: name, Service: fields.get('service') });
  form.elements.name.value = '';
});

function applyTheme(theme) {
  document.documentElement.dataset.theme = theme;
  for (const button of themeButtons) {
    button.setAttribute('aria-pressed', String(button.dataset.theme === theme));
  }
}

for (const button of themeButtons) {
  button.addEventListener('click', () => {
    const theme = button.dataset.theme;
    localStorage.setItem('theme', theme);
    applyTheme(theme);
    host.postMessage({ Action: 'theme', Theme: theme });
  });
}

const theme = localStorage.getItem('theme') === 'light' ? 'light' : 'dark';
applyTheme(theme);
followClient.checked = localStorage.getItem('follow-client') === 'true';
followClient.addEventListener('change', () => {
  localStorage.setItem('follow-client', String(followClient.checked));
  host.postMessage({ Action: 'follow-client', FollowClient: followClient.checked });
});
host.postMessage({ Action: 'ready', Theme: theme, FollowClient: followClient.checked });
