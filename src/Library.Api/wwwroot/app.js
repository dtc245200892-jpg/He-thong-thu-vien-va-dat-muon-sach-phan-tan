const state = { books: [], users: [] };

async function api(path, options = {}) {
  const response = await fetch(path, {
    headers: { "Content-Type": "application/json", ...(options.headers || {}) },
    ...options,
  });
  if (!response.ok) {
    let detail = "Yêu cầu không thành công";
    try { detail = (await response.json()).detail || detail; } catch {}
    throw new Error(detail);
  }
  return response.status === 204 ? null : response.json();
}

function toast(message) {
  const element = document.getElementById("toast");
  element.textContent = message;
  element.classList.add("show");
  setTimeout(() => element.classList.remove("show"), 3000);
}

function escapeHtml(value) {
  return String(value).replace(/[&<>"']/g, character => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#039;"
  })[character]);
}

async function loadBaseData() {
  try {
    await api("/health");
    document.getElementById("service-status").textContent = "API đang hoạt động";
    document.querySelector(".status-dot").classList.add("online");
  } catch {
    document.getElementById("service-status").textContent = "API không phản hồi";
  }
  await Promise.all([loadBooks(), loadUsers()]);
}

const reservationConnection = new signalR.HubConnectionBuilder()
  .withUrl("/hubs/reservations")
  .withAutomaticReconnect()
  .build();
const watchedReservations = new Set();

async function watchReservation(reservationId) {
  if (watchedReservations.has(reservationId)) return;
  if (reservationConnection.state !== signalR.HubConnectionState.Connected) return;
  await reservationConnection.invoke("WatchReservation", String(reservationId));
  watchedReservations.add(reservationId);
}

reservationConnection.on("ReservationStatusChanged", message => {
  toast(`Phiếu #${message.reservation_id}: ${message.status}`);
  loadBooks();
  loadReservations();
});

reservationConnection.onreconnected(async () => {
  watchedReservations.clear();
  await loadReservations();
});

reservationConnection.start().then(loadReservations).catch(error => {
  console.error("Không thể kết nối SignalR:", error);
});

async function loadUsers() {
  state.users = await api("/users");
  const options = state.users.map(user =>
    `<option value="${user.id}">${escapeHtml(user.name)} (#${user.id})</option>`
  ).join("");
  document.getElementById("reservation-user").innerHTML =
    `<option value="">Tất cả người dùng</option>${options}`;
  document.getElementById("dialog-user").innerHTML = options;
  if (state.users.length) {
    document.getElementById("reservation-user").value = state.users[0].id;
  }
  await loadReservations();
}

async function loadBooks() {
  const query = document.getElementById("book-search").value.trim();
  state.books = await api(`/books?q=${encodeURIComponent(query)}&limit=100`);
  const grid = document.getElementById("book-grid");
  grid.innerHTML = state.books.map(book => `
    <article class="book-card">
      <h3>${escapeHtml(book.title)}</h3>
      <p>${escapeHtml(book.author)}</p>
      <p>ISBN: ${escapeHtml(book.isbn)}</p>
      <span class="availability ${book.available_copies ? "" : "empty"}">
        ${book.available_copies} / ${book.total_copies} bản khả dụng
      </span>
    </article>
  `).join("");
  const available = state.books.reduce((sum, book) => sum + book.available_copies, 0);
  document.getElementById("book-stats").innerHTML = `
    <div class="stat"><span>Tổng đầu sách</span><strong>${state.books.length}</strong></div>
    <div class="stat"><span>Tổng số bản</span><strong>${state.books.reduce((sum, book) => sum + book.total_copies, 0)}</strong></div>
    <div class="stat"><span>Đang cho mượn</span><strong>${state.books.reduce((sum, book) => sum + (book.total_copies - book.available_copies), 0)}</strong></div>
  `;
  document.getElementById("dialog-book").innerHTML = state.books.map(book =>
    `<option value="${book.id}" ${book.available_copies ? "" : "disabled"}>${escapeHtml(book.title)} (#${book.id})</option>`
  ).join("");
}

