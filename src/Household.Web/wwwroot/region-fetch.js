(() => {
  const status = document.getElementById('action-status');
  if (!status || !window.fetch || !window.DOMParser || !history.pushState) return;

  const header = 'X-Household-Region';
  const parser = new DOMParser();
  const byId = id => document.getElementById(id);

  async function loadRegion(url, id, options) {
    const response = await fetch(url, { mode: 'same-origin', cache: 'no-store',
      headers: { [header]: id }, ...options });
    const signIn = new URL('/sign-in', location.origin).href;
    if (response.redirected && response.url === signIn) {
      // Navigate with a GET, not a retry of the original request (which may be a payment POST).
      location.assign(signIn);
      return null;
    }
    if (!response.ok) throw new Error('Region request failed');
    const html = parser.parseFromString(await response.text(), 'text/html');
    const region = html.getElementById(id);
    if (!region) throw new Error('Missing region');
    return region;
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

  function setBusy(control, busy) {
    if (!control) return;
    if (busy) control.setAttribute('aria-busy', 'true');
    else control.removeAttribute('aria-busy');
    if (control instanceof HTMLButtonElement) {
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

  function visitMonthUrl(url) {
    if (url.href === location.href) return;
    history.scrollRestoration = 'manual';
    history.pushState(null, '', url);
  }

  function jumpToEvent(event) {
    event.tabIndex = -1;
    event.focus({ preventScroll: true });
    event.scrollIntoView();
  }

  async function showMonth(url, control, fromHistory = false) {
    const current = byId('month');
    const targetId = control && url.hash === '#event-new' ? 'event-new' : null;
    if (targetId && byId(targetId)) {
      visitMonthUrl(url);
      monthSearch = url.search;
      jumpToEvent(byId(targetId));
      return;
    }

    const direction = control?.dataset.direction || document.activeElement?.dataset.direction;
    const label = control?.dataset.monthLabel;
    const request = new AbortController();
    monthRequest = request;
    current.querySelector('.action-problem')?.remove();
    setBusy(control, true);
    status.textContent = label ? `Wczytuję: ${label}…` : 'Wczytuję miesiąc…';
    try {
      const next = await loadRegion(url, 'month', { signal: request.signal });
      if (!next || request.signal.aborted) return;
      const event = targetId && next.querySelector('#event-new');
      if (targetId && !event) throw new Error('Missing event');
      const heading = next.querySelector('#month-label');
      if (!heading) throw new Error('Missing month heading');
      replace(current, next, () => next.querySelector(`[data-direction="${direction}"]`) || heading);
      if (!fromHistory) visitMonthUrl(url);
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
      if (monthRequest === request) monthRequest = null;
    }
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
      const current = byId(id);
      const activeId = document.activeElement?.id;
      replace(current, next, () => byId(activeId) || byId('payments-label'));
      return true;
    } catch {
      return false;
    }
  }
  window.householdRegions = { refresh };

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

  document.addEventListener('click', event => {
    const link = event.target.closest('a[data-region="month"]');
    if (!link || event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey ||
      event.shiftKey || event.altKey || link.target || link.origin !== location.origin) return;
    if (!byId('month')) return;
    event.preventDefault();
    if (!monthRequest) void showMonth(new URL(link.href), link);
  });

  if (byId('month')) {
    window.addEventListener('popstate', () => {
      if (monthRequest) {
        monthRequest.abort();
        monthRequest = null;
        status.textContent = '';
      }
      if (location.search !== monthSearch) void showMonth(new URL(location.href), null, true);
    });
  }
})();
