const $ = selector => document.querySelector(selector);
const money = value => new Intl.NumberFormat('vi-VN', { style: 'currency', currency: 'VND', maximumFractionDigits: 2 }).format(value);
const uuid = value => typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value);
const element = (tag, className = '', text) => {
  const node = document.createElement(tag);
  node.className = className;
  if (text !== undefined) node.textContent = text;
  return node;
};
const statusNames = { Pending: 'Chờ tiếp nhận', Preparing: 'Đang chuẩn bị', Ready: 'Sẵn sàng', Cancelled: 'Đã hủy' };
let config, api, table, storageKey, state;
let menu = [], orders = [], credits = [], category = 'Tất cả', sending = false, storageHealthy = true;
let ordersLoaded = false, checkedPending = false, stopped = false, pollTimer, menuController, ordersController, ordersPromise, ordersSession;
let lastOrderRefreshSucceeded = false;
const controllers = new Set();

function notify(text, type = 'success') {
  $('#notice').textContent = text;
  $('#notice').className = `notice ${type}`;
  $('#notice').setAttribute('role', type === 'error' ? 'alert' : 'status');
  $('#notice').hidden = !text;
}
function connected(ok) {
  $('#connection').textContent = ok ? 'Đã đồng bộ' : 'Chưa đồng bộ';
  $('#connection').className = `connection ${ok ? 'online' : 'offline'}`;
}
function freshState() {
  return { version: 1, sessionId: crypto.randomUUID(), customerCode: `KH-${crypto.randomUUID().slice(0, 8).toUpperCase()}`, cart: [], notes: '', pending: null };
}
function readState() {
  const saved = localStorage.getItem(storageKey);
  if (!saved) return freshState();
  const value = JSON.parse(saved);
  if (value.version !== 1 || !uuid(value.sessionId) || typeof value.customerCode !== 'string' || !Array.isArray(value.cart))
    throw new Error('Thông tin lượt khách đã lưu không hợp lệ. Hãy xóa dữ liệu trang cho bàn này rồi tải lại.');
  value.cart = value.cart.filter(x => Number.isInteger(x.id) && x.id > 0 && Number.isInteger(x.quantity) && x.quantity > 0 && x.quantity <= 1000)
    .map(x => ({ id: x.id, quantity: x.quantity, notes: typeof x.notes === 'string' ? x.notes.slice(0, 1000) : '' }));
  value.notes = typeof value.notes === 'string' ? value.notes.slice(0, 1000) : '';
  return value;
}
function persist() {
  try { localStorage.setItem(storageKey, JSON.stringify(state)); storageHealthy = true; return true; }
  catch {
    storageHealthy = false;
    notify('Trình duyệt chưa lưu được lượt khách. Hãy cho phép lưu dữ liệu trang trước khi gửi đơn.', 'error');
    return false;
  }
}
function locked() { return sending || Boolean(state?.pending); }
function safeUrl(value, base) {
  try { const url = new URL(value, base); return ['http:', 'https:'].includes(url.protocol) ? url.href : ''; }
  catch { return ''; }
}
function imageFor(dish) {
  if (dish?.imageUrl && !dish.imageUrl.includes('menu-placeholder.svg')) return safeUrl(dish.imageUrl, api);
  return credits.find(x => x.id === dish?.id)?.imageUrl || safeUrl('/images/menu-placeholder.svg', api);
}
function photo(dish, className = '') {
  const img = element('img', className);
  img.src = imageFor(dish);
  img.alt = `Ảnh minh họa ${dish?.name || 'món ăn'}`;
  img.loading = 'lazy';
  img.addEventListener('error', () => { img.src = safeUrl('/images/menu-placeholder.svg', api); }, { once: true });
  return img;
}
class ApiError extends Error {
  constructor(status, data) {
    const fields = Object.values(data?.errors || {}).flat();
    super(fields.length ? fields.join(' ') : data?.detail || data?.title || `Yêu cầu thất bại (${status}).`);
    this.status = status;
  }
}
async function request(path, { method = 'GET', body, controller = new AbortController() } = {}) {
  controllers.add(controller);
  const timeout = setTimeout(() => controller.abort(), 15000);
  try {
    const response = await fetch(new URL(path, api), {
      method, signal: controller.signal, cache: 'no-store',
      ...(body ? { headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) } : {})
    });
    let data;
    try { data = await response.json(); }
    catch {
      if (!response.ok && response.status < 500) throw new ApiError(response.status, { title: 'Dữ liệu gửi chưa hợp lệ. Hãy kiểm tra giỏ và thử lại.' });
      throw new Error('Chưa đọc được phản hồi từ server.');
    }
    if (!response.ok) throw new ApiError(response.status, data);
    return data;
  } finally { clearTimeout(timeout); controllers.delete(controller); }
}

