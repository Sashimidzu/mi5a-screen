const $ = s => document.querySelector(s);
const icons = {
  screen: 'M3 4h18v13H3z M12 17v4 M8 21h8',
  check: 'M4 12l5 5L20 6',
  grid: 'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',
  focus: 'M3 3h18v12H3z M5 19h5v2H5z M14 19h5v2h-5z',
  full: 'M3 9V3h6 M15 3h6v6 M3 15v6h6 M15 21h6v-6',
  copy: 'M8 8h13v13H8z M4 16H3V3h13v1',
  users: 'M16 21v-2a6 6 0 0 0-6-6H8a6 6 0 0 0-6 6v2 M13 7a4 4 0 1 1-8 0 4 4 0 1 1 8 0 M17 4q6 3 0 7 M18 14q5 1 4 7',
  view: 'M2 12Q12 -4 22 12Q12 28 2 12 M15 12a3 3 0 1 1-6 0 3 3 0 1 1 6 0',
  play: 'M5 3l15 9-15 9z',
  stop: 'M5 5h14v14H5z'
};
const icon = k => '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="' + icons[k] + '"/></svg>';
for (const key of ['grid', 'focus', 'full', 'view']) $('#' + key).innerHTML = icon(key);
let state, selected = [],
  focusId = 0,
  previous = '',
  urls = {},
  toastTimer;
const stage = $('#stage'),
  fps = $('#fps'),
  q = $('input');
const key = location.hash.slice(1);
const ws = new WebSocket('ws://' + location.host + '/ws', /^[A-F0-9]{48}$/.test(key) ? [key] : []);
ws.binaryType = 'arraybuffer';
const live = () => state.ids.length > 0;
const ids = () => live() ? state.ids : selected;

function send(list, demo = state.demo) {
  ws.send(JSON.stringify({
    ids: list,
    demo,
    fps: +fps.value,
    quality: +q.value
  }));
}

function clearImages() {
  Object.values(urls).forEach(url => URL.revokeObjectURL(url));
  urls = {};
}

function render() {
  const active = live();
  const list = ids();
  if (list.length < 2 || !list.includes(focusId)) focusId = 0;
  $('#real').disabled = !state.hasReal || active;
  $('#fake').disabled = active;
  $('#real').classList.toggle('active', !state.demo);
  $('#fake').classList.toggle('active', state.demo);
  $('#note').textContent = state.demo ? 'Два тестовых экрана. Рабочий стол не захватывается.' : active ? 'Чтобы изменить источники или качество, остановите эфир.' : 'Выберите один или несколько экранов. Их увидят все, кто откроет адрес в вашей сети.';
  $('#choices').replaceChildren();
  for (const s of state.screens) {
    const b = document.createElement('button');
    const checked = list.includes(s.id);
    b.className = 'choice' + (checked ? ' active' : '');
    b.setAttribute('aria-pressed', checked);
    b.disabled = active && !checked;
    b.innerHTML = icon('screen') + '<span>Экран ' + s.id + '<small>' + s.width + ' × ' + s.height + '</small></span><b>' + (checked ? icon('check') : '') + '</b>';
    b.onclick = () => {
      if (active) {
        if (checked) {
          focusId = s.id;
          render()
        }
        return
      }
      selected = checked ? selected.filter(id => id !== s.id) : [...selected, s.id].sort((a, b) => a - b);
      render();
    };
    $('#choices').append(b);
  }
  fps.disabled = q.disabled = active;
  $('#qLabel').hidden = state.demo;
  $('#toggle').innerHTML = active ? icon('stop') + 'Остановить эфир' : icon('play') + 'Начать трансляцию';
  $('#toggle').disabled = !list.length;
  $('#status').className = active ? 'live' : '';
  $('#status').textContent = active ? 'В ЭФИРЕ' : 'Нет эфира';
  $('#message').textContent = state.error || '';
  $('#grid').classList.toggle('active', !focusId);
  $('#focus').classList.toggle('active', !!focusId);
  $('#focus').disabled = list.length < 2;
  stage.replaceChildren();
  stage.className = list.length <= 1 ? 'one' : focusId ? 'focus' : '';
  const strip = document.createElement('div');
  strip.id = 'strip';
  for (const id of list) {
    const tile = document.createElement('button');
    tile.className = 'tile';
    tile.title = 'Экран ' + id + ' • ' + (focusId === id ? 'К сетке' : 'Увеличить');
    tile.innerHTML = (active ? '<img alt="Экран ' + id + '" id="img' + id + '">' : '<div class="empty">' + icon('screen') + '<b>Экран ' + id + '</b>Готов к показу</div>') +
      (active ? '<span class="tag">' + icon('screen') + 'Экран ' + id + '</span>' : '');
    if (active && urls[id]) tile.firstChild.src = urls[id];
    tile.onclick = () => {
      if (list.length > 1) {
        focusId = focusId === id ? 0 : id;
        render()
      } else fullscreen()
    };
    (focusId && focusId !== id ? strip : stage).append(tile);
  }
  if (focusId && list.length > 1) stage.append(strip);
  if (!list.length) stage.innerHTML = '<div class="empty">' + icon('screen') + '<b>' + (state.admin ? 'Выберите экран' : 'Ожидание трансляции') + '</b>' + (state.admin ? 'Отметьте источники в панели' : 'Изображение появится автоматически') + '</div>';
  fit();
}

