const root = document.documentElement;

function syncThemeControl() {
  const isDark = root.dataset.theme === 'dark';
  document.getElementById('theme-dark').checked = isDark;
  document.getElementById('theme-light').checked = !isDark;
}

function setUpTheme() {
  syncThemeControl();
  document.querySelector('.theme').addEventListener('change', (event) => {
    root.dataset.theme = event.target.value;
    try { localStorage.setItem('household-theme', root.dataset.theme); } catch { /* Optional storage. */ }
  });
}

function setUpIntake() {
  const input = document.getElementById('file');
  if (!input) return;
  const fileName = document.getElementById('file-name');
  const note = document.getElementById('note');
  const form = input.form;
  const button = form.querySelector('button[type="submit"]');
  const feedback = document.getElementById('intake-feedback');
  const status = document.getElementById('intake-status');
  const regions = window.householdRegions;
  let pending = false;
  let noteRevision = 0;
  let fileRevision = 0;

  const template = id => document.getElementById(id).content.firstElementChild.cloneNode(true);
  const showFeedback = (...nodes) => regions.preserveScroll(() => feedback.replaceChildren(...nodes));

  function showFileName() {
    const file = input.files[0];
    fileName.textContent = file?.name ?? 'Nie wybrano pliku';
    fileName.parentElement.classList.toggle('chosen', !!file);
  }

  showFileName();
  note.addEventListener('input', () => noteRevision++);
  input.addEventListener('change', () => {
    fileRevision++;
    showFileName();
  });

  function clearFile() {
    input.value = '';
    showFileName();
  }

  function showProgress(file, text) {
    const progress = template('intake-progress-template');
    const title = file ? 'Odczytuję plik' : 'Odczytuję notatkę';
    const what = progress.querySelector('.what');
    progress.querySelector('strong').textContent = title;
    what.textContent = file?.name ?? `„${text.trim()}”`;
    what.classList.toggle('quote', !file);
    showFeedback(progress);
    status.textContent = `${title}: ${what.textContent}. Możesz dalej korzystać ze strony. Wynik pojawi się tutaj.`;
  }

  async function addUntyped(sourceId) {
    try {
      const url = new URL(location.pathname, location.href);
      url.searchParams.set('submitted', sourceId);
      const next = await regions.loadUntyped(url);
      if (!next) return;
      const articles = [...next.querySelectorAll('.untyped-item')];
      const added = articles.find(item => item.dataset.typeItem === sourceId);
      if (!added) return;
      const current = document.getElementById('untyped');
      if (!current) {
        // Intake may have finished on a new Home after in-place navigation.
        const liveForm = document.querySelector('#intake form');
        if (!liveForm) return;
        next.replaceChildren(next.querySelector('h2'), added);
        // The first card goes above Home; keep the intake in the same place on screen.
        const top = liveForm.getBoundingClientRect().top;
        document.getElementById('types').prepend(next);
        window.scrollBy({ top: liveForm.getBoundingClientRect().top - top, behavior: 'instant' });
        return;
      }
      regions.preserveScroll(() => {
        const existing = [...current.querySelectorAll('.untyped-item')];
        if (existing.some(item => item.dataset.typeItem === sourceId)) return;
        current.querySelectorAll('.marks .new').forEach(mark => mark.remove());
        // Insert just this source. An older response must not restore a type card removed by another action.
        const following = new Set(articles.slice(articles.indexOf(added) + 1).map(item => item.dataset.typeItem));
        const nextItem = existing.find(item => following.has(item.dataset.typeItem));
        let rest = current.querySelector('.rest');
        if (nextItem) nextItem.before(added);
        else (rest || current).append(added);
        // Keep the existing editor nodes and the open state of the remainder.
        const visible = [...current.querySelectorAll(':scope > .untyped-item')];
        const overflow = visible.slice(Number(current.dataset.visibleCount)).reverse();
        for (const item of overflow) {
          if (item.contains(document.activeElement) || (item !== added && item.querySelector('details[open]'))) continue;
          if (!rest) {
            const restMarkup = next.querySelector('.rest');
            if (!restMarkup) break;
            rest = restMarkup.cloneNode(false);
            rest.append(restMarkup.querySelector('summary').cloneNode(true));
            current.append(rest);
          }
          rest.querySelector('summary').after(item);
        }
        if (rest) rest.querySelector('summary').textContent = `${current.dataset.restLabel} ${rest.querySelectorAll('.untyped-item').length}`;
      });
    } catch { /* The saved result is still available from its item link. */ }
  }

  form.addEventListener('submit', async event => {
    if (!regions) return;
    event.preventDefault();
    if (pending) return;
    status.textContent = '';
    const file = input.files[0];
    const text = note.value;
    const hasNote = !!text.trim();
    if (file?.size > Number(form.dataset.maxBytes)) {
      // Reject before sending a body; discard the file but keep any note.
      showFeedback(template(hasNote ? 'mixed-intake-problem' : 'oversized-intake-problem'));
      clearFile();
      return;
    }

    const submittedNote = noteRevision;
    const submittedFile = fileRevision;
    const data = new FormData(form);
    pending = true;
    regions.setBusy(button, true);
    if (file ? !hasNote : hasNote) showProgress(file, text);
    else showFeedback();
    try {
      const next = await regions.loadRegion(form.action, feedback.id, { method: 'POST', body: data, timeout: 0 });
      if (!next) return;
      status.textContent = '';
      showFeedback(...next.children);
      const heading = feedback.querySelector('.notice:not([role="alert"]) h2');
      if (heading) status.textContent = heading.textContent;
      const outcome = next.dataset;
      if (submittedFile === fileRevision) clearFile();
      if (feedback.firstElementChild && outcome.keepNote !== 'true' && noteRevision === submittedNote && note.value === text) note.value = '';
      await Promise.all([
        outcome.calendar === 'true' && regions.refreshCalendar(outcome.source, { anchorIntake: true }),
        outcome.payments === 'true' && regions.refresh('payments-list', { anchorIntake: true }),
        outcome.untyped === 'true' && addUntyped(outcome.source),
      ]);
    } catch {
      // The user has left this Home, and its templates went with it.
      if (!form.isConnected) return;
      status.textContent = '';
      showFeedback(template('unconfirmed-intake-problem'));
    } finally {
      pending = false;
      regions.setBusy(button, false);
    }
  });
}