function renderMenu() {
  const categoryBox = $('#categories');
  categoryBox.replaceChildren();
  for (const name of ['Tất cả', ...new Set(menu.map(x => x.category))]) {
    const button = element('button', `category${category === name ? ' active' : ''}`, name);
    button.setAttribute('aria-pressed', String(category === name));
    button.addEventListener('click', () => { category = name; renderMenu(); $('#categories .active')?.focus({ preventScroll: true }); });
    categoryBox.append(button);
  }
  const search = $('#search').value.trim().toLocaleLowerCase('vi');
  const visible = menu.filter(x => (category === 'Tất cả' || x.category === category) && x.name.toLocaleLowerCase('vi').includes(search));
  $('#menu-grid').replaceChildren();
  for (const dish of visible) {
    const card = element('article', 'menu-card');
    const image = element('div', 'menu-photo');
    image.append(photo(dish), element('span', 'photo-caption', 'Ảnh minh họa'));
    const info = element('div', 'menu-info');
    const bottom = element('div', 'menu-bottom');
    const add = element('button', 'add-button', '+ Thêm');
    add.dataset.menuId = dish.id;
    add.setAttribute('aria-label', `Thêm ${dish.name}`);
    add.disabled = locked();
    add.addEventListener('click', () => changeQuantity(dish.id, 1));
    bottom.append(element('span', 'price', money(dish.price)), add);
    info.append(element('h3', '', dish.name), bottom);
    card.append(image, info);
    $('#menu-grid').append(card);
  }
  if (!visible.length && $('#menu-loading').hidden)
    $('#menu-grid').append(element('p', 'empty', menu.length ? 'Chưa tìm thấy món phù hợp. Thử tên khác nhé.' : 'Hiện chưa có món đang bán.'));
}
async function loadMenu() {
  menuController?.abort();
  menuController = new AbortController();
  $('#menu-loading').hidden = false;
  $('#menu-error').hidden = true;
  try {
    const data = await request('/menu', { controller: menuController });
    if (!Array.isArray(data)) throw new Error('Phản hồi thực đơn không hợp lệ.');
    menu = data;
    connected(true);
  } catch (error) {
    if (stopped || document.hidden) return;
    connected(false);
    $('#menu-error span').textContent = 'Chưa tải được thực đơn. Kiểm tra kết nối rồi thử lại.';
    $('#menu-error').hidden = false;
  } finally { $('#menu-loading').hidden = true; renderMenu(); renderCart(); }
}
function changeQuantity(id, delta, absolute = false) {
  if (locked()) return;
  const dish = menu.find(x => x.id === id);
  if (!dish) return;
  let line = state.cart.find(x => x.id === id);
  const quantity = absolute ? delta : (line?.quantity || 0) + delta;
  if (!Number.isInteger(quantity) || quantity > 1000) { notify('Số lượng tối đa là 1000 cho mỗi món.', 'error'); return; }
  if (quantity <= 0) state.cart = state.cart.filter(x => x.id !== id);
  else if (line) line.quantity = quantity;
  else state.cart.push({ id, quantity, notes: '' });
  persist(); renderCart();
}
function renderCart() {
  if (!state) return;
  const focus = document.activeElement;
  const focusKey = focus?.dataset.cartKey;
  const box = $('#cart-items');
  box.replaceChildren();
  let count = 0, cents = 0, missing = false;
  for (const line of state.cart) {
    const dish = menu.find(x => x.id === line.id);
    count += line.quantity;
    cents += Math.round((dish?.price || 0) * 100) * line.quantity;
    if (!dish) missing = true;
    const row = element('div', 'cart-line');
    const top = element('div', 'cart-line-top');
    const names = element('div', 'cart-line-name');
    names.append(element('strong', '', dish?.name || `Món #${line.id} (chưa có giá mới)`), element('span', 'muted', dish ? money(dish.price) : 'Cần tải lại thực đơn'));
    const remove = element('button', 'icon-button', '×');
    remove.setAttribute('aria-label', `Xóa ${dish?.name || 'món'}`);
    remove.disabled = locked();
    remove.addEventListener('click', () => { if (!locked()) { state.cart = state.cart.filter(x => x.id !== line.id); persist(); renderCart(); } });
    top.append(photo(dish), names, remove);
    const controls = element('div', 'cart-line-controls');
    const stepper = element('div', 'stepper');
    for (const [action, label, delta] of [['minus', '−', -1], ['plus', '+', 1]]) {
      const button = element('button', '', label);
      button.dataset.cartKey = `${line.id}-${action}`;
      button.setAttribute('aria-label', `${action === 'plus' ? 'Tăng' : 'Giảm'} ${dish?.name || 'món'}`);
      button.disabled = locked() || !dish || (delta > 0 && line.quantity === 1000);
      button.addEventListener('click', () => changeQuantity(line.id, delta));
      if (delta === -1) stepper.append(button);
      else {
        const input = element('input');
        input.type = 'number'; input.min = '1'; input.max = '1000'; input.step = '1'; input.value = line.quantity;
        input.setAttribute('aria-label', `Số lượng ${dish?.name || 'món'}`);
        input.disabled = locked() || !dish;
        input.addEventListener('change', () => { if (input.checkValidity()) changeQuantity(line.id, Number(input.value), true); else { input.reportValidity(); input.value = line.quantity; } });
        stepper.append(input, button);
      }
    }
    controls.append(stepper, element('span', 'line-total', dish ? money(Math.round(dish.price * 100) * line.quantity / 100) : '—'));
    const note = element('input', 'item-note');
    note.type = 'text'; note.maxLength = 1000; note.placeholder = 'Ghi chú riêng cho món…'; note.value = line.notes;
    note.setAttribute('aria-label', `Ghi chú ${dish?.name || 'món'}`); note.disabled = locked();
    note.addEventListener('input', () => { line.notes = note.value; persist(); });
    row.append(top, controls, note);
    box.append(row);
  }
  if (!state.cart.length) {
    const empty = element('div', 'cart-empty');
    empty.append(element('span', '', '＋'), element('p', '', 'Giỏ đang chờ món ngon.'), element('p', 'small', 'Chọn “+ Thêm” để bắt đầu nhé.'));
    box.append(empty);
  }
  $('#cart-count').textContent = `${count} món`;
  $('#cart-total').textContent = missing ? 'Chưa đủ giá' : money(cents / 100);
  $('#mobile-cart-count').textContent = `Giỏ món · ${count} món`;
  $('#mobile-cart-total').textContent = missing ? 'Chưa đủ giá' : money(cents / 100);
  $('#order-notes').value = state.notes;
  $('#order-notes').disabled = locked();
  $('#submit-order').disabled = locked() || !count || missing || !storageHealthy;
  $('#submit-order').textContent = sending ? 'Đang gửi đơn…' : state.pending ? 'Cần kiểm tra đơn trước' : 'Gửi đơn';
  $('#table-select').disabled = locked();
  $('#new-session').disabled = locked();
  $('#uncertain').hidden = !state.pending || sending;
  $('#resolve-found').disabled = !checkedPending || !orders.length || sending;
  $('#resolve-missing').disabled = !checkedPending || sending;
  for (const button of document.querySelectorAll('[data-menu-id]')) button.disabled = locked();
  if (focusKey) document.querySelector(`[data-cart-key="${focusKey}"]`)?.focus({ preventScroll: true });
}
function orderCard(order) {
  const card = element('article', 'order-card');
  card.dataset.orderId = order.id;
  const heading = element('div', 'order-heading');
  const info = element('div');
  info.append(element('h3', '', `#${order.code.slice(0, 8).toUpperCase()} · Bàn ${String(order.tableNumber).padStart(2, '0')}`));
  info.append(element('p', 'order-meta', new Date(order.createdAt).toLocaleString('vi-VN', { hour: '2-digit', minute: '2-digit', day: '2-digit', month: '2-digit' })));
  heading.append(info, element('span', `status ${order.status}`, statusNames[order.status] || order.status));
  card.append(heading, element('p', 'order-summary', order.items.map(x => `${x.quantity} × ${x.name}`).join(' · ')));
  if (order.status !== 'Cancelled') {
    const progress = element('div', 'progress');
    const current = ['Pending', 'Preparing', 'Ready'].indexOf(order.status);
    ['Đã gửi', 'Đang chuẩn bị', 'Sẵn sàng'].forEach((label, index) => {
      if (index) progress.append(element('i'));
      progress.append(element('span', index <= current ? `done${index === current && current === 1 ? ' current' : ''}` : '', label));
    });
    progress.setAttribute('aria-label', statusNames[order.status] || order.status);
    card.append(progress);
  }
  const footer = element('div', 'order-footer');
  footer.append(element('span', 'small muted', 'Tổng tiền từ server'), element('strong', '', money(order.total)));
  const details = element('details');
  details.append(element('summary', '', 'Xem chi tiết đơn'));
  for (const item of order.items) {
    const row = element('div', 'order-detail-row');
    row.append(element('span', '', `${item.quantity} × ${item.name} · ${money(item.unitPrice)}`), element('span', '', money(item.subtotal)));
    details.append(row);
    if (item.notes) details.append(element('p', 'order-note', `${item.name}: ${item.notes}`));
  }
  if (order.notes) details.append(element('p', 'order-note', `Ghi chú cho bếp: ${order.notes}`));
  details.append(element('p', 'order-full-code', `Mã đơn đầy đủ: ${order.code}`));
  card.append(footer, details);
  return card;
}
function renderOrders() {
  $('#orders-count').textContent = orders.length;
  const list = $('#orders-list');
  list.replaceChildren(...orders.map(orderCard));
  if (!orders.length) list.append(element('p', 'empty', ordersLoaded ? 'Chưa có đơn trong lượt khách hiện tại.' : 'Đang tải đơn của bàn…'));
  $('#recent-order').replaceChildren(orders.length ? orderCard(orders[0]) : element('p', 'empty', 'Chưa có đơn trong lượt này. Mời bạn chọn món!'));
  renderCart();
}
async function refreshOrders(manual = false) {
  if (!state || stopped) return;
  if (ordersPromise) {
    const requestedSession = ordersSession;
    await ordersPromise;
    if (state.sessionId !== requestedSession) return refreshOrders(manual);
    if (manual && lastOrderRefreshSucceeded && state.pending && !sending) { checkedPending = true; renderCart(); }
    return;
  }
  const session = state.sessionId;
  ordersSession = session;
  lastOrderRefreshSucceeded = false;
  ordersController = new AbortController();
  $('#refresh-orders').disabled = true;
  ordersPromise = (async () => {
    try {
      const query = new URLSearchParams({ tableNumber: table, tableSessionId: session, customerCode: state.customerCode, take: 100 });
      const data = await request(`/orders?${query}`, { controller: ordersController });
      if (state.sessionId !== session || stopped) return;
      if (!Array.isArray(data)) throw new Error('Danh sách đơn không hợp lệ.');
      orders = data.filter(x => x.tableNumber === table && x.tableSessionId === session && x.customerCode === state.customerCode);
      ordersLoaded = true;
      lastOrderRefreshSucceeded = true;
      $('#orders-error').hidden = true;
      $('#sync-time').textContent = `Đồng bộ lúc ${new Date().toLocaleTimeString('vi-VN')} · tự tải lại mỗi ${config.pollSeconds} giây`;
      if (manual && state.pending && !sending) checkedPending = true;
      connected(true); renderOrders();
    } catch (error) {
      if (state.sessionId !== session || stopped || document.hidden) return;
      connected(false);
      $('#orders-error').textContent = 'Chưa tải được đơn mới nhất. Dữ liệu đang hiển thị có thể đã cũ; hãy thử tải lại.';
      $('#orders-error').hidden = false;
      checkedPending = false; renderCart();
    } finally { $('#refresh-orders').disabled = false; }
  })();
  try { await ordersPromise; } finally { ordersPromise = null; }
}
function setView(view) {
  for (const name of ['menu', 'orders']) {
    $(`#${name}-panel`).hidden = view !== name;
    $(`#${name}-tab`).classList.toggle('active', view === name);
    $(`#${name}-tab`).setAttribute('aria-selected', String(view === name));
    $(`#${name}-tab`).tabIndex = view === name ? 0 : -1;
  }
  if (view === 'orders') refreshOrders();
}
function setCartOpen(open) {
  const restoreFocus = !open && $('#cart').contains(document.activeElement) && matchMedia('(max-width: 850px)').matches;
  $('#cart').classList.toggle('is-open', open);
  $('#cart-backdrop').hidden = !open;
  $('#mobile-cart').setAttribute('aria-expanded', String(open));
  document.body.classList.toggle('modal-open', open);
  $('.main-column').inert = open;
  $('.site-header').inert = open;
  if (open) { $('#cart').setAttribute('role', 'dialog'); $('#cart').setAttribute('aria-modal', 'true'); }
  else { $('#cart').removeAttribute('role'); $('#cart').removeAttribute('aria-modal'); }
  if (open) $('#close-cart').focus();
  else if (restoreFocus) $('#mobile-cart').focus();
}
function ask(title, message, accept, callback) {
  const dialog = $('#confirm-dialog');
  $('#confirm-title').textContent = title;
  $('#confirm-message').textContent = message;
  $('#confirm-accept').textContent = accept;
  dialog.returnValue = '';
  dialog.addEventListener('close', () => { if (dialog.returnValue === 'accept') callback(); }, { once: true });
  dialog.showModal();
}
async function submitOrder() {
  if (locked() || !state.cart.length || !storageHealthy) return;
  sending = true; checkedPending = false;
  state.pending = { startedAt: new Date().toISOString() };
  if (!persist()) { state.pending = null; sending = false; renderCart(); return; }
  renderCart();
  const body = {
    tableNumber: table, tableSessionId: state.sessionId, customerCode: state.customerCode, notes: state.notes,
    items: state.cart.map(x => ({ menuItemId: x.id, quantity: x.quantity, notes: x.notes }))
  };
  try {
    const result = await request('/orders', { method: 'POST', body });
    if (!uuid(result.id) || typeof result.total !== 'number' || !result.code) throw new Error('Chưa đọc được xác nhận đơn.');
    state.cart = []; state.notes = ''; state.pending = null;
    persist();
    setCartOpen(false);
    notify(`Đã gửi đơn #${result.code.slice(0, 8).toUpperCase()}. Tổng tiền chính thức: ${money(result.total)}.${result.warning ? ` ${result.warning}` : ' Bạn có thể gọi thêm món trong lúc chờ.'}`, result.warning ? 'warning' : 'success');
    const previousRead = ordersPromise;
    ordersController?.abort();
    if (previousRead) await previousRead;
    await refreshOrders();
  } catch (error) {
    if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
      state.pending = null; persist();
      notify(error.message, 'error');
    } else {
      // Giữ marker qua reload: timeout/mất phản hồi không chứng minh transaction đã thất bại.
      checkedPending = false;
      persist(); connected(false); setCartOpen(false);
      notify('Kết nối bị gián đoạn khi gửi đơn. Chưa rõ kết quả; hãy kiểm tra đơn của bàn trước khi gửi lại.', 'warning');
    }
  } finally { sending = false; renderCart(); }
}
function schedulePoll() {
  clearTimeout(pollTimer);
  if (stopped || document.hidden) return;
  pollTimer = setTimeout(async () => { await refreshOrders(); schedulePoll(); }, config.pollSeconds * 1000);
}
function renderCredits() {
  const box = $('#credits-list'); box.replaceChildren();
  for (const credit of credits) {
    const item = element('article');
    item.append(element('h3', '', credit.dish || credit.title), element('p', '', `${credit.author} · ${credit.license}`));
    const links = element('div', 'credits-links');
    for (const [label, value] of [['Ảnh gốc và tác giả', credit.sourceUrl], ['Giấy phép', credit.licenseUrl]]) {
      const href = safeUrl(value, location.href);
      if (!href) continue;
      const link = element('a', '', label); link.href = href; link.target = '_blank'; link.rel = 'noopener noreferrer'; links.append(link);
    }
    item.append(links); box.append(item);
  }
  if (!credits.length) box.append(element('p', '', 'Hình đĩa thức ăn mặc định do Bếp Nhà tự tạo.'));
}
async function boot() {
  try {
    const response = await fetch('/config', { cache: 'no-store' });
    if (!response.ok) throw new Error('Chưa đọc được cấu hình bàn.');
    config = await response.json();
    api = new URL(config.orderApiUrl); api.pathname = '/';
    if (!['http:', 'https:'].includes(api.protocol)) throw new Error('URL API không hợp lệ.');
    config.pollSeconds = Math.max(5, Number(config.pollSeconds) || 10);
    const parameter = new URLSearchParams(location.search).get('table');
    table = parameter === null ? config.defaultTable : Number(parameter);
    if (!Number.isInteger(table) || table < 1 || table > config.tableCount)
      throw new Error(`Số bàn không hợp lệ. Mở đường dẫn ?table=1 đến ?table=${config.tableCount}.`);
    storageKey = `bepnha:v1:table:${table}`;
    state = readState(); persist();
    const select = $('#table-select');
    for (let number = 1; number <= config.tableCount; number++) {
      const option = element('option', '', String(number).padStart(2, '0')); option.value = number; select.append(option);
    }
    select.value = table;
    $('#cart-table').textContent = `Bàn ${String(table).padStart(2, '0')}`;
    $('#orders-table').textContent = String(table).padStart(2, '0');
    document.title = `Bàn ${String(table).padStart(2, '0')} · Bếp Nhà`;
    $('.brand').href = `/?table=${table}`;
    $('#sync-time').textContent = `Cập nhật mỗi ${config.pollSeconds} giây khi trang đang mở.`;
    renderCart(); renderOrders();
    try { const images = await fetch('/images/menu/credits.json'); if (images.ok) credits = await images.json(); } catch { /* ảnh mặc định vẫn dùng được */ }
    renderCredits();
    await Promise.all([loadMenu(), refreshOrders()]);
    schedulePoll();
  } catch (error) {
    notify(error.message || 'Chưa khởi động được màn hình bàn.', 'error'); connected(false);
    $('#menu-loading').hidden = true; $('#submit-order').disabled = true;
  }
}