async function loadReservations() {
  const userId = document.getElementById("reservation-user").value;
  const table = document.getElementById("reservation-table");
  if (!userId) {
    table.innerHTML = `<tr><td colspan="5">Chọn một người dùng để xem phiếu mượn.</td></tr>`;
    return;
  }
  const reservations = await api(`/users/${userId}/reservations`);
  reservations.forEach(reservation => watchReservation(reservation.id));
  table.innerHTML = reservations.map(reservation => {
    const book = state.books.find(item => item.id === reservation.book_id);
    let actions = "";
    if (reservation.status === "Reserved") {
      actions = `<button class="action" data-action="borrow" data-id="${reservation.id}">Xác nhận mượn</button>`;
    } else if (reservation.status === "Borrowed") {
      actions = `<button class="action" data-action="return" data-id="${reservation.id}">Xác nhận trả</button>`;
    }
    return `<tr>
      <td>#${reservation.id}</td>
      <td>${escapeHtml(book?.title || `Sách #${reservation.book_id}`)}</td>
      <td><span class="status ${reservation.status}">${reservation.status}</span></td>
      <td>${new Date(reservation.created_at).toLocaleString("vi-VN")}</td>
      <td>${actions}</td>
    </tr>`;
  }).join("") || `<tr><td colspan="5">Chưa có phiếu mượn.</td></tr>`;
}

document.querySelectorAll(".nav-item").forEach(button => button.addEventListener("click", () => {
  document.querySelectorAll(".nav-item").forEach(item => item.classList.remove("active"));
  document.querySelectorAll(".view").forEach(view => view.classList.remove("active"));
  button.classList.add("active");
  document.getElementById(`${button.dataset.view}-view`).classList.add("active");
  document.getElementById("page-title").textContent = button.textContent;
}));

document.getElementById("book-search").addEventListener("input", () => {
  clearTimeout(window.searchTimer);
  window.searchTimer = setTimeout(loadBooks, 250);
});
document.getElementById("reservation-user").addEventListener("change", loadReservations);

const dialog = document.getElementById("reservation-dialog");
document.getElementById("open-reservation").addEventListener("click", () => dialog.showModal());
document.getElementById("close-dialog").addEventListener("click", () => dialog.close());

document.getElementById("reservation-form").addEventListener("submit", async event => {
  event.preventDefault();
  const form = new FormData(event.currentTarget);
  try {
    const reservation = await api("/reservations", {
      method: "POST",
      body: JSON.stringify({ user_id: Number(form.get("user_id")), book_id: Number(form.get("book_id")) }),
    });
    dialog.close();
    toast(`Đã tạo phiếu mượn #${reservation.id}`);
    await loadReservations();
  } catch (error) { toast(error.message); }
});

document.getElementById("reservation-table").addEventListener("click", async event => {
  const button = event.target.closest("[data-action]");
  if (!button) return;
  try {
    const status = button.dataset.action === "borrow" ? "Borrowed" : "Returned";
    await api(`/reservations/${button.dataset.id}`, {
      method: "PATCH",
      body: JSON.stringify({ status }),
    });
    toast(button.dataset.action === "borrow" ? "Đã xác nhận cho mượn" : "Đã xác nhận trả sách");
    await Promise.all([loadBooks(), loadReservations()]);
  } catch (error) { toast(error.message); }
});

document.getElementById("book-form").addEventListener("submit", async event => {
  event.preventDefault();
  const form = new FormData(event.currentTarget);
  try {
    await api("/books", {
      method: "POST",
      body: JSON.stringify({
        title: form.get("title"), author: form.get("author"), isbn: form.get("isbn"),
        total_copies: Number(form.get("total_copies")),
      }),
    });
    event.currentTarget.reset();
    toast("Đã thêm sách");
    await loadBooks();
  } catch (error) { toast(error.message); }
});

document.getElementById("user-form").addEventListener("submit", async event => {
  event.preventDefault();
  const form = new FormData(event.currentTarget);
  try {
    await api("/users", {
      method: "POST",
      body: JSON.stringify({ name: form.get("name"), email: form.get("email") }),
    });
    event.currentTarget.reset();
    toast("Đã tạo người dùng");
    await loadUsers();
  } catch (error) { toast(error.message); }
});

loadBaseData();
