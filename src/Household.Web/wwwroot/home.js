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

function setUpPage() {
  setUpTheme();
  setUpIntake();
}

setUpPage();
window.addEventListener('pageshow', syncThemeControl);
// region-fetch.js replaced the page without loading a new document.
document.addEventListener('household:page', setUpPage);