$('#search').addEventListener('input', renderMenu);
$('#retry-menu').addEventListener('click', loadMenu);
$('#order-notes').addEventListener('input', event => { if (!locked()) { state.notes = event.target.value; persist(); } });
$('#submit-order').addEventListener('click', submitOrder);
$('#refresh-orders').addEventListener('click', () => refreshOrders(true));
document.querySelectorAll('[data-view]').forEach(button => button.addEventListener('click', () => setView(button.dataset.view)));
$('.tabs').addEventListener('keydown', event => {
  if (!['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(event.key)) return;
  event.preventDefault();
  const view = event.key === 'Home' ? 'menu' : event.key === 'End' ? 'orders' : document.activeElement.id === 'menu-tab' ? 'orders' : 'menu';
  setView(view); $(`#${view}-tab`).focus();
});
$('#table-select').addEventListener('change', event => { location.href = `/?table=${event.target.value}`; });
$('#mobile-cart').addEventListener('click', () => setCartOpen(true));
$('#close-cart').addEventListener('click', () => { setCartOpen(false); $('#mobile-cart').focus(); });
$('#cart-backdrop').addEventListener('click', () => setCartOpen(false));
document.addEventListener('keydown', event => {
  if (event.key === 'Escape') setCartOpen(false);
  if (event.key === 'Tab' && $('#cart').classList.contains('is-open')) {
    const focusable = [...$('#cart').querySelectorAll('button:not(:disabled), input:not(:disabled), textarea:not(:disabled)')].filter(x => x.offsetParent !== null);
    const first = focusable[0], last = focusable.at(-1);
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last?.focus(); }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first?.focus(); }
  }
});
matchMedia('(min-width: 851px)').addEventListener('change', () => setCartOpen(false));
$('#confirm-cancel').addEventListener('click', () => $('#confirm-dialog').close('cancel'));
$('#confirm-accept').addEventListener('click', () => $('#confirm-dialog').close('accept'));
$('#new-session').addEventListener('click', () => {
  if (locked()) return;
  ask('Bắt đầu lượt khách mới?', 'Giỏ hiện tại sẽ được xóa. Đơn cũ vẫn được lưu trên server nhưng không xuất hiện trong lượt mới.', 'Bắt đầu lượt mới', () => {
    if (locked()) return;
    ordersController?.abort(); state = freshState(); orders = []; ordersLoaded = false; checkedPending = false;
    persist(); renderCart(); renderOrders(); refreshOrders();
    notify('Đã bắt đầu lượt khách mới cho bàn này.');
  });
});
$('#check-uncertain').addEventListener('click', async () => { setView('orders'); await refreshOrders(true); });
$('#resolve-found').addEventListener('click', () => ask('Đã thấy đúng đơn này?', 'Chỉ xác nhận sau khi bạn đã đối chiếu món, giờ đặt và tổng tiền trong đơn của bàn. Giỏ đang chờ sẽ được xóa, không tạo đơn mới.', 'Bỏ giỏ đã gửi', () => {
  state.pending = null; state.cart = []; state.notes = ''; checkedPending = false; persist(); renderCart(); notify('Đã bỏ giỏ đang chờ. Bạn có thể gọi thêm món mới.');
}));
$('#resolve-missing').addEventListener('click', () => ask('Mở lại nút gửi?', 'Nếu yêu cầu cũ vẫn đang xử lý, gửi lại có thể tạo đơn trùng. Chỉ tiếp tục sau khi đã kiểm tra đơn và xác minh kết quả. Thao tác này chưa gửi lại đơn.', 'Cho phép gửi lại', () => {
  state.pending = null; checkedPending = false; persist(); renderCart(); notify('Đã mở lại giỏ. Hãy kiểm tra kỹ trước khi bấm Gửi đơn.', 'warning');
}));
$('#show-credits').addEventListener('click', () => $('#credits-dialog').showModal());
$('#close-credits').addEventListener('click', () => $('#credits-dialog').close());
window.addEventListener('storage', event => {
  if (event.key !== storageKey || sending) return;
  try {
    const previous = state.sessionId; state = readState();
    if (previous !== state.sessionId) { ordersController?.abort(); orders = []; ordersLoaded = false; renderOrders(); refreshOrders(); }
    checkedPending = false; renderCart();
  } catch { notify('Lượt bàn vừa thay đổi ở tab khác. Hãy tải lại trang để đồng bộ.', 'warning'); }
});
document.addEventListener('visibilitychange', async () => {
  clearTimeout(pollTimer);
  if (document.hidden) ordersController?.abort();
  else if (state && !stopped) { await refreshOrders(); schedulePoll(); }
});
window.addEventListener('pagehide', () => { stopped = true; clearTimeout(pollTimer); for (const controller of controllers) controller.abort(); });
window.addEventListener('pageshow', event => { if (event.persisted && state) { stopped = false; sending = false; renderCart(); refreshOrders(); schedulePoll(); } });
boot();
