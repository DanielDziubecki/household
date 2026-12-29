function setUpDraft(section) {
  const kind = section.dataset.draft;
  const template = document.getElementById(`${kind}-template`);
  const add = section.querySelector('.add');
  const rows = () => [...section.querySelectorAll('[data-row]')];
  let slot = Math.max(0, ...rows().map(row => Number(row.dataset.row.split('-')[1])));

  function refreshRows() {
    const current = rows();
    section.querySelector('.none').hidden = current.length > 0;
    section.querySelector('.hint').hidden = !current.some(row => !row.querySelector('[data-open-fields]').hidden);
    current.forEach((row, index) => {
      for (const number of row.querySelectorAll('[data-number]')) number.textContent = index + 1;
    });
  }

  add.addEventListener('click', () => {
    const row = template.content.firstElementChild.cloneNode(true);
    const key = `${kind}-${++slot}`;
    row.dataset.row = key;
    for (const field of row.querySelectorAll('[id], [name], [for]')) {
      for (const attribute of ['id', 'name', 'for']) {
        if (field.hasAttribute(attribute)) {
          field.setAttribute(attribute, field.getAttribute(attribute).replace(`${kind}-slot`, key));
        }
      }
    }
    add.before(row);
    refreshRows();
    row.querySelector(`[name="${key}-name"]`).focus();
  });

  section.addEventListener('click', event => {
    const action = event.target.closest('.row-action');
    if (!action) return;

    const row = action.closest('[data-row]');
    const identity = row.querySelector('[data-row-id]');
    if (!identity.value) {
      row.remove();
      refreshRows();
      add.focus();
      return;
    }

    const key = row.dataset.row;
    const fields = row.querySelector('[data-open-fields]');
    const folded = !fields.hidden;
    const removedName = row.querySelector('.removed-name');
    // Keep typed values in the form for restore or a rejected save, but identify this row as removed.
    fields.hidden = folded;
    removedName.hidden = !folded;
    const name = row.querySelector(`[name="${key}-name"]`).value.trim();
    if (name) removedName.querySelector('del').textContent = name;
    identity.name = `${key}-${folded ? 'remove' : 'id'}`;
    action.querySelector('[data-action]').textContent = folded ? 'Przywróć' : 'Usuń';
    refreshRows();
    action.focus();
  });
}

function setUpDrafts() {
  document.querySelectorAll('[data-draft]').forEach(setUpDraft);
}

setUpDrafts();
// region-fetch.js replaced the page without loading a new document.
document.addEventListener('household:page', setUpDrafts);
