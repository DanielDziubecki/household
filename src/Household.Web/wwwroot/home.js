let disposeIntake = () => {};
// A screenshot pasted on Kalendarz, only until Dodaj opens with it.
let handedImage;
// Each phone edit gets a new identity, even when it restores older text.
let phoneDraft;
let writeCurrentPhoneNote;

const pastedImageIn = clipboard => Array.from(clipboard?.files ?? []).find(file => file.type.startsWith('image/'));

async function handImageToIntake(event) {
  const pages = window.householdPages;
  if (event.defaultPrevented || !pages || !document.getElementById('month')) return;
  const image = pastedImageIn(event.clipboardData);
  if (!image) return;
  // Text copied with an image still belongs in the field it is pasted into.
  if (event.clipboardData.types.includes('text/plain') && event.target.closest?.('input, textarea')) return;
  event.preventDefault();
  handedImage = image;
  await pages.open('/add');
  if (handedImage === image) handedImage = undefined;
}

// Enter creates browser line blocks; the last BR (or standalone LF) only holds the caret.
// innerText counts those placeholders differently across browsers, and textContent misses block breaks.
function readNoteText(element) {
  const nodes = [...element.childNodes].filter(node => node.nodeType !== Node.TEXT_NODE || node.data);
  let text = '';
  let previousBlock = false;
  for (const [index, node] of nodes.entries()) {
    const block = node.nodeName === 'DIV' || node.nodeName === 'P';
    const last = index === nodes.length - 1;
    if (index && (previousBlock || (block && !text.endsWith('\n')))) text += '\n';
    if (node.nodeType === Node.TEXT_NODE) {
      if (!last || node.data !== '\n') text += node.data;
    } else if (node.nodeName === 'BR') {
      if (!last) text += '\n';
    } else if (node.nodeType === Node.ELEMENT_NODE) {
      text += readNoteText(node);
    }
    previousBlock = block;
  }
  return text;
}

