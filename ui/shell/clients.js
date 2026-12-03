const bridge = window.chrome.webview;
const content = document.getElementById('client-content');
const notice = document.getElementById('notice');
const noticeText = document.getElementById('notice-text');
const inboxTab = document.getElementById('open-inbox');
const clientsTab = document.getElementById('open-clients');
const inboxPanel = document.getElementById('inbox-panel');
const clientsPanel = document.getElementById('clients-panel');
const channels = [
  { service: 'ВКонтакте', label: 'ВК', field: 'Vk', hint: '@ник или ID' },
  { service: 'Discord', label: 'ДС', field: 'Discord', hint: 'ник или id: личного диалога' },
  { service: 'Telegram', label: 'ТГ', field: 'Telegram', hint: '@ник или ID' },
];
let recordsKey;
let query = '';
const tagFilter = new Set();
const noteLimit = 1000;
let captureRequest = 0;
const pendingCaptures = new Map();
const editorBaselines = new WeakMap();
const editorFields = ['Name', 'Note', 'Telegram', 'Vk', 'Discord'];
let editorRequest = 0;
let noticeClientId = null;
let directoryClients = new Map();
let directoryTags = [];
let activeClientId = null;
let selectedClientId = null;
let clientScrollFrame = 0;

const escapeText = value => String(value ?? '').replace(/[&<>"']/g, character => ({
  '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;',
})[character]);

function send(action, fields = {}) {
  notice.hidden = true;
  bridge.postMessage({ Action: 'client', Client: { Action: action, ...fields } });
}

function placeNotice(reveal = false) {
  const row = noticeClientId && content.querySelector('[data-client-id="' + CSS.escape(noticeClientId) + '"]');
  const target = row?.querySelector('.client-channels');
  notice.classList.toggle('client-notice-warning', Boolean(noticeClientId));
  if (target) {
    target.after(notice);
    if (reveal && !row.hidden && !clientsPanel.hidden) notice.scrollIntoView({ block: 'nearest' });
  } else if (notice.parentElement !== clientsPanel) {
    clientsPanel.prepend(notice);
  }
}

function showTab(showClients) {
  clientsPanel.hidden = !showClients;
  inboxPanel.hidden = showClients;
  clientsTab.setAttribute('aria-selected', String(showClients));
  inboxTab.setAttribute('aria-selected', String(!showClients));
  clientsTab.tabIndex = showClients ? 0 : -1;
  inboxTab.tabIndex = showClients ? -1 : 0;
}

function clientFields(client, id) {
  return channels.map(channel => {
    const value = client.Links.find(link => link.Service === channel.service)?.Value ?? '';
    const fieldId = id + '-' + channel.field;
    return '<div class="client-field"><label for="' + fieldId + '">' + channel.label + '</label><div class="client-contact-row">' +
      '<input id="' + fieldId + '" name="' + channel.field + '" maxlength="160" autocomplete="off" value="' + escapeText(value) +
      '" placeholder="' + escapeText(channel.hint) + '"><button class="chat-action client-capture" type="button" data-action="capture-chat"' +
      ' data-service="' + channel.service + '" data-field="' + channel.field + '" title="Привязать открытый диалог"' +
      ' aria-label="Привязать открытый диалог в ' + channel.service + '">' +
      '<svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true">' +
      '<path d="M10 13a4 4 0 0 0 6 .4l4-4a4 4 0 0 0-5.7-5.7L12 6m2 5a4 4 0 0 0-6-.4l-4 4a4 4 0 0 0 5.7 5.7l2.3-2.3"/></svg>' +
      '</button></div></div>';
  }).join('');
}

function tagCheckboxes(tags, name, selected) {
  return tags.map(tag => '<label><input type="checkbox" name="' + name + '" value="' + escapeText(tag.Id) + '"' +
    (selected(tag.Id) ? ' checked' : '') + '> ' + escapeText(tag.Name) + '</label>').join('');
}

function noteRemaining(note) {
  const length = (note ?? '').replace(/\r\n/g, '\n').replace(mentionPattern, '@').length;
  return 'Осталось символов: ' + Math.max(0, noteLimit - length);
}

