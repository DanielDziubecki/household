(() => {
  const status = document.getElementById('action-status');
  if (!status || !window.fetch || !window.DOMParser || !history.pushState) return;

  const header = 'X-Household-Region';
  const parser = new DOMParser();
  const byId = id => document.getElementById(id);

  async function loadRegion(url, id, { signal, timeout = 15_000, ...options } = {}) {
    const request = new AbortController();
    const abort = () => request.abort();
    if (signal?.aborted) abort();
    signal?.addEventListener('abort', abort, { once: true });
    // A reading has no deadline here: the server bounds it and reports its own timeout.
    const deadline = timeout && setTimeout(abort, timeout);
    try {
      const response = await fetch(url, { mode: 'same-origin', cache: 'no-store',
        headers: { [header]: id }, ...options, signal: request.signal });
      request.signal.throwIfAborted();
      const signIn = new URL('/sign-in', location.origin).href;
      if (response.redirected && response.url === signIn) {
        // Navigate with a GET, not a retry of the original request (which may be a POST).
        location.assign(signIn);
        return null;
      }
      if (!response.ok) throw new Error('Region request failed');
      const html = parser.parseFromString(await response.text(), 'text/html');
      const region = html.getElementById(id);
      if (!region) throw new Error('Missing region');
      return region;
    } finally {
      clearTimeout(deadline);
      signal?.removeEventListener('abort', abort);
    }
  }

  function preserveScroll(update) {
    const { scrollX, scrollY } = window;
    update();
    window.scrollTo({ left: scrollX, top: scrollY, behavior: 'instant' });
  }

  function replace(current, next, focus) {
    preserveScroll(() => {
      const hadFocus = current.contains(document.activeElement);
      current.replaceWith(next);
      if (hadFocus) focus?.()?.focus({ preventScroll: true });
    });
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

  let monthSearch = location.search;
  let monthRequest;
  let monthVersion = 0;
  let calendarSource;

  function syncIntakeJump() {
    const link = document.querySelector('#intake-feedback [data-intake-event]');
    if (link) link.hidden = link.dataset.intakeEvent !== calendarSource || !byId('event-new');
  }

  function visitUrl(url, state = null) {
    if (url.href === location.href) return;
    history.scrollRestoration = 'manual';
    history.pushState(state, '', url);
  }

  function jumpToEvent(event) {
    event.tabIndex = -1;
    event.focus({ preventScroll: true });
    event.scrollIntoView();
  }

  function navigateMonth(url, control, fromHistory = false) {
    const request = new AbortController();
    monthVersion++;
    const action = { request, done: showMonth(url, control, fromHistory, request) };
    monthRequest = action;
    void action.done.finally(() => {
      if (monthRequest === action) monthRequest = null;
    });
  }

  async function showMonth(url, control, fromHistory, request) {
    const current = byId('month');
    const targetId = control && url.hash === '#event-new' ? 'event-new' : null;
    if (targetId && byId(targetId)) {
      visitUrl(url);
      monthSearch = url.search;
      jumpToEvent(byId(targetId));
      return;
    }

    const direction = control?.dataset.direction || document.activeElement?.dataset.direction;
    const label = control?.dataset.monthLabel;
    current.querySelector('.action-problem')?.remove();
    setBusy(control, true);
    status.textContent = label ? `Wczytuję: ${label}…` : 'Wczytuję miesiąc…';
    try {
      const destination = new URL(url);
      if (calendarSource) destination.searchParams.set('submitted', calendarSource);
      const next = await loadRegion(destination, 'month', { signal: request.signal });
      if (!next || request.signal.aborted) return;
      const event = targetId && next.querySelector('#event-new');
      if (targetId && !event) throw new Error('Missing event');
      const heading = next.querySelector('#month-label');
      if (!heading) throw new Error('Missing month heading');
      replace(current, next, () => next.querySelector(`[data-direction="${direction}"]`) || heading);
      syncIntakeJump();
      if (!fromHistory) visitUrl(url);
      monthSearch = url.search;
      if (event) jumpToEvent(event);
      status.textContent = `Wyświetlono: ${heading.textContent.trim()}.`;
    } catch {
      if (request.signal.aborted) return;
      status.textContent = '';
      showError(current, current.querySelector('.month-head'),
        label ? `Nie udało się wczytać: ${label}` : 'Nie udało się wczytać miesiąca',
        'Wyświetlany miesiąc się nie zmienił. Spróbuj jeszcze raz.');
    } finally {
      setBusy(control, false);
    }
  }

  function refreshMarkup(current, next, heading) {
    if (current.isEqualNode(next)) return;
    const active = document.activeElement;
    const key = active?.getAttribute('data-direction') || active?.getAttribute('href');
    replace(current, next, () => byId(active?.id) || (key && [...next.querySelectorAll('a')].find(link =>
      key === link.dataset.direction || key === link.getAttribute('href'))) || byId(heading));
  }

  async function refreshCalendar(sourceId) {
    try {
      let next;
      let version;
      do {
        // The URL may have no month query; use the actual month, not the new event's month.
        // A navigation that overlaps this read owns the month; reread for its chosen view.
        while (monthRequest) await monthRequest.done;
        version = monthVersion;
        const url = new URL(location.href);
        url.search = new URLSearchParams({ month: byId('month').dataset.month, submitted: sourceId });
        next = await loadRegion(url, 'calendar');
        if (!next) return;
      } while (version !== monthVersion);
      calendarSource = sourceId;
      for (const id of ['week', 'month']) {
        refreshMarkup(byId(id), next.querySelector(`#${id}`), `${id}-label`);
      }
      syncIntakeJump();
    } catch { /* The saved result is still available from its item link. */ }
  }

  const paymentRequests = new Map();
  let homePaymentVersion = 0;

  // Intake may refresh the unpaid list without touching the latest paid confirmation.
  // If a payment changed while the GET was running, read the list again rather than apply stale rows.
  async function refresh(id, destination = location.href) {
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
      refreshMarkup(byId(id), next, 'payments-label');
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
  window.householdRegions = { loadRegion, loadUntyped, preserveScroll, refresh, refreshCalendar, setBusy };

  async function changePayment(form, control, url, current) {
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

  const typeRegion = byId('types');
  if (typeRegion) {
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
              updated.querySelector('.choices details[open] summary, .accept button') || updated.querySelector('.choices summary'));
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
    if (!monthRequest) navigateMonth(new URL(link.href), link);
  });

  const searchForm = byId('saved-search');
  if (searchForm) {
    const query = byId('q');
    const type = byId('type');
    let renderedUrl = location.href;
    let renderedEntry = history.state?.savedEntry ?? 0;
    let searchRequest;
    history.replaceState({ savedEntry: renderedEntry }, '');
    history.scrollRestoration = 'manual';

    async function showSaved(url, control, clearLink, historyEntry) {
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
        if (historyEntry !== undefined) renderedEntry = historyEntry;
        else if (url.href !== location.href) visitUrl(url, { savedEntry: ++renderedEntry });
        renderedUrl = url.href;
        status.textContent = `${nextCount?.textContent.trim() || 'Wszystkie zapisane: 0'}.`;
      } catch {
        if (request.signal.aborted) return;
        if (historyEntry !== undefined && historyEntry !== renderedEntry) history.go(renderedEntry - historyEntry);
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

    document.addEventListener('click', event => {
      const link = event.target.closest('a[data-clear-saved]');
      if (!plainLink(event, link)) return;
      event.preventDefault();
      if (!searchRequest) void showSaved(new URL(link.href), link, link);
    });

    window.addEventListener('popstate', event => {
      if (searchRequest) {
        searchRequest.abort();
        searchRequest = null;
        status.textContent = '';
      }
      const entry = event.state?.savedEntry ?? 0;
      if (location.href !== renderedUrl || entry !== renderedEntry) void showSaved(new URL(location.href), null, null, entry);
    });
  }

  if (byId('month')) {
    window.addEventListener('popstate', () => {
      if (monthRequest) {
        monthRequest.request.abort();
        monthVersion++;
        monthRequest = null;
        status.textContent = '';
      }
      if (location.search !== monthSearch) navigateMonth(new URL(location.href), null, true);
    });
  }
})();