let recheckBlocked = () => {};

function setUpNotifications() {
  recheckBlocked = () => {};
  const card = document.getElementById('notifications');
  if (!card) return;
  const regions = window.householdRegions;
  const text = card.firstElementChild;
  const title = document.getElementById('notify-label');
  const form = card.querySelector('form');
  const button = form.querySelector('button');
  const status = document.getElementById('action-status');
  let subscription = null;
  let reminders = true;
  let pending = false;

  function show(state) {
    const template = card.querySelector(`template[data-notify="${state}"]`);
    const content = template.content.cloneNode(true);
    const steps = content.querySelector('.steps');
    const remind = content.querySelector('.remind');
    const { button: label, busy, buttonClass } = template.dataset;
    const hadFocus = document.activeElement === button;
    card.dataset.state = state;
    card.querySelector(':scope > .steps')?.remove();
    if (steps) text.after(steps);
    card.querySelector(':scope > .remind')?.remove();
    if (remind) {
      form.after(remind);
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
        regions.showError(card, form, 'W tej przeglądarce powiadomienia ma już inna osoba',
          'Najpierw musi się tu zalogować i wyłączyć swoje. Potem włączysz własne.');
      } else {
        regions.showError(card, form, problem, detail);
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
  void check();
}

function setUpPage() {
  setUpTheme();
  setUpIntake();
  setUpNotifications();
}

setUpPage();
window.addEventListener('pageshow', syncThemeControl);
// The member may come back from the browser or phone settings.
document.addEventListener('visibilitychange', () => { if (!document.hidden) recheckBlocked(); });
// region-fetch.js replaced the page without loading a new document.
document.addEventListener('household:page', setUpPage);