function clientForm(client, tags, id, action) {
  const edit = action === 'save';
  return '<form class="client-editor" id="' + id + '" data-form="' + action + '" hidden>' +
    '<label class="client-field"><span>Имя и фамилия</span><input name="Name" maxlength="100" value="' + escapeText(client.Name) +
    '"' + (edit ? ' required' : '') + '></label>' +
    '<div class="client-field"><span id="' + id + '-note-label">Заметка</span>' +
    '<div class="client-note-editor" contenteditable="plaintext-only" data-note-editor role="textbox" aria-multiline="true"' +
    ' aria-labelledby="' + id + '-note-label" aria-describedby="' + id + '-count" data-placeholder="@ — упомянуть клиента">' +
    renderNote(client.Note, 'edit') + '</div><input type="hidden" name="Note" value="' + escapeText(client.Note) + '">' +
    '<span class="note-counter" id="' + id + '-count">' + noteRemaining(client.Note) + '</span>' +
    '<ul class="mention-choices" aria-label="Клиенты для упоминания" hidden></ul></div>' + clientFields(client, id) +
    '<input type="hidden" name="DiscordAccountId"><p class="client-capture-status" role="status" hidden></p>' +
    (tags.length ? '<fieldset class="client-tag-picker"><legend>Теги</legend>' +
      tagCheckboxes(tags, 'TagIds', tag => client.TagIds.includes(tag)) + '</fieldset>' : '') +
    '<div class="client-editor-actions"><div class="client-editor-save-actions"><button class="primary" type="submit">' +
    (edit ? 'Сохранить' : 'Добавить клиента') + '</button>' +
    '<button type="button" class="chat-action" data-action="cancel-edit">Отменить</button></div>' +
    (edit ? '<button type="button" class="chat-action delete-client" data-action="delete">Удалить клиента</button>' : '') +
    '</div></form>';
}

function clientTags(client) {
  const labels = directoryTags.filter(tag => client.TagIds.includes(tag.Id)).map(tag => '<span>' + escapeText(tag.Name) + '</span>').join('');
  return labels ? '<span class="client-tags">' + labels + '</span>' : '';
}

function clientPreview(client) {
  const linked = channels.filter(channel => client.Links.some(link => link.Service === channel.service));
  return '<span class="client-identity"><strong>' + escapeText(client.Name) + '</strong>' + clientTags(client) + '</span>' +
    (client.Note ? '<span class="client-note">' + renderNote(client.Note, 'plain') + '</span>' : '') +
    (linked.length ? '<span class="client-preview-channels">' + linked.map(channel => '<span>' + channel.label + '</span>').join('') + '</span>' : '');
}

function clientRow(client, tags) {
  const id = escapeText(client.Id);
  const channelsHtml = channels.map(channel => {
    const link = client.Links.find(item => item.Service === channel.service);
    return '<button type="button" class="chat-action client-channel" data-action="open" data-service="' +
      channel.service + '"' + (link ? ' title="' + escapeText(link.Value) + '"' : ' disabled') +
      ' aria-label="Открыть диалог в ' + channel.service + '">' + channel.label + '</button>';
  }).join('');
  const searchText = [client.Name, client.Id, ...client.Links.map(link => link.Value)].join(' ').toLocaleLowerCase('ru');
  return '<li class="client-item" id="client-' + id + '" data-client-id="' + id + '" data-search="' + escapeText(searchText) +
    '" data-tags="' + escapeText(client.TagIds.join(' ')) + '">' +
    '<div class="client-name"><strong>' + escapeText(client.Name) + '</strong>' +
    '<button class="chat-action" type="button" data-action="edit" aria-expanded="false" aria-controls="edit-' + id +
    '">Изменить</button>' + clientTags(client) + '</div>' + (client.Note ? '<p class="client-note">' + renderNote(client.Note, 'link') + '</p>' : '') +
    '<div class="client-channels">' + channelsHtml + '</div>' + clientForm(client, tags, 'edit-' + id, 'save') + '</li>';
}

function findClientRow(id) {
  return id && content.querySelector('[data-client-id="' + CSS.escape(id) + '"]');
}