function fit() {
  stage.style.setProperty('--cap', stage.clientWidth * 9 / 16 + 'px')
}
new ResizeObserver(fit).observe(stage);
ws.onmessage = ({
  data
}) => {
  if (typeof data !== 'string') {
    const id = new Uint8Array(data)[0],
      img = $('#img' + id);
    if (!img) return;
    if (urls[id]) URL.revokeObjectURL(urls[id]);
    urls[id] = URL.createObjectURL(new Blob([data.slice(1)], {
      type: 'image/jpeg'
    }));
    img.src = urls[id];
    return;
  }
  const next = JSON.parse(data);
  if (!state || next.demo !== state.demo) {
    selected = next.admin ? next.screens.slice(0, next.demo ? 2 : 1).map(s => s.id) : [];
    focusId = 0;
    fps.value = next.fps;
    q.value = next.quality;
    q.oninput();
  }
  state = next;
  $('#people').innerHTML = icon('users') + state.viewers;
  $('time').textContent = live() ? new Date(state.seconds * 1000).toISOString().slice(11, 19) : '';
  const signature = JSON.stringify([state.ids, state.demo, state.error, state.admin]);
  if (previous === signature) return;
  previous = signature;
  clearImages();
  $('#role').textContent = state.admin ? 'Панель ведущего' : 'Просмотр';
  $('#demo').hidden = !state.demo;
  $('aside').hidden = $('#toggle').hidden = $('#view').hidden = !state.admin;
  $('#copy').innerHTML = icon('copy') + state.address.slice(7);
  render();
};
ws.onclose = () => {
  clearImages();
  stage.replaceChildren();
  $('#toggle').disabled = true;
  $('aside').hidden = true;
  $('#focus').disabled = $('#grid').disabled = true;
  $('time').textContent = '';
  $('#status').textContent = 'Отключено';
  $('#status').className = '';
  $('#message').textContent = 'Соединение закрыто. Обновите страницу для подключения.';
};
q.oninput = () => $('output').textContent = q.value + '%';
$('#real').onclick = () => {
  if (state.demo) send([], false)
};
$('#fake').onclick = () => {
  if (!state.demo) send([], true)
};
$('#toggle').onclick = () => send(live() ? [] : selected);
$('#grid').onclick = () => {
  focusId = 0;
  render()
};
$('#focus').onclick = () => {
  focusId = ids()[0];
  render()
};
$('#view').onclick = () => window.open(state.address, '_blank', 'noopener,noreferrer');

function fullscreen() {
  if (document.fullscreenElement) document.exitFullscreen();
  else $('section').requestFullscreen?.()
}
$('#full').onclick = fullscreen;
$('#copy').onclick = async () => {
  try {
    await navigator.clipboard.writeText(state.address);
    $('#toast').textContent = 'Адрес зрителя скопирован';
    $('#toast').hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => $('#toast').hidden = true, 2200);
  } catch {
    prompt('Адрес зрителя', state.address)
  }
};