function setUpIntake() {
  disposeIntake();
  disposeIntake = () => {};
  const input = document.getElementById('file');
  if (!input) return;
  const fileName = document.getElementById('file-name');
  const note = document.getElementById('note');
  const editor = matchMedia('(pointer: coarse)').matches ? document.getElementById('note-editor') : null;
  const form = input.form;
  const button = form.querySelector('button[type="submit"]');
  const feedback = document.getElementById('intake-feedback');
  const status = document.getElementById('intake-status');
  const tray = form.querySelector('.pasted');
  const preview = tray.querySelector('img');
  const noPreview = tray.querySelector('.pasted-none');
  const hint = tray.querySelector('.pasted-hint');
  const pasteButton = form.querySelector('.paste-button');
  const regions = window.householdRegions;
  const pictureInput = editor && regions ? document.getElementById('picture') : null;
  const noteHint = editor ? form.querySelector('.note-hint') : null;
  let notePasteReceived = false;
  let pastedImage;
  let previewUrl;
  let pending = false;
  let noteRevision = 0;
  let fileRevision = 0;
  let clipboardRevision = 0;

  const template = id => document.getElementById(id).content.firstElementChild.cloneNode(true);
  const showFeedback = (...nodes) => regions.preserveScroll(() => feedback.replaceChildren(...nodes));

  // The one pending file: a pasted image, or whatever the active picker holds.
  const pickedFile = () => input.files[0] ?? pictureInput?.files[0];
  const pendingFile = () => pastedImage ?? pickedFile();

  function showFileName() {
    const picked = !pastedImage && pickedFile();
    fileName.textContent = pastedImage ? 'Nowy plik lub obraz zastąpi wklejony.' : picked?.name ?? 'Nie wybrano pliku';
    fileName.parentElement.classList.toggle('chosen', !!picked);
  }

  function releasePreview() {
    if (previewUrl) URL.revokeObjectURL(previewUrl);
    previewUrl = undefined;
  }

  // Without an image, the picker's own file (or none) is pending.
  function setPastedImage(image) {
    pastedImage = image;
    fileRevision++;
    releasePreview();
    preview.removeAttribute('src');
    preview.hidden = true;
    noPreview.hidden = true;
    tray.hidden = !image;
    hint.hidden = false;
    if (image) {
      const url = URL.createObjectURL(image);
      previewUrl = url;
      preview.src = url;
      preview.decode().then(() => showPreview(true), () => showPreview(false));
      function showPreview(decoded) {
        if (previewUrl !== url || !form.isConnected) return;
        preview.hidden = !decoded;
        noPreview.hidden = decoded;
        // Wait for the preview to take up space, but don't move focus.
        const { top, bottom } = tray.getBoundingClientRect();
        if (top < 0 || bottom > innerHeight) tray.scrollIntoView({ block: 'nearest' });
      }
    }
    showFileName();
  }

  function clearPickers() {
    input.value = '';
    if (pictureInput) pictureInput.value = '';
  }

  function stageImage(file) {
    clearPickers();
    setPastedImage(file);
    status.textContent = 'Wklejono obraz. Możesz go wysłać albo usunąć.';
  }

  function writeNote(text) {
    note.value = text;
    if (!editor) return;
    if (text.includes('\n')) {
      editor.replaceChildren(...text.split('\n').map(line => {
        const block = document.createElement('div');
        if (line) block.textContent = line;
        else block.append(document.createElement('br'));
        return block;
      }));
    } else {
      editor.textContent = text;
    }
    editor.toggleAttribute('data-empty', !text);
  }

  showFileName();
  note.addEventListener('input', () => noteRevision++);
  if (editor) {
    const label = document.getElementById('note-label');
    editor.contentEditable = 'true';
    editor.setAttribute('aria-labelledby', label.id);
    editor.setAttribute('aria-placeholder', note.placeholder);
    if (!phoneDraft && note.value) phoneDraft = { text: note.value };
    writeNote(phoneDraft?.text ?? note.value);
    writeCurrentPhoneNote = writeNote;
    editor.hidden = false;
    note.hidden = true;
    label.removeAttribute('for');
    label.addEventListener('click', () => editor.focus());
    editor.addEventListener('input', () => {
      note.value = readNoteText(editor);
      if ([...editor.querySelectorAll('*')].some(node => node.attributes.length || !['DIV', 'P', 'BR'].includes(node.nodeName))) {
        // If a browser editing command inserted formatting despite beforeinput, keep only its text.
        writeNote(note.value);
        if (document.activeElement === editor) getSelection().collapse(editor, editor.childNodes.length);
      }
      editor.toggleAttribute('data-empty', !note.value);
      phoneDraft = { text: note.value };
    });
    editor.addEventListener('beforeinput', event => {
      if (event.inputType.startsWith('format') || ['insertLink', 'insertOrderedList', 'insertUnorderedList', 'insertHorizontalRule',
        'insertFromDrop', 'insertFromPaste', 'insertFromPasteAsQuotation', 'insertFromYank'].includes(event.inputType)) event.preventDefault();
    });
    editor.addEventListener('dragover', event => event.preventDefault());
    editor.addEventListener('drop', event => event.preventDefault());
    editor.addEventListener('paste', event => {
      notePasteReceived = true;
      event.preventDefault();
      resetClipboard();
      const image = pastedImageIn(event.clipboardData);
      if (image) {
        stageImage(image);
      } else {
        const text = event.clipboardData?.getData('text/plain');
        // Insert through the browser's plain-text editing command to retain selection and undo.
        if (text) document.execCommand('insertText', false, text.replace(/\r\n?/g, '\n'));
      }
    });
  }
  input.addEventListener('change', () => chooseFile(pictureInput));
  if (pictureInput) {
    pictureInput.parentElement.hidden = false;
    pictureInput.addEventListener('change', () => chooseFile(input));
  }

  function chooseFile(otherPicker) {
    if (otherPicker) otherPicker.value = '';
    resetClipboard();
    setPastedImage();
  }
  tray.querySelector('.pasted-remove').addEventListener('click', () => {
    resetClipboard();
    clearFile();
    status.textContent = 'Usunięto wklejony obraz.';
    input.focus();
  });

  function resetClipboard() {
    noteHint?.replaceChildren();
    form.querySelector('.drop > .action-problem')?.remove();
    return ++clipboardRevision;
  }

  function showClipboardProblem(heading, detail) {
    regions.showError(pasteButton.parentElement, pasteButton, heading, detail);
  }

  function onPaste(event) {
    if (!form.isConnected || event.defaultPrevented) return;
    resetClipboard();
    const clipboard = event.clipboardData;
    const image = pastedImageIn(clipboard);
    if (!image) return;
    // Mixed clipboard data must still insert text at the note's caret or selection.
    if (!clipboard.types.includes('text/plain')) event.preventDefault();
    stageImage(image);
  }

  if (regions) document.addEventListener('paste', onPaste);
  if (editor && regions) {
    pasteButton.hidden = false;
    pasteButton.addEventListener('click', () => {
      resetClipboard();
      editor.focus();
      notePasteReceived = false;
      try {
        document.execCommand('paste');
      } catch {
        // If the browser blocks this command, the user can still paste from the note field.
      }
      if (!notePasteReceived) {
        noteHint.append(template('note-paste-hint'));
        noteHint.scrollIntoView({ block: 'nearest' });
      }
    });
  } else if (regions && typeof navigator.clipboard?.read === 'function') {
    pasteButton.hidden = false;
    pasteButton.addEventListener('click', async () => {
      const attempt = resetClipboard();
      const isCurrent = () => form.isConnected && attempt === clipboardRevision;
      try {
        const items = await navigator.clipboard.read();
        if (!isCurrent()) return;
        for (const item of items) {
          const type = item.types.find(value => value.startsWith('image/'));
          if (!type) continue;
          const blob = await item.getType(type);
          if (isCurrent()) stageImage(new File([blob], 'wklejony-obraz', { type }));
          return;
        }
        showClipboardProblem('W schowku nie ma obrazu', 'Skopiuj zrzut ekranu i spróbuj ponownie albo wybierz plik.');
      } catch {
        if (isCurrent()) showClipboardProblem('Brak dostępu do schowka', 'Zezwól przeglądarce na wklejanie i spróbuj ponownie albo wybierz plik.');
      }
    });
  }
  if (handedImage) {
    const image = handedImage;
    handedImage = undefined;
    stageImage(image);
    // A live region announces only what changes after it is on the page.
    const announcement = status.textContent;
    status.textContent = '';
    setTimeout(() => { if (pastedImage === image && !pending) status.textContent = announcement; }, 100);
  }
  disposeIntake = () => {
    document.removeEventListener('paste', onPaste);
    writeCurrentPhoneNote = undefined;
    releasePreview();
  };

  function clearFile() {
    clearPickers();
    setPastedImage();
  }

  function showProgress(file, text, label) {
    const progress = template('intake-progress-template');
    const title = file ? 'Odczytuję plik' : 'Odczytuję notatkę';
    const what = progress.querySelector('.what');
    progress.querySelector('strong').textContent = title;
    what.textContent = label ?? `„${text.trim()}”`;
    what.classList.toggle('quote', !file);
    showFeedback(progress);
    status.textContent = `${title}: ${what.textContent}. Możesz dalej korzystać ze strony. Wynik pojawi się tutaj.`;
  }

  form.addEventListener('submit', async event => {
    if (!regions) return;
    event.preventDefault();
    if (pending) return;
    resetClipboard();
    status.textContent = '';
    const file = pendingFile();
    const text = note.value;
    const hasNote = !!text.trim();
    if (file?.size > Number(form.dataset.maxBytes)) {
      // Reject before sending a body; discard the file but keep any note.
      showFeedback(template(hasNote ? 'mixed-intake-problem' : 'oversized-intake-problem'));
      clearFile();
      return;
    }

    const submittedNote = editor ? phoneDraft : noteRevision;
    const submittedFile = fileRevision;
    const data = new FormData(form);
    if (file) data.set(input.name, file);
    else data.delete(input.name);
    pending = true;
    hint.hidden = true;
    regions.setBusy(button, true);
    if (file ? !hasNote : hasNote) showProgress(file, text, pastedImage ? 'Wklejony obraz' : file?.name);
    else showFeedback();
    try {
      const next = await regions.loadRegion(form.action, feedback.id, { method: 'POST', body: data, timeout: 0 });
      if (!next) return;
      const outcome = next.dataset;
      if (editor && hasNote && outcome.source && next.firstElementChild && outcome.keepNote !== 'true' && phoneDraft === submittedNote) {
        phoneDraft = { text: '' };
        writeCurrentPhoneNote?.('');
      }
      if (form.isConnected) {
        status.textContent = '';
        showFeedback(...next.children);
        const heading = feedback.querySelector('.notice:not([role="alert"]) h2');
        if (heading) status.textContent = heading.textContent;
        if (submittedFile === fileRevision) clearFile();
        if (!editor && feedback.firstElementChild && outcome.keepNote !== 'true' && noteRevision === submittedNote && note.value === text) note.value = '';
      }
      await Promise.all([
        outcome.calendar === 'true' && regions.refreshCalendar(outcome.source),
        outcome.untyped === 'true' && regions.refreshPending(outcome.source),
      ]);
    } catch {
      // The user has left this Dodaj, and its templates went with it.
      if (!form.isConnected) return;
      status.textContent = '';
      showFeedback(template('unconfirmed-intake-problem'));
    } finally {
      pending = false;
      hint.hidden = false;
      regions.setBusy(button, false);
    }
  });
}