function highlightClient() {
  content.querySelector('.client-item[aria-current]')?.removeAttribute('aria-current');
  const row = findClientRow(selectedClientId ?? activeClientId);
  row?.setAttribute('aria-current', 'true');
  return row;
}

function showActiveClient(id, scroll = false) {
  if (activeClientId === id) return;
  const previous = selectedClientId ?? activeClientId;
  activeClientId = id;
  if (id) selectedClientId = null;
  const row = highlightClient();
  if (scroll && id && id !== previous && row && !clientsPanel.hidden && !row.hidden) scrollToClient(row, true);
}

function scrollToClient(row, animate) {
  cancelAnimationFrame(clientScrollFrame);
  if (!animate || window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
    row.scrollIntoView({ block: 'center', inline: 'nearest' });
    return;
  }
  const scroller = clientsPanel.closest('.inbox');
  const start = scroller.scrollTop;
  const card = row.getBoundingClientRect();
  const center = scroller.getBoundingClientRect().top + scroller.clientTop + scroller.clientHeight / 2;
  const end = Math.max(0, Math.min(start + card.top + card.height / 2 - center, scroller.scrollHeight - scroller.clientHeight));
  const distance = end - start;
  if (Math.abs(distance) < 1) return;

  const duration = Math.min(650, 220 + Math.abs(distance) * 0.42);
  let startedAt;
  let lastPosition = start;
  function step(now) {
    if (clientsPanel.hidden || !row.isConnected || row.hidden || Math.abs(scroller.scrollTop - lastPosition) > 2) return;
    startedAt ??= now;
    const progress = Math.min(1, (now - startedAt) / duration);
    scroller.scrollTop = start + distance * progress * progress * (3 - 2 * progress);
    lastPosition = scroller.scrollTop;
    if (progress < 1) clientScrollFrame = requestAnimationFrame(step);
  }
  clientScrollFrame = requestAnimationFrame(step);
}

function revealClient(id, animate = false) {
  const row = findClientRow(id);
  if (!row) return;
  if (row.hidden) {
    query = '';
    tagFilter.clear();
    document.getElementById('find-client').value = '';
    for (const checkbox of content.querySelectorAll('input[name="FilterTag"]')) checkbox.checked = false;
    filterClients();
  }
  selectedClientId = id;
  highlightClient();
  row.querySelector('[data-action="edit"]').focus({ preventScroll: true });
  scrollToClient(row, animate);
}

function filterClients() {
  const rows = [...content.querySelectorAll('.client-item')];
  const needle = query.trim().toLocaleLowerCase('ru');
  const selectedTags = [...tagFilter];
  for (const row of rows) {
    const tags = row.dataset.tags.split(' ');
    row.hidden = !row.dataset.search.includes(needle) || !selectedTags.every(tag => tags.includes(tag));
  }
  const empty = document.getElementById('client-empty');
  empty.hidden = rows.some(row => !row.hidden);
  empty.textContent = needle || tagFilter.size ? 'Клиенты не найдены.' : 'В базе пока нет клиентов.';
  const reset = content.querySelector('[data-action="reset-tags"]');
  if (reset) reset.disabled = !tagFilter.size;
}

function tagMenus(tags) {
  const tagRows = tags.map(tag =>
    '<form class="client-tag-form" data-form="rename-tag" data-tag-id="' + escapeText(tag.Id) + '">' +
    '<input name="Name" value="' + escapeText(tag.Name) + '" aria-label="Название тега" maxlength="40" required>' +
    '<button class="chat-action" type="submit">Сохранить</button>' +
    '<button class="chat-action delete-client" type="button" data-action="delete-tag">Удалить</button></form>').join('');
  return '<details id="client-filters" class="sidebar-disclosure"><summary>Фильтры клиентов</summary>' +
    '<div class="client-menu">' + (tags.length ? '<div class="client-filter-tags">' +
    tagCheckboxes(tags, 'FilterTag', tag => tagFilter.has(tag)) + '</div>' +
    '<button class="chat-action" type="button" data-action="reset-tags">Сбросить фильтр</button>' :
    '<p class="empty">Тегов пока нет.</p>') + '</div></details>' +
    '<details id="client-tag-management" class="sidebar-disclosure"><summary>Управление тегами</summary>' +
    '<div class="client-menu"><form class="client-tag-form" data-form="add-tag">' +
    '<input name="Name" aria-label="Название нового тега" placeholder="Название тега" maxlength="40" required>' +
    '<button class="chat-action" type="submit">Добавить тег</button></form>' + tagRows + '</div></details>';
}

