(() => {
  if (!window.fetch || !window.DOMParser || !history.pushState) return;

  const header = 'X-Household-Region';
  const parser = new DOMParser();
  const byId = id => document.getElementById(id);

  async function load(url, target, { signal, timeout = 15_000, ...options } = {}) {
    const request = new AbortController();
    const abort = () => request.abort();
    if (signal?.aborted) abort();
    signal?.addEventListener('abort', abort, { once: true });
    // A reading has no deadline here: the server bounds it and reports its own timeout.
    const deadline = timeout && setTimeout(abort, timeout);
    try {
      const response = await fetch(url, { mode: 'same-origin', cache: 'no-store',
        headers: { [header]: target }, ...options, signal: request.signal });
      request.signal.throwIfAborted();
      if (response.redirected && new URL(response.url).pathname === '/sign-in') {
        // Navigate with a GET, not a retry of the original request (which may be a POST).
        location.assign(response.url);
        return null;
      }
      return { ok: response.ok, redirected: response.redirected, url: response.url, page: parser.parseFromString(await response.text(), 'text/html') };
    } finally {
      clearTimeout(deadline);
      signal?.removeEventListener('abort', abort);
    }
  }

  async function loadRegion(url, id, options) {
    const loaded = await load(url, id, options);
    if (!loaded) return null;
    if (!loaded.ok) throw new Error('Region request failed');
    const region = loaded.page.getElementById(id);
    if (!region) throw new Error('Missing region');
    return region;
  }

  function preserveScroll(update) {
    const { scrollX, scrollY } = window;
    update();
    window.scrollTo({ left: scrollX, top: scrollY, behavior: 'instant' });
  }

  function replace(current, next, focus, anchorIntake) {
    const update = () => {
      const hadFocus = current.contains(document.activeElement);
      current.replaceWith(next);
      if (hadFocus) focus?.()?.focus({ preventScroll: true });
    };
    const anchor = anchorIntake && byId('intake');
    const formBox = anchor && anchor.querySelector('form')?.getBoundingClientRect();
    if (!formBox || formBox.bottom <= 0 || formBox.top >= window.innerHeight) return preserveScroll(update);

    const top = anchor.getBoundingClientRect().top;
    update();
    const delta = anchor.getBoundingClientRect().top - top;
    if (delta) window.scrollBy({ top: delta, behavior: 'instant' });
  }

  function focusNearby(target) {
    if (!target) return;
    target.focus({ preventScroll: true });
    const { top, bottom } = target.getBoundingClientRect();
    if (top < 0 || bottom > window.innerHeight) {
      target.scrollIntoView({ block: 'nearest', behavior: 'instant' });
    }
  }

  function setBusy(control, busy) {
    if (!control) return;
    if (busy) control.setAttribute('aria-busy', 'true');
    else control.removeAttribute('aria-busy');
    if (control instanceof HTMLButtonElement || control.matches('[data-clear-saved]')) {
      if (busy) control.setAttribute('aria-disabled', 'true');
      else control.removeAttribute('aria-disabled');
    }
  }

  function showError(host, heading, title, detail) {
    const alert = document.createElement('div');
    alert.className = 'action-problem';
    alert.setAttribute('role', 'alert');
    alert.innerHTML = `<svg class="icon" viewBox="0 0 24 24" aria-hidden="true"><path d="M12 4 2.8 20h18.4zM12 10v4.5M12 17.2v.1"/></svg>
      <div><strong></strong><p></p></div>`;
    alert.querySelector('strong').textContent = title;
    alert.querySelector('p').textContent = detail;
    preserveScroll(() => {
      if (heading) heading.after(alert);
      else host.append(alert);
    });
  }

  // Every history entry has its own scroll position. Entries of one visit share a page and differ only in a region.
  // `savedList` is the Zapisane entry the shown item was opened from.
  const newId = () => Math.random().toString(36).slice(2);
  const scrollKey = entry => `household-scroll-${entry.id}`;
  let here = history.state?.visit ? history.state : { id: newId(), visit: newId(), index: 0, savedList: null };
  let shownVisit = here.visit;
  let settled = true;
  let pageRequest;
  let monthSearch;
  let monthRequest;
  let monthVersion = 0;
  let calendarSource;
  let savedView;

  function intakeTarget(region, source) {
    const row = region.querySelector('#event-new');
    return row?.dataset.eventSource === source ? row : null;
  }

  function rememberScroll() {
    // While Back or Forward still loads, the scroll position belongs to the page being left.
    if (!settled) return;
    try { sessionStorage.setItem(scrollKey(here), window.scrollY); } catch { /* Optional storage. */ }
  }

  function showPosition(entry, fallback = 0) {
    let top = null;
    try { top = sessionStorage.getItem(scrollKey(entry)); } catch { /* Optional storage. */ }
    const anchor = top === null && location.hash && byId(decodeURIComponent(location.hash.slice(1)));
    if (anchor) anchor.scrollIntoView({ behavior: 'instant' });
    else window.scrollTo({ top: Number(top ?? fallback), behavior: 'instant' });
    settled = true;
  }

  function pushEntry(url, visit, savedList) {
    here = { id: newId(), visit, index: here.index + 1, savedList };
    history.pushState(here, '', url);
    settled = true;
  }

  function visitUrl(url) {
    if (url.href === location.href) return;
    pageRequest?.abort();
    pushEntry(url, shownVisit, here.savedList);
  }

  function jumpToEvent(event) {
    event.tabIndex = -1;
    event.focus({ preventScroll: true });
    event.scrollIntoView();
  }

  function showMore(current, next, control, status) {
    const heading = next.querySelector('#month-label');
    if (!heading) throw new Error('Missing month heading');
    const url = new URL(location.href);
    url.searchParams.set('shown', next.dataset.shown);
    const list = current.querySelector('.timeline');
    const shown = [...list.children].map(row => row.id);
    const rows = [...next.querySelectorAll('.timeline > .row')];
    if (rows.length > shown.length && shown.every((id, i) => id === rows[i].id)) {
      appendEvents(current, next, control, list, rows.slice(shown.length));
      status.textContent = `Pokazano kolejne wydarzenia: ${rows.length - shown.length}.`;
    } else {
      // The saved events changed while the page was open: show the new card rather than mix two different lists.
      // Focus goes to the first row after those that were already shown.
      const row = rows[rows.findLastIndex(({ id }) => shown.includes(id)) + 1] || rows.at(-1);
      if (row) row.tabIndex = -1;
      replace(current, next, () => row || heading);
      status.textContent = '';
    }
    history.replaceState(here, '', url);
    monthSearch = url.search;
  }

  function appendEvents(current, next, control, list, added) {
    const replacement = next.querySelector('[data-more]');
    const arrows = [...current.querySelectorAll('.month-nav [data-month-label]')]
      .map(arrow => [arrow, sameMonthControl(next, arrow).getAttribute('href')]);
    preserveScroll(() => {
      list.append(...added);
      if (replacement) control.replaceWith(replacement);
      else control.remove();
      current.dataset.shown = next.dataset.shown;
      for (const [arrow, href] of arrows) arrow.setAttribute('href', href);
      added[0].tabIndex = -1;
      added[0].focus({ preventScroll: true });
    });
  }

  // The same arrow, "Dziś", day or shared-events control in a new month card. "Dziś" and today's cell have one address, so href can't tell them apart.
  function sameMonthControl(region, control) {
    if (control?.matches('.shared-toggle')) return region.querySelector('.shared-toggle');
    const { direction, day } = control?.dataset ?? {};
    if (direction) return region.querySelector(`[data-direction="${direction}"]`);
    return day ? region.querySelector(`[data-day="${day}"]`) : null;
  }

  function navigateMonth(url, control, fromHistory = false) {
    const request = new AbortController();
    monthVersion++;
    const action = { request, done: showMonth(url, control, fromHistory, request) };
    monthRequest = action;
    return action.done.finally(() => {
      if (monthRequest === action) monthRequest = null;
    });
  }

  async function showMonth(url, control, fromHistory, request) {
    const status = byId('action-status');
    const current = byId('month');
    const source = control?.dataset.intakeEvent;
    const existing = source && intakeTarget(document, source);
    if (existing) {
      jumpToEvent(existing);
      return;
    }

    const more = control?.hasAttribute('data-more');
    const sharing = control?.matches('.shared-toggle') && (current.dataset.shared === 'hidden'
      ? { progress: 'Pokazuję udostępnione wydarzenia…', done: 'Pokazano udostępnione wydarzenia.', failed: 'Nie udało się pokazać udostępnionych' }
      : { progress: 'Ukrywam udostępnione wydarzenia…', done: 'Ukryto udostępnione wydarzenia.', failed: 'Nie udało się ukryć udostępnionych' });
    const dayLabel = control?.dataset.dayLabel;
    const label = dayLabel || control?.dataset.monthLabel;
    const error = current.querySelector('.action-problem');
    if (error) preserveScroll(() => error.remove());
    setBusy(control, true);
    status.textContent = sharing ? sharing.progress : more ? 'Wczytuję kolejne wydarzenia…' : label ? `Wczytuję: ${label}…` : 'Wczytuję miesiąc…';
    try {
      const destination = new URL(url);
      const params = destination.searchParams;
      if (calendarSource && !params.has('submitted')) {
        // An in-place receipt is not a native receipt URL: `/` still means the Warsaw defaults.
        if (!params.has('month') && !params.has('day')) {
          params.set('month', new URL(current.querySelector('[data-direction="today"]').href).searchParams.get('month'));
        }
        params.set('submitted', calendarSource);
      }
      const nextSource = params.get('submitted');
      const next = await loadRegion(destination, 'month', { signal: request.signal });
      if (!next || request.signal.aborted) return;
      if (more) {
        showMore(current, next, control, status);
        return;
      }
      const target = source && intakeTarget(next, source);
      if (source && !target) throw new Error('Missing event');
      const heading = next.querySelector('#month-label');
      if (!heading) throw new Error('Missing month heading');
      rememberScroll();
      calendarSource = nextSource;
      const active = document.activeElement;
      replace(current, next, () => sameMonthControl(next, control) || sameMonthControl(next, active) || heading);
      if (!fromHistory) visitUrl(url);
      monthSearch = url.search;
      if (target) jumpToEvent(target);
      status.textContent = sharing ? sharing.done : dayLabel ? `Wybrano: ${dayLabel}.` : `Wyświetlono: ${heading.textContent.trim()}.`;
    } catch {
      if (request.signal.aborted) return;
      status.textContent = '';
      if (more) {
        showError(current, control, 'Nie udało się wczytać kolejnych wydarzeń', 'Lista się nie zmieniła. Spróbuj jeszcze raz.');
      } else if (sharing) {
        showError(current, current.querySelector('.list-head'), sharing.failed, 'Kalendarz się nie zmienił. Spróbuj jeszcze raz.');
      } else {
        showError(current, current.querySelector('.month-head'),
          label ? `Nie udało się wczytać: ${label}` : 'Nie udało się wczytać miesiąca',
          'Wyświetlany miesiąc się nie zmienił. Spróbuj jeszcze raz.');
      }
    } finally {
      setBusy(control, false);
    }
  }

  function refreshMarkup(current, next, heading, anchorIntake) {
    if (current.isEqualNode(next)) return;
    const active = document.activeElement;
    const href = active?.getAttribute('href');
    replace(current, next, () => byId(active?.id) || sameMonthControl(next, active) ||
      (href && [...next.querySelectorAll('a')].find(link => href === link.getAttribute('href'))) || byId(heading), anchorIntake);
  }

  async function refreshCalendar(sourceId, { anchorIntake } = {}) {
    try {
      let next;
      let version;
      do {
        // The URL may have no month query; use the actual month and selected day, not the new event's.
        // A navigation that overlaps this read owns the month; reread for its chosen view.
        while (monthRequest) await monthRequest.done;
        version = monthVersion;
        const url = new URL(location.href);
        const { month, selectedDay, shown, shared } = byId('month').dataset;
        url.search = new URLSearchParams({ month, submitted: sourceId, ...(selectedDay && { day: selectedDay }), shown, ...(shared && { shared }) });
        next = await loadRegion(url, 'month');
        if (!next) return;
      } while (version !== monthVersion);
      calendarSource = sourceId;
      refreshMarkup(byId('month'), next, 'month-label', anchorIntake);
    } catch { /* The saved result is still available from its item link. */ }
  }

  const paymentRequests = new Map();
  let homePaymentVersion = 0;

  // Intake may refresh the unpaid list without touching the latest paid confirmation.
  // If a payment changed while the GET was running, read the list again rather than apply stale rows.
  async function refresh(id, { destination = location.href, anchorIntake } = {}) {
    const url = new URL(destination, location.href);
    if (id !== 'payments-list' || !byId(id) || url.origin !== location.origin) return false;
    try {
      let next;
      let version;
      do {
        while (paymentRequests.has('payments')) await paymentRequests.get('payments');
        version = homePaymentVersion;
        next = await loadRegion(url, id);
        if (!next) return true;
      } while (version !== homePaymentVersion);
      refreshMarkup(byId(id), next, 'payments-label', anchorIntake);
      return true;
    } catch {
      return false;
    }
  }
  let typeRequest;
  let typeVersion = 0;

  // A type action replaces the whole card. Read a new item only when none is running, and again if one started meanwhile,
  // so neither answer undoes the other.
  async function loadUntyped(url) {
    let next;
    let version;
    do {
      while (typeRequest) await typeRequest;
      version = typeVersion;
      next = await loadRegion(url, 'untyped');
    } while (next && version !== typeVersion);
    return next;
  }
  window.householdRegions = { loadRegion, loadUntyped, preserveScroll, refresh, refreshCalendar, setBusy, showError };

  async function changePayment(form, control, url, current) {
    const status = byId('action-status');
    const { paymentAction, title } = form.dataset;
    const paid = paymentAction === 'paid';
    const data = new FormData(form, control);
    const errorHost = form.closest('.pay, .paid, .state');
    errorHost.querySelector('.action-problem')?.remove();
    setBusy(control, true);
    status.textContent = paid ? `Zapisuję jako zapłacone: ${title}…` : `Cofam zapłatę: ${title}…`;
    try {
      const next = await loadRegion(url, current.id, { method: 'POST', body: new URLSearchParams(data) });
      if (!next) return;
      replace(current, next, () => {
        if (current.id !== 'payments') return next;
        return (paid ? next.querySelector('.undo-button') : byId(`pay-${data.get('id')}`)) || byId('payments-label');
      });
      status.textContent = paid ? `Oznaczono jako zapłacone: ${title}.` : `Cofnięto. Nie zapłacono: ${title}.`;
    } catch {
      status.textContent = '';
      showError(errorHost, null, 'Nie udało się potwierdzić zmiany',
        'Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan.');
    } finally {
      setBusy(control, false);
    }
  }

  document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !form.matches('form[data-payment-action][data-region]')) return;
    const url = new URL(form.action);
    const current = byId(form.dataset.region);
    if (url.origin !== location.origin || !current?.contains(form)) return;
    event.preventDefault();
    if (paymentRequests.has(current.id)) return;
    if (current.id === 'payments') homePaymentVersion++;
    const control = event.submitter || form.querySelector('button[type="submit"]');
    const request = changePayment(form, control, url, current);
    paymentRequests.set(current.id, request);
    void request.finally(() => paymentRequests.delete(current.id));
  });

  async function askHome(form, current, button, url) {
    const input = form.elements.question;
    const body = current.querySelector('.ask-body');
    const progress = body.querySelector('[data-ask-progress]');
    const status = current.querySelector('#ask-status');
    const data = new URLSearchParams(new FormData(form));
    preserveScroll(() => {
      body.querySelector('[data-ask-result]')?.remove();
      input.removeAttribute('aria-invalid');
      input.setAttribute('aria-describedby', 'ask-hint');
      input.readOnly = true;
      setBusy(button, true);
      input.focus({ preventScroll: true });
      progress.hidden = false;
    });
    status.textContent = progress.querySelector('strong').textContent;
    try {
      const next = await loadRegion(url, current.id, { method: 'POST', body: data, timeout: 0 });
      if (!next || !current.isConnected) return;
      const nextBody = next.querySelector('.ask-body');
      const announcement = next.querySelector('#ask-status').textContent;
      replace(body, nextBody, () => nextBody.querySelector('#question'));
      status.textContent = announcement;
    } catch {
      status.textContent = '';
      const template = current.querySelector('#ask-connection-failure');
      const failure = template.content.firstElementChild.cloneNode(true);
      failure.setAttribute('role', 'alert');
      preserveScroll(() => body.append(failure));
    } finally {
      if (progress.isConnected) preserveScroll(() => { progress.hidden = true; });
      input.readOnly = false;
      setBusy(button, false);
    }
  }

  document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !form.matches('form[data-ask]')) return;
    const url = new URL(form.action);
    const current = form.closest('#ask');
    if (!current || url.origin !== location.origin) return;
    event.preventDefault();
    const button = form.querySelector('button[type="submit"]');
    if (!button.hasAttribute('aria-busy')) void askHome(form, current, button, url);
  });

  async function saveAnswer(form, current, button) {
    const status = byId('ask-status');
    const data = new URLSearchParams(new FormData(form));
    form.querySelector('.action-problem')?.remove();
    setBusy(button, true);
    try {
      const next = await loadRegion(form.action, current.id, { method: 'POST', body: data });
      if (!next || !current.isConnected) return;
      const link = next.querySelector('.ask-saved a');
      replace(current, next, () => link || next.querySelector('[role="alert"]'));
      status.textContent = link ? 'Zapisano jako notatkę.' : '';
    } catch {
      if (current.isConnected) showError(form, null, 'Nie udało się potwierdzić zapisu',
        'Sprawdź w Zapisanych, czy notatka już tam jest. Jeśli nie, spróbuj jeszcze raz.');
    } finally {
      setBusy(button, false);
    }
  }

  document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !form.matches('form[data-ask-save]')) return;
    const current = form.closest('#ask-keep');
    if (!current || new URL(form.action).origin !== location.origin) return;
    event.preventDefault();
    const button = form.querySelector('button[type="submit"]');
    if (!button.hasAttribute('aria-busy')) void saveAnswer(form, current, button);
  });

  const proofActions = {
    read: { progress: 'Odczytuję skrzynkę testową…', done: 'Odczyt zakończony.' },
    disconnect: { progress: 'Odłączam skrzynkę testową…', done: 'Odłączono skrzynkę testową.' },
  };

  async function changeProof(form, control, current) {
    const status = byId('action-status');
    const action = proofActions[form.dataset.proofAction];
    form.querySelector('.action-problem')?.remove();
    setBusy(control, true);
    status.textContent = action.progress;
    try {
      // The server gives Google a minute.
      const next = await loadRegion(form.action, current.id, { method: 'POST', body: new URLSearchParams(new FormData(form)), timeout: 75_000 });
      if (!next) return;
      replace(current, next, () => byId('gmail-proof-label'));
      status.textContent = next.querySelector('[role="alert"]') ? '' : action.done;
    } catch {
      status.textContent = '';
      showError(form, null, 'Nie udało się potwierdzić zmiany',
        'Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan.');
    } finally {
      setBusy(control, false);
    }
  }

  let proofRequest;
  document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !form.matches('form[data-proof-action]')) return;
    event.preventDefault();
    if (proofRequest) return;
    proofRequest = changeProof(form, form.querySelector('button'), byId('gmail-proof')).finally(() => { proofRequest = null; });
  });

  async function changeSharing(form, control, current) {
    const status = byId('action-status');
    const data = new FormData(form, control);
    current.querySelector('.shared-now')?.remove();
    current.querySelector('.action-problem')?.remove();
    setBusy(control, true);
    status.textContent = 'Zapisuję…';
    try {
      const next = await loadRegion(form.action, current.id, { method: 'POST', body: new URLSearchParams(data) });
      if (!next) return;
      const confirmation = next.querySelector('.shared-now')?.textContent.trim();
      if (!confirmation) throw new Error('Missing confirmation');
      replace(current, next, () => next.querySelector('button'));
      status.textContent = `${confirmation}.`;
    } catch {
      status.textContent = '';
      showError(current, null, 'Nie udało się potwierdzić zmiany',
        'Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan.');
    } finally {
      setBusy(control, false);
    }
  }

  document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !form.matches('form[data-sharing]')) return;
    event.preventDefault();
    const control = event.submitter || form.querySelector('button');
    if (!control.hasAttribute('aria-busy')) void changeSharing(form, control, form.closest('#sharing'));
  });

  function bindTypes(typeRegion) {
    const status = byId('action-status');
    const itemIn = (region, id) => [...region.querySelectorAll('article[data-type-item]')]
      .find(item => item.dataset.typeItem === id);

    function applyAssignment(next, item, confirmation) {
      const card = next.querySelector('.untyped');
      if (card) {
        const oldRest = typeRegion.querySelector('.rest');
        const rest = card.querySelector('.rest');
        const wasInRest = oldRest?.contains(item);
        if (rest && oldRest?.open) rest.open = true;
        const group = wasInRest && rest ? rest : card;
        const ordered = [...typeRegion.querySelectorAll('article[data-type-item]')];
        const before = ordered.slice(ordered.indexOf(item) + 1)
          .map(later => itemIn(card, later.dataset.typeItem))
          .find(later => later?.parentElement === group);
        if (before) before.before(confirmation);
        else if (!wasInRest && rest) rest.before(confirmation);
        else group.append(confirmation);
      }
      const hadFocus = typeRegion.contains(document.activeElement);
      preserveScroll(() => typeRegion.replaceChildren(...next.children));
      if (hadFocus) focusNearby(confirmation.querySelector('a'));
      status.textContent = confirmation.dataset.typeConfirmation;
    }

    async function changeType(form, control, url, item) {
      const action = form.dataset.typeAction;
      const errorHost = action === 'accept' ? form.closest('.choices') : form;
      preserveScroll(() => {
        errorHost.querySelector('.action-problem')?.remove();
        errorHost.querySelector('[data-type-refusal]')?.remove();
      });
      const data = new FormData(form, control);
      setBusy(control, true);
      status.textContent = `Przypisuję typ: ${item.dataset.typeTitle}…`;
      try {
        const next = await loadRegion(url, typeRegion.id, { method: 'POST', body: new URLSearchParams(data) });
        if (!next) return;
        if (next.dataset.typeItem !== item.dataset.typeItem) throw new Error('Unexpected type response');
        const updated = itemIn(next, item.dataset.typeItem);
        if (next.dataset.typeOutcome === 'assigned') {
          const confirmation = next.querySelector('[data-type-confirmation]');
          if (updated || !confirmation?.dataset.typeConfirmation || !confirmation.querySelector('a[href]')) {
            throw new Error('Missing assignment');
          }
          applyAssignment(next, item, confirmation);
        } else if (next.dataset.typeOutcome === 'refused') {
          const problem = next.querySelector('[data-type-refusal]');
          if (updated?.querySelector('[role="alert"]')) {
            const hadFocus = item.contains(document.activeElement);
            preserveScroll(() => item.replaceWith(updated));
            if (hadFocus) focusNearby(updated.querySelector('[aria-invalid="true"]') ||
              updated.querySelector('.choices details[open] summary, .accept button') || updated.querySelector('.choices summary, .picker select'));
          } else if (problem) {
            preserveScroll(() => errorHost.append(problem));
          } else {
            throw new Error('Missing refusal');
          }
          status.textContent = '';
        } else {
          throw new Error('Missing type outcome');
        }
      } catch {
        status.textContent = '';
        showError(errorHost, null, 'Nie udało się potwierdzić zmiany',
          'Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan.');
      } finally {
        setBusy(control, false);
        typeRequest = null;
      }
    }

    typeRegion.addEventListener('submit', event => {
      const form = event.target;
      if (event.defaultPrevented || !form.matches('form[data-type-action]')) return;
      const url = new URL(form.action);
      const item = form.closest('article[data-type-item]');
      if (!item || url.origin !== location.origin) return;
      event.preventDefault();
      if (typeRequest) return;
      typeVersion++;
      typeRequest = changeType(form, event.submitter || form.querySelector('button'), url, item);
    });
  }

  function plainLink(event, link) {
    return link && !event.defaultPrevented && event.button === 0 && !event.metaKey && !event.ctrlKey &&
      !event.shiftKey && !event.altKey && !link.target && link.origin === location.origin;
  }

  document.addEventListener('click', event => {
    const link = event.target.closest('a[data-region="month"]');
    if (!plainLink(event, link)) return;
    if (!byId('month')) return;
    event.preventDefault();
    if (!monthRequest) void navigateMonth(new URL(link.href), link);
  });

  function bindSavedSearch(searchForm) {
    const status = byId('action-status');
    const query = byId('q');
    const type = byId('type');
    let renderedUrl = location.href;
    let renderedIndex = here.index;
    let searchRequest;

    async function showSaved(url, control, clearLink, historyIndex) {
      const request = new AbortController();
      searchRequest = request;
      const found = byId('found');
      const results = byId('results');
      const finder = searchForm.parentElement;
      preserveScroll(() => {
        finder.querySelector('.action-problem')?.remove();
        results.querySelector('.action-problem')?.remove();
      });
      setBusy(control, true);
      status.textContent = clearLink ? 'Wczytuję wszystkie zapisane…' : 'Szukam…';
      try {
        const nextResults = await loadRegion(url, 'results', { signal: request.signal });
        if (!nextResults || request.signal.aborted) return;
        const page = nextResults.ownerDocument;
        const nextFound = page.getElementById('found');
        const nextCount = nextFound?.querySelector('p');
        const nextQuery = page.getElementById('q');
        const nextType = page.getElementById('type');
        if (!nextFound || !nextResults.firstElementChild ||
            (!nextFound.hidden && (!nextCount || !nextQuery || !nextType))) throw new Error('Missing saved view');

        const active = document.activeElement;
        const needsFocus = found.contains(active) || results.contains(active);
        const selectedType = nextType?.value ?? '';
        rememberScroll();
        preserveScroll(() => {
          found.replaceWith(nextFound);
          results.replaceWith(nextResults);
          query.value = nextQuery?.value ?? url.searchParams.get('q') ?? '';
          if (nextType && type.innerHTML !== nextType.innerHTML) type.replaceChildren(...nextType.children);
          type.value = selectedType;
        });
        if (needsFocus) {
          const fallback = !nextCount && nextResults.querySelector('h2');
          if (fallback) fallback.tabIndex = -1;
          focusNearby(nextCount || fallback);
        }
        if (historyIndex === undefined) visitUrl(url);
        renderedIndex = here.index;
        renderedUrl = url.href;
        status.textContent = `${nextCount?.textContent.trim() || 'Wszystkie zapisane: 0'}.`;
      } catch {
        if (request.signal.aborted) return;
        if (historyIndex !== undefined && historyIndex !== renderedIndex) history.go(renderedIndex - historyIndex);
        status.textContent = '';
        showError(clearLink?.parentElement || finder, clearLink ? (clearLink.closest('.found') || clearLink) : searchForm,
          clearLink ? 'Nie udało się wyczyścić' : 'Nie udało się wyszukać',
          clearLink && results.contains(clearLink) ? 'Widok się nie zmienił. Spróbuj jeszcze raz.'
            : 'Poniżej są nadal poprzednie wyniki. Spróbuj jeszcze raz.');
      } finally {
        setBusy(control, false);
        if (searchRequest === request) searchRequest = null;
      }
    }

    searchForm.addEventListener('submit', event => {
      if (event.defaultPrevented) return;
      event.preventDefault();
      if (searchRequest) return;
      const url = new URL(searchForm.action);
      for (const [name, value] of new FormData(searchForm)) {
        if (value) url.searchParams.set(name, value);
      }
      void showSaved(url, event.submitter || searchForm.querySelector('button'));
    });

    searchForm.closest('main').addEventListener('click', event => {
      const link = event.target.closest('a[data-clear-saved]');
      if (!plainLink(event, link)) return;
      event.preventDefault();
      if (!searchRequest) void showSaved(new URL(link.href), link, link);
    });

    return {
      stop() {
        if (!searchRequest) return;
        searchRequest.abort();
        searchRequest = null;
        status.textContent = '';
      },
      async restore(url, index) {
        if (url.href !== renderedUrl || index !== renderedIndex) await showSaved(url, null, null, index);
      },
    };
  }

  // Page styles stay in the document and are switched on and off, so a page never shows without its own.
  const styles = new Map([...document.querySelectorAll('link[rel="stylesheet"]')]
    .map(link => [link.href, { link, ready: Promise.resolve() }]));

  async function loadStyles(page) {
    const wanted = [];
    for (const { href } of page.querySelectorAll('link[rel="stylesheet"]')) {
      if (!styles.has(href)) {
        const link = document.createElement('link');
        link.rel = 'stylesheet';
        link.media = 'not all';
        link.href = href;
        const ready = new Promise((resolve, reject) => {
          link.onload = resolve;
          link.onerror = () => {
            styles.delete(href);
            link.remove();
            reject(new Error('Missing styles'));
          };
        });
        styles.set(href, { link, ready });
        // Keep the page's own order: shared styles, page styles, feedback.
        const previous = styles.get(wanted.at(-1))?.link;
        if (previous) previous.after(link);
        else document.head.append(link);
      }
      wanted.push(href);
    }
    await Promise.all(wanted.map(href => styles.get(href).ready));
    return wanted;
  }

  function useStyles(wanted) {
    for (const [href, { link }] of styles) {
      if (!link.sheet) continue;
      link.sheet.disabled = !wanted.includes(href);
      if (wanted.includes(href)) link.sheet.media.mediaText = 'all';
    }
  }

  function bindPage() {
    monthSearch = location.search;
    // An intake may still be refreshing the calendar of the page before: make it read this page's month.
    monthVersion++;
    calendarSource = document.querySelector('#intake-feedback [data-intake-event]')?.dataset.intakeEvent;
    if (byId('types')) bindTypes(byId('types'));
    savedView = byId('saved-search') ? bindSavedSearch(byId('saved-search')) : null;
  }

  function stopRegionRequests() {
    savedView?.stop();
    if (!monthRequest) return;
    monthRequest.request.abort();
    monthVersion++;
    monthRequest = null;
    byId('action-status').textContent = '';
  }

  function swapPage(page, wanted) {
    useStyles(wanted);
    document.title = page.title;
    document.body.replaceChildren(...page.body.childNodes);
    bindPage();
    document.dispatchEvent(new Event('household:page'));
  }

  // A live region announces only what changes after it is on the page.
  function announce(message) {
    const status = byId('action-status');
    if (status && message) setTimeout(() => { status.textContent ||= message; }, 100);
  }

  // Replaces the whole page. An `entry` means Back or Forward: the browser has already changed the URL.
  // `loaded` is a page that a submitted form has already brought; `scrollY` is where a new entry starts.
  async function showPage(url, { entry, savedList = null, loaded: brought, scrollY, message }) {
    pageRequest?.abort();
    stopRegionRequests();
    const request = new AbortController();
    pageRequest = request;
    try {
      const loaded = brought ?? await load(url, 'page', { signal: request.signal });
      if (!loaded || request.signal.aborted) return;
      const { page } = loaded;
      if (!page.body.hasAttribute('data-household-page')) throw new Error('Not a Household page');
      const wanted = await loadStyles(page);
      if (request.signal.aborted) return;
      // A month or a search asked for while this page was loading belongs to the page being left.
      stopRegionRequests();
      if (!entry) {
        rememberScroll();
        pushEntry(url, newId(), savedList);
      }
      shownVisit = here.visit;
      swapPage(page, wanted);
      showPosition(here, scrollY);
      announce(message);
    } catch {
      if (request.signal.aborted) return;
      if (entry) location.reload();
      else location.assign(url);
    } finally {
      if (pageRequest === request) pageRequest = null;
    }
  }

  const pageActions = {
    correct: { progress: 'Zapisuję poprawki…', done: () => 'Zapisano poprawki.' },
    delete: { progress: 'Usuwam na zawsze…', done: form => `Usunięto: ${form.dataset.title}.` },
  };

  // Sends the form once. A redirect means it was done; any other Household page is the server's refusal, shown at the same URL.
  async function submitPage(form, control) {
    pageRequest?.abort();
    const request = new AbortController();
    pageRequest = request;
    const action = pageActions[form.dataset.pageAction];
    const status = byId('action-status');
    const errorHost = form.closest('section') || form.querySelector('.save');
    errorHost.querySelector('.action-problem')?.remove();
    setBusy(control, true);
    status.textContent = action.progress;
    try {
      const loaded = await load(form.action, 'page', { method: 'POST',
        body: new URLSearchParams(new FormData(form, control)), signal: request.signal });
      if (!loaded || request.signal.aborted) return;
      const { page } = loaded;
      if (!page.body.hasAttribute('data-household-page')) throw new Error('Not a Household page');
      if (!loaded.redirected) {
        const wanted = await loadStyles(page);
        if (request.signal.aborted) return;
        swapPage(page, wanted);
        window.scrollTo({ top: 0, behavior: 'instant' });
        const heading = byId('notice-title') || document.querySelector('h1');
        heading.tabIndex = -1;
        focusNearby(heading);
        return;
      }
      const arrived = new URL(loaded.url);
      const message = action.done(form);
      const { savedList } = here;
      if (form.dataset.pageAction !== 'delete') {
        await showPage(arrived, { loaded, savedList, message });
      } else if (savedList) {
        const list = new URL(savedList.url, location.origin);
        await showPage(list, { loaded: list.href === arrived.href ? loaded : null, scrollY: savedList.scrollY, message });
      } else {
        await showPage(arrived, { loaded, message });
      }
    } catch {
      if (request.signal.aborted) return;
      showError(errorHost, null, 'Nie udało się potwierdzić zmiany',
        'Spróbuj jeszcze raz albo odśwież stronę, aby zobaczyć aktualny stan.');
    } finally {
      status.textContent = '';
      setBusy(control, false);
      if (pageRequest === request) pageRequest = null;
    }
  }

  document.addEventListener('submit', event => {
    const form = event.target;
    if (event.defaultPrevented || !form.matches('form[data-page-action]')) return;
    event.preventDefault();
    const control = event.submitter || form.querySelector('button[type="submit"]');
    if (!control.hasAttribute('aria-busy')) void submitPage(form, control);
  });

  const pagePath = /^\/(?:items(?:\/[^/]+(?:\/(?:edit|delete))?)?|notes\/[^/]+)?$/;
  const itemIdIn = url => url.pathname.match(/^\/items\/([^/]+)/)?.[1];
  const isSamePage = (one, other) => one.pathname === other.pathname && one.search === other.search;

  function savedListFor(url) {
    if (!itemIdIn(url)) return null;
    if (location.pathname === '/items') return { url: location.pathname + location.search, scrollY: window.scrollY };
    return itemIdIn(location) === itemIdIn(url) ? here.savedList : null;
  }

  // A native anchor scrolls before it reports a new entry, so note the position before the click takes effect.
  document.addEventListener('click', event => {
    if (event.target.closest('a')) rememberScroll();
  }, true);

  document.addEventListener('click', event => {
    const link = event.target.closest('a[href]');
    if (!plainLink(event, link)) return;
    const url = new URL(link.href);
    if (!pagePath.test(url.pathname) || (url.hash && isSamePage(url, location))) return;
    event.preventDefault();
    void showPage(url, { savedList: savedListFor(url) });
  });

  window.addEventListener('popstate', async event => {
    if (!event.state?.visit) {
      // A native anchor on this page: the browser has scrolled to it already.
      here = { ...here, id: newId(), index: here.index + 1 };
      history.replaceState(here, '');
      return;
    }
    rememberScroll();
    pageRequest?.abort();
    stopRegionRequests();
    const entry = event.state;
    const url = new URL(location.href);
    here = entry;
    settled = false;
    if (entry.visit !== shownVisit) {
      await showPage(url, { entry });
      return;
    }
    if (savedView) await savedView.restore(url, entry.index);
    else if (byId('month') && url.search !== monthSearch) await navigateMonth(url, null, true);
    if (here === entry && !settled) showPosition(entry);
  });

  window.addEventListener('pagehide', rememberScroll);
  history.scrollRestoration = 'manual';
  // A reload, or Back from an original file.
  if (history.state?.visit) showPosition(here);
  history.replaceState(here, '');
  bindPage();

  // The Zapisane URL and scroll position its item was opened from, or null.
  window.householdPages = { savedListReturn: () => here.savedList && { ...here.savedList } };
})();
