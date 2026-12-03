const mentionPattern = /@\{([0-9a-f]{32})\}/g;
const mentionSelections = new WeakMap();

function renderNote(note, mode) {
  let html = '';
  let end = 0;
  for (const match of (note ?? '').matchAll(mentionPattern)) {
    html += escapeText(note.slice(end, match.index));
    const id = match[1];
    const client = directoryClients.get(id);
    const name = escapeText(client?.Name ?? 'Клиент удалён');
    if (mode === 'edit') html += '<span contenteditable="false" class="note-mention" data-note-id="' + id + '">@' + name + '</span>';
    else if (mode === 'link' && client) html += '<a class="note-mention" data-client-reference="' + id + '" href="#client-' + id + '">@' + name + '</a>';
    else html += name;
    end = match.index + match[0].length;
  }
  return html + escapeText((note ?? '').slice(end));
}

function serializeNote(editor) {
  function read(parent) {
    let text = '';
    let previousBlock = false;
    for (const node of parent.childNodes) {
      if (node.nodeType === Node.TEXT_NODE && !node.data) continue;
      const block = /^(DIV|P)$/.test(node.nodeName);
      if (node !== parent.firstChild && (block || previousBlock)) text += '\n';
      if (node.nodeType === Node.TEXT_NODE) text += node.data;
      else if (node.dataset?.noteId) text += '@{' + node.dataset.noteId + '}';
      else if (node.nodeName === 'BR') {
        if (node.nextSibling) text += '\n';
      } else text += read(node);
      previousBlock = block;
    }
    return text;
  }
  return read(editor);
}

function updateNoteCount(editor) {
  const note = serializeNote(editor);
  const form = editor.closest('form');
  form.elements.Note.value = note;
  form.querySelector('.note-counter').textContent = noteRemaining(note);
  return note.replace(mentionPattern, '@').length <= noteLimit;
}

function noteEditor(form) {
  return form.querySelector('[data-note-editor]');
}

function updateMentionChoices(editor) {
  const menu = editor.closest('.client-field').querySelector('.mention-choices');
  menu.hidden = true;
  const selection = window.getSelection();
  if (!selection?.isCollapsed) return;
  const node = selection.anchorNode;
  if (node?.nodeType !== Node.TEXT_NODE || !editor.contains(node) || node.parentElement.closest('[data-note-id]')) return;
  const prefix = node.data.slice(0, selection.anchorOffset);
  const match = /(?:^|[\s(])@([^@\n]{0,100})$/.exec(prefix);
  if (!match) return;
  const needle = match[1].toLocaleLowerCase('ru').trim();
  const matches = [...directoryClients.values()].filter(client =>
    client.Name.toLocaleLowerCase('ru').includes(needle) || client.Id.includes(needle));
  mentionSelections.set(menu, { editor, node, start: prefix.length - match[1].length - 1, end: prefix.length });
  menu.innerHTML = matches.length ? matches.map(client => '<li><button type="button" class="mention-choice" data-mention-choice="' +
    escapeText(client.Id) + '">' + clientPreview(client) + '</button></li>').join('') : '<li class="empty">Клиенты не найдены.</li>';
  menu.hidden = false;
}

function insertMention(button) {
  const menu = button.closest('.mention-choices');
  const saved = mentionSelections.get(menu);
  const client = directoryClients.get(button.dataset.mentionChoice);
  if (!saved || !client || !saved.editor.contains(saved.node)) return;
  const { editor, node, start, end } = saved;
  const range = document.createRange();
  range.setStart(node, start);
  range.setEnd(node, end);
  const token = document.createElement('span');
  token.contentEditable = 'false';
  token.className = 'note-mention';
  token.dataset.noteId = client.Id;
  token.textContent = '@' + client.Name;
  range.deleteContents();
  range.insertNode(token);
  const space = document.createTextNode(' ');
  token.after(space);
  editor.focus();
  window.getSelection().collapse(space, 1);
  menu.hidden = true;
  updateNoteCount(editor);
}

function bindClientNotes() {
  const preview = document.createElement('aside');
  preview.className = 'mention-preview';
  preview.setAttribute('popover', 'manual');
  document.body.append(preview);
  function showPreview(link) {
    const client = directoryClients.get(link.dataset.clientReference);
    if (!client) return;
    preview.innerHTML = clientPreview(client);
    preview.showPopover();
    const rect = link.getBoundingClientRect();
    preview.style.left = Math.max(8, Math.min(rect.left, innerWidth - preview.offsetWidth - 8)) + 'px';
    preview.style.top = (rect.bottom + preview.offsetHeight + 14 < innerHeight ? rect.bottom + 6 : Math.max(8, rect.top - preview.offsetHeight - 6)) + 'px';
  }
  const closePreview = () => { if (preview.matches(':popover-open')) preview.hidePopover(); };
  content.addEventListener('pointerover', event => {
    const link = event.target.closest('[data-client-reference]');
    if (link && !link.contains(event.relatedTarget)) showPreview(link);
  });
  content.addEventListener('pointerout', event => {
    const link = event.target.closest('[data-client-reference]');
    if (link && !link.contains(event.relatedTarget)) closePreview();
  });
  content.addEventListener('focusin', event => {
    const link = event.target.closest('[data-client-reference]');
    if (link) showPreview(link);
  });
  content.addEventListener('focusout', event => {
    if (event.target.closest('[data-client-reference]')) closePreview();
    const field = event.target.closest('.client-field');
    if (field && !field.contains(event.relatedTarget)) {
      const menu = field.querySelector('.mention-choices');
      if (menu) menu.hidden = true;
    }
  });
  window.addEventListener('scroll', closePreview, true);
  content.addEventListener('input', event => {
    if (!event.target.matches('[data-note-editor]')) return;
    updateNoteCount(event.target);
    updateMentionChoices(event.target);
  });
  content.addEventListener('keyup', event => {
    if (event.target.matches('[data-note-editor]') && ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key))
      updateMentionChoices(event.target);
  });
  content.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    const field = event.target.closest('.client-field');
    const menu = field?.querySelector('.mention-choices');
    if (menu && !menu.hidden) {
      noteEditor(field).focus();
      menu.hidden = true;
    }
    closePreview();
  });
  content.addEventListener('click', event => {
    const editor = event.target.closest('[data-note-editor]');
    if (editor) updateMentionChoices(editor);
    const choice = event.target.closest('[data-mention-choice]');
    if (choice) insertMention(choice);
    const link = event.target.closest('[data-client-reference]');
    if (link) {
      event.preventDefault();
      closePreview();
      revealClient(link.dataset.clientReference, true);
    }
  });
}