function editorBaseline(form) {
  return editorBaselines.get(form) ?? {
    ...Object.fromEntries(editorFields.map(name => [name, form.elements[name].defaultValue])),
    TagIds: [...form.querySelectorAll('input[name="TagIds"]')].filter(field => field.defaultChecked).map(field => field.value),
    DiscordAccountId: directoryClients.get(form.closest('[data-client-id]')?.dataset.clientId)
      ?.Links.find(link => link.Service === 'Discord')?.AccountId ?? '',
  };
}

function renderDirectory(state) {
  if (state.error) {
    content.textContent = state.error;
    return;
  }
  const tags = state.tags;
  const drafts = [...content.querySelectorAll('.client-editor')].flatMap(form => {
    if (form.hidden && !editorBaselines.has(form) && !form.dataset.editorRequest) return [];
    const baseline = editorBaseline(form);
    const fields = new FormData(form);
    const edits = new Map(editorFields.filter(name => fields.get(name) !== baseline[name]).map(name => [name, fields.get(name)]));
    const checked = new Set(fields.getAll('TagIds'));
    const before = new Set(baseline.TagIds);
    const tagEdits = [...new Set([...checked, ...before])].filter(tag => checked.has(tag) !== before.has(tag));
    const capture = fields.get('DiscordAccountId');
    if (form.hidden && !edits.size && !tagEdits.length && !capture && !form.dataset.editorRequest) return [];
    return [{ form, baseline, edits, checked, tagEdits, capture }];
  });
  directoryClients = new Map(state.clients.map(client => [client.Id, client]));
  if (!directoryClients.has(selectedClientId)) selectedClientId = null;
  directoryTags = tags;
  for (const id of tagFilter) if (!tags.some(tag => tag.Id === id)) tagFilter.delete(id);
  const expanded = [...content.querySelectorAll('details[open]')].map(menu => menu.id);
  content.innerHTML =
    tagMenus(tags) +
    '<div class="client-toolbar"><button class="chat-action" type="button" data-action="new" aria-controls="create-client" aria-expanded="false">' +
    '+ Клиент</button><div class="client-csv-actions">' +
    '<button class="chat-action" type="button" data-action="import-backup">Загрузить копию</button>' +
    '<button class="chat-action" type="button" data-action="import">Загрузить CSV</button>' +
    '<button class="chat-action" type="button" data-action="export">Выгрузить CSV</button></div></div>' +
    clientForm({ Name: '', Links: [], TagIds: [] }, tags, 'create-client', 'create') +
    '<label for="find-client">Поиск клиентов</label><input id="find-client" type="search" placeholder="Имя или ник" value="' + escapeText(query) + '">' +
    '<ul id="client-list">' + state.clients.map(client => clientRow(client, tags)).join('') +
    '</ul><p id="client-empty" class="empty" hidden></p>';
  for (const id of expanded) document.getElementById(id).open = true;
  for (const { form: original, baseline, edits, checked, tagEdits, capture } of drafts) {
    const form = document.getElementById(original.id);
    if (!form) continue;
    form.hidden = original.hidden;
    content.querySelector('[aria-controls="' + CSS.escape(form.id) + '"]').setAttribute('aria-expanded', String(!form.hidden));
    const fresh = editorBaseline(form);
    for (const [name, value] of edits) {
      form.elements[name].value = value;
      fresh[name] = baseline[name];
    }
    if (capture || edits.has('Discord')) {
      form.elements.Discord.value = capture ? (edits.get('Discord') ?? baseline.Discord) : edits.get('Discord');
      form.elements.DiscordAccountId.value = capture;
      fresh.Discord = baseline.Discord;
      fresh.DiscordAccountId = baseline.DiscordAccountId;
    }
    const baselineTags = new Set(fresh.TagIds);
    for (const field of form.querySelectorAll('input[name="TagIds"]')) {
      if (!tagEdits.includes(field.value)) continue;
      field.checked = checked.has(field.value);
      if (baseline.TagIds.includes(field.value)) baselineTags.add(field.value);
      else baselineTags.delete(field.value);
    }
    fresh.TagIds = [...baselineTags];
    editorBaselines.set(form, fresh);
    if (edits.has('Note')) {
      noteEditor(form).innerHTML = renderNote(edits.get('Note'), 'edit');
      updateNoteCount(noteEditor(form));
    }
    if (original.dataset.editorRequest) {
      form.dataset.editorRequest = original.dataset.editorRequest;
      form.inert = true;
    }
    for (const [request, pending] of pendingCaptures) {
      if (pending.control.form !== original) continue;
      const control = form.querySelector('[data-field="' + pending.field.name + '"]');
      const field = form.elements[pending.field.name];
      if (field.value !== pending.previousValue) pendingCaptures.delete(request);
      else {
        control.disabled = true;
        pendingCaptures.set(request, { ...pending, control, field });
      }
    }
  }
  filterClients();
  highlightClient();
  placeNotice();
}