let recheckBlocked = () => {};
// What this browser's bell showed last, so a page swapped in place doesn't start from "checking".
let knownState;
let reminders = true;

function setUpNotifications() {
  recheckBlocked = () => {};
  const card = document.getElementById('notifications');
  if (!card) return;
  const regions = window.householdRegions;
  const panel = card.querySelector('.panel');
  const text = panel.firstElementChild;
  const title = panel.querySelector('#notify-label');
  const bellState = card.querySelector('#bell-state');
  const form = card.querySelector('form');
  const button = form.querySelector('button');
  const status = document.getElementById('action-status');
  let subscription = null;
  let pending = false;

  function show(state) {
    const template = card.querySelector(`template[data-notify="${state}"]`);
    const content = template.content.cloneNode(true);
    const steps = content.querySelector('.steps');
    const remind = content.querySelector('.remind');
    const { button: label, busy, buttonClass } = template.dataset;
    const hadFocus = document.activeElement === button;
    card.dataset.state = state;
    knownState = state;
    bellState.textContent = content.querySelector('.notify-state').textContent.trim().toLowerCase();
    panel.querySelector(':scope > .steps')?.remove();
    if (steps) text.after(steps);
    panel.querySelector(':scope > .remind')?.remove();
    if (remind) {
      text.after(remind);
      bindReminders(remind);
    }
    text.replaceChildren(title, ...content.children);
    form.hidden = !label;
    if (label) {
      button.className = `button ${buttonClass}`;
      button.dataset.busy = busy;
      button.firstElementChild.textContent = label;
    } else if (hadFocus) {
      const line = text.querySelector('.notify-state');
      line.tabIndex = -1;
      line.focus();
    }
  }

  function bindReminders(remind) {
    const toggle = remind.querySelector('input');
    toggle.checked = reminders;
    // The switch stays enabled to keep its focus, so it must ignore a press while another request runs.
    toggle.addEventListener('click', event => { if (pending) event.preventDefault(); });
    toggle.addEventListener('change', async () => {
      pending = true;
      card.querySelector('.action-problem')?.remove();
      status.textContent = '';
      regions.setBusy(toggle, true);
      try {
        if (await send('reminders', { reminders: toggle.checked })) {
          status.textContent = reminders ? 'Przypomnienia włączone' : 'Przypomnienia wyłączone';
        } else {
          // The registration is gone, so this browser gets no notifications at all.
          show(card.dataset.publicKey ? 'off' : 'not-configured');
          button.focus();
        }
      } catch {
        toggle.checked = reminders;
        regions.showError(remind, null, 'Nie udało się zmienić przypomnienia', `Przełącznik wrócił do poprzedniego ustawienia. ${retry}`);
      } finally {
        pending = false;
        regions.setBusy(toggle, false);
      }
    });
  }

  async function send(operation, fields) {
    const { endpoint, keys } = subscription.toJSON();
    const body = new URLSearchParams(new FormData(form));
    for (const [name, value] of Object.entries({ operation, endpoint, ...(operation === 'enable' && keys), ...fields })) body.set(name, value);
    const response = await fetch(form.action, { method: 'POST', body, cache: 'no-store', signal: AbortSignal.timeout(15_000) });
    if (response.redirected) {
      // The session has ended.
      location.assign(response.url);
      return new Promise(() => {});
    }
    if (!response.ok) throw Object.assign(new Error('Subscription request failed'), { status: response.status });
    const answer = await response.json();
    if (answer.registered) reminders = answer.reminders;
    return answer.registered;
  }

  // Restores the card state without asking for permission.
  async function read() {
    const isAppleMobile = /iPhone|iPad|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
    if (isAppleMobile && !navigator.standalone && !matchMedia('(display-mode: standalone)').matches) return 'install';
    if (!regions || !('serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window)) return 'unsupported';
    if (Notification.permission === 'denied') return 'blocked';
    const worker = await navigator.serviceWorker.getRegistration('/');
    subscription = await worker?.pushManager.getSubscription() ?? null;
    if (subscription && await send('status')) return 'on';
    return card.dataset.publicKey ? 'off' : 'not-configured';
  }

  async function enable() {
    const permission = Notification.permission === 'default' ? await Notification.requestPermission() : Notification.permission;
    if (permission === 'denied') return 'blocked';
    if (permission !== 'granted') return 'off';
    await navigator.serviceWorker.register('/notification-worker.js');
    const { pushManager } = await navigator.serviceWorker.ready;
    const key = atob(card.dataset.publicKey.replaceAll('-', '+').replaceAll('_', '/'));
    subscription = await pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: Uint8Array.from(key, char => char.charCodeAt(0)) });
    if (!await send('enable')) throw new Error('Not registered');
    status.textContent = 'Powiadomienia włączone';
    return 'on';
  }

  async function disable() {
    // The server first: while its registration exists, this browser must keep the address needed to remove it.
    await send('disable');
    if (!await subscription.unsubscribe()) throw new Error('Not unsubscribed');
    subscription = null;
    status.textContent = 'Powiadomienia wyłączone';
    return card.dataset.publicKey ? 'off' : 'not-configured';
  }

  async function run(action, stateOnFailure, problem, detail) {
    if (pending) return;
    pending = true;
    card.querySelector('.action-problem')?.remove();
    status.textContent = '';
    regions?.setBusy(button, true);
    try {
      show(await action());
    } catch (error) {
      show(stateOnFailure);
      if (action === enable && error?.status === 409) {
        regions.showError(panel, form.previousElementSibling, 'W tej przeglądarce powiadomienia ma już inna osoba',
          'Najpierw musi się tu zalogować i wyłączyć swoje. Potem włączysz własne.');
      } else {
        regions.showError(panel, form.previousElementSibling, problem, detail);
      }
    } finally {
      pending = false;
      regions?.setBusy(button, false);
    }
  }

  const retry = 'Sprawdź połączenie z internetem i spróbuj ponownie.';
  const check = () => run(read, 'unknown', 'Nie udało się sprawdzić powiadomień', retry);

  form.addEventListener('submit', event => {
    event.preventDefault();
    if (card.dataset.state === 'off') void run(enable, 'off', 'Nie udało się włączyć powiadomień', retry);
    else if (card.dataset.state === 'on') void run(disable, 'on', 'Nie udało się wyłączyć powiadomień', `Nadal mogą tu przychodzić. ${retry}`);
    else void check();
  });
  recheckBlocked = () => { if (card.dataset.state === 'blocked' && Notification.permission !== 'denied') void check(); };
  if (knownState) show(knownState);
  void check();
}

// The address of the card that used to be at the end of Home.
function openLinkedPanel() {
  if (location.hash === '#notifications') document.getElementById('notifications')?.setAttribute('open', '');
}

function setUpPage() {
  setUpIntake();
  setUpNotifications();
  openLinkedPanel();
  // Back from Google: the server has opened the account menu.
  if (document.querySelector('.account[data-returned="true"]')) document.getElementById('gmail-proof-label')?.focus();
}

setUpPage();
document.addEventListener('paste', handImageToIntake);
// The member may come back from the browser or phone settings.
document.addEventListener('visibilitychange', () => { if (!document.hidden) recheckBlocked(); });
window.addEventListener('hashchange', openLinkedPanel);
document.addEventListener('keydown', event => {
  const open = event.key === 'Escape' && document.querySelector('.pop[open]');
  if (!open) return;
  open.open = false;
  open.querySelector('summary').focus();
});
// region-fetch.js replaced the page without loading a new document.
document.addEventListener('household:page', setUpPage);
