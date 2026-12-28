const root = document.documentElement;
const theme = document.querySelector('.theme');
const dark = document.getElementById('theme-dark');
const light = document.getElementById('theme-light');

function syncThemeControl() {
  const isDark = root.dataset.theme === 'dark';
  dark.checked = isDark;
  light.checked = !isDark;
}

syncThemeControl();
window.addEventListener('pageshow', syncThemeControl);
theme.addEventListener('change', (event) => {
  root.dataset.theme = event.target.value;
  try { localStorage.setItem('household-theme', root.dataset.theme); } catch { /* Optional storage. */ }
});

const input = document.getElementById('file');
const fileName = document.getElementById('file-name');
const form = input.form;

function showFileName() {
  const file = input.files[0];
  fileName.textContent = file?.name ?? 'Nie wybrano pliku';
  fileName.parentElement.classList.toggle('chosen', !!file);
}

showFileName();
input.addEventListener('change', showFileName);
form.addEventListener('submit', (event) => {
  if (input.files[0]?.size > Number(form.dataset.maxBytes)) {
    event.preventDefault();
    const tooLarge = new URL(form.action);
    tooLarge.searchParams.set('tooLarge', 'true');
    window.location.assign(tooLarge);
  }
});