function selectInbox() {
  if (clientsPanel.hidden) return;
  showTab(false);
  send('close');
}

function selectClients() {
  if (!clientsPanel.hidden) return;
  notice.hidden = true;
  bridge.postMessage({ Action: 'clients' });
}

inboxTab.addEventListener('click', selectInbox);
clientsTab.addEventListener('click', selectClients);
document.getElementById('dismiss-notice').addEventListener('click', () => { notice.hidden = true; });
inboxTab.parentElement.addEventListener('keydown', event => {
  if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
  event.preventDefault();
  const tab = event.key === 'Home' ? inboxTab : event.key === 'End' ? clientsTab :
    event.target === inboxTab ? clientsTab : inboxTab;
  tab.focus();
  tab.click();
});

bridge.addEventListener('message', ({ data }) => {
  const acknowledged = data.clientState?.savedEditor ?? data.failedEditor;
  if (Number.isInteger(acknowledged)) {
    const form = content.querySelector('[data-editor-request="' + acknowledged + '"]');
    if (form && data.failedEditor === acknowledged) {
      delete form.dataset.editorRequest;
      form.inert = false;
    } else if (form) {
      const id = form.closest('[data-client-id]')?.dataset.clientId;
      const client = data.clientState.clients.find(record => record.Id === id) ?? { Name: '', Links: [], TagIds: [] };
      const control = content.querySelector('[aria-controls="' + CSS.escape(form.id) + '"]');
      control.setAttribute('aria-expanded', 'false');
      form.outerHTML = clientForm(client, data.clientState.tags, form.id, form.dataset.form);
      for (const [request, pending] of pendingCaptures) {
        if (pending.control.form === form) pendingCaptures.delete(request);
      }
    }
  }
  if ('activeClientId' in data) showActiveClient(data.activeClientId, true);
  if (data.closeClients) {
    showTab(false);
    return;
  }
  if (data.clientCapture) {
    const { request, value, accountId, error } = data.clientCapture;
    const pending = pendingCaptures.get(request);
    pendingCaptures.delete(request);
    if (!pending) return;
    const { control, field, previousValue } = pending;
    control.disabled = false;
    if (!field.isConnected || field.form.hidden || field.value !== previousValue || clientsPanel.hidden) return;
    const status = field.form.querySelector('.client-capture-status');
    status.textContent = error ?? 'Диалог подставлен. Сохрани карточку, чтобы его привязать.';
    status.hidden = false;
    if (value) {
      field.value = value;
      if (field.name === 'Discord') field.form.elements.DiscordAccountId.value = accountId ?? '';
    }
    return;
  }
  if ('clientNotice' in data || (data.chatOpenStatus && !clientsPanel.hidden)) {
    const message = data.clientNotice ?? data.chatOpenStatus;
    noticeClientId = data.noticeClientId ?? null;
    notice.hidden = !message;
    noticeText.textContent = message;
    placeNotice(Boolean(message && noticeClientId));
  }
  const state = data.clientState;
  if (!state || (clientsPanel.hidden && !state.openClients)) return;
  if (state.openClients) showTab(true);
  showActiveClient(state.activeClientId);
  const key = JSON.stringify([state.clients, state.tags, state.error]);
  if (recordsKey !== key) {
    recordsKey = key;
    renderDirectory(state);
  }
});

content.addEventListener('input', event => {
  if (event.target.matches('input[name="Discord"]')) event.target.form.elements.DiscordAccountId.value = '';
  if (event.target.id !== 'find-client') return;
  query = event.target.value;
  filterClients();
});

content.addEventListener('change', event => {
  const { name, value, checked } = event.target;
  if (name !== 'FilterTag') return;
  if (checked) tagFilter.add(value);
  else tagFilter.delete(value);
  filterClients();
});

content.addEventListener('click', event => {
  const control = event.target.closest('button[data-action]');
  if (!control || control.disabled) return;
  const { action, service } = control.dataset;
  if (action === 'capture-chat') {
    const field = control.form.elements[control.dataset.field];
    const request = ++captureRequest;
    pendingCaptures.set(request, { control, field, previousValue: field.value });
    control.disabled = true;
    control.form.querySelector('.client-capture-status').hidden = true;
    send(action, { Service: service, Request: request });
    return;
  }
  if (action === 'reset-tags') {
    tagFilter.clear();
    for (const checkbox of content.querySelectorAll('input[name="FilterTag"]')) checkbox.checked = false;
    filterClients();
    return;
  }
  if (action === 'cancel-edit') {
    const form = control.form;
    const id = form.closest('[data-client-id]')?.dataset.clientId;
    const client = directoryClients.get(id) ?? { Name: form.elements.Name.defaultValue, Links: [], TagIds: [] };
    const toggle = content.querySelector('[aria-controls="' + CSS.escape(form.id) + '"]');
    for (const [request, pending] of pendingCaptures) {
      if (pending.control.form === form) pendingCaptures.delete(request);
    }
    form.outerHTML = clientForm(client, directoryTags, form.id, form.dataset.form);
    toggle.setAttribute('aria-expanded', 'false');
    toggle.focus({ preventScroll: true });
    return;
  }
  if (action === 'edit' || action === 'new') {
    const form = document.getElementById(control.getAttribute('aria-controls'));
    form.hidden = !form.hidden;
    control.setAttribute('aria-expanded', String(!form.hidden));
    if (!form.hidden) {
      if (!editorBaselines.has(form)) editorBaselines.set(form, editorBaseline(form));
      form.elements.Name.focus();
    }
    return;
  }
  const clientId = control.closest('[data-client-id]')?.dataset.clientId;
  if (action === 'delete-tag') {
    if (window.confirm('Удалить тег и снять его со всех клиентов?')) send(action, { TagId: control.form.dataset.tagId });
    return;
  }
  if (action === 'delete' && !window.confirm('Удалить клиента из базы?')) return;
  send(action, { ClientId: clientId, Service: service });
});

content.addEventListener('submit', event => {
  event.preventDefault();
  const form = event.target;
  const editor = noteEditor(form);
  if (editor && !updateNoteCount(editor)) {
    form.querySelector('.note-counter').textContent = 'Заметка может содержать до 1000 символов.';
    editor.focus();
    return;
  }
  const clientId = form.closest('[data-client-id]')?.dataset.clientId;
  const fields = new FormData(form);
  const isClientEditor = form.matches('.client-editor');
  if (form.dataset.editorRequest) return;
  const request = isClientEditor ? ++editorRequest : 0;
  const baseline = isClientEditor ? editorBaseline(form) : null;
  if (isClientEditor) {
    form.dataset.editorRequest = request;
    form.inert = true;
  }
  send(form.dataset.form, {
    ...Object.fromEntries(fields), ClientId: clientId, TagId: form.dataset.tagId, TagIds: fields.getAll('TagIds'),
    Request: request, Baseline: baseline,
  });
});

bindClientNotes();
