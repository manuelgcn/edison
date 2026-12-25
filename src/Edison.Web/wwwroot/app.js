// Página del cliente web de pagos (decisiones §7.5). Solo habla con su backend, que la sirve desde wwwroot:
// por eso las rutas son relativas y no hace falta CORS.

// El JWT vive en la pestaña y viaja en cada pedido: el servidor no guarda sesión (stateless). El logout es
// borrarlo de acá.
const CLAVE_TOKEN = "edison.token";
const CLAVE_USUARIO = "edison.usuario";

// fetch a /api/* con el token, si hay. Un error del backend llega como { "error": "…" } (§7.5) y se lanza con
// ese texto. Un 401 con token quiere decir que venció o no es válido: se cierra la sesión, pero solo si sigue
// siendo la actual; la respuesta tardía de una sesión anterior no cierra la de otro usuario.
async function api(ruta, opciones = {}) {
  const headers = {};
  const token = sessionStorage.getItem(CLAVE_TOKEN);
  if (token) headers.Authorization = `Bearer ${token}`;
  let body;
  if (opciones.body !== undefined) {
    headers["Content-Type"] = "application/json";
    body = JSON.stringify(opciones.body);
  }
  const respuesta = await fetch(ruta, { method: opciones.method ?? "GET", headers, body });
  const cuerpo = await respuesta.json().catch(() => null);
  if (respuesta.status === 401 && token && sessionStorage.getItem(CLAVE_TOKEN) === token) cerrarSesion();
  if (!respuesta.ok) throw new Error(cuerpo?.error ?? `Error ${respuesta.status}`);
  return cuerpo;
}

// Al mismo host y puerto que la página, con wss si se abrió por https. Nada de localhost fijo: en Docker el
// navegador llega por otro nombre.
function urlWebSocket(ruta) {
  const esquema = location.protocol === "https:" ? "wss" : "ws";
  return `${esquema}://${location.host}${ruta}`;
}

function mostrarMensaje(texto) {
  document.getElementById("mensaje").textContent = texto;
}

// CWP2 (OPRED-130): el catálogo entero. Es el estado inicial sobre el que CWP3 aplica los cambios en vivo,
// así que se pide recién con el socket abierto (conectarCatalogo) y cada fila guarda el id y el nombre.
// Los precios están en dólares, como en el cliente de consola y los comprobantes: "US$ 65.000,00".
const formatoPrecio = new Intl.NumberFormat("es-UY", { style: "currency", currency: "USD" });

// Solo lo pide; lo pinta conectarCatalogo. Si falla, lanza: conectarCatalogo muestra el error y reintenta.
async function pedirCatalogo() {
  return (await api("/api/catalogo")) ?? [];
}

// Una fila por modelo. data-id y data-modelo quedan para que CWP3 actualice sin rehacer la tabla.
function filaCatalogo(modelo) {
  const fila = document.createElement("tr");
  fila.dataset.id = modelo.id;
  fila.dataset.modelo = modelo.nombre;
  for (const valor of [modelo.nombre, formatoPrecio.format(modelo.precio / 100), modelo.disponibles])
    fila.append(celda(valor));
  return fila;
}

function celda(valor) {
  const td = document.createElement("td");
  td.textContent = valor;
  return td;
}

// CWP3 (OPRED-131): precio y disponibles en vivo por /ws/catalogo, sin recargar. El backend no guarda el
// catálogo, solo reenvía los eventos modelo.* de RabbitMQ: lo que cambie con el socket cerrado no llega. Por
// eso el catálogo se pide con el socket ya abierto, y otra vez en cada reconexión. Los cambios que llegan
// mientras tanto esperan a la respuesta y se aplican en orden después: así el GET, que puede ser más viejo,
// no pisa un cambio nuevo, y el último que se aplica de cada modelo es su estado final.
const ESPERA_RECONEXION_MS = 3000;

function conectarCatalogo() {
  const socket = new WebSocket(urlWebSocket("/ws/catalogo"));
  let pendientes = [];
  let aviso = "Sin conexión en vivo; reintentando…";
  socket.addEventListener("open", async () => {
    let modelos;
    try {
      modelos = await pedirCatalogo();
    } catch (error) {
      // Servidor principal caído o arrancando. Sin el catálogo entero no se aplican cambios sueltos: quedaría
      // una tabla a medias que dice estar al día. Se cierra y el close de abajo reintenta.
      aviso = `No se pudo cargar el catálogo (${error.message}); reintentando…`;
      socket.close();
      return;
    }
    // Si este socket se cerró mientras el GET estaba en camino, ya hay otra conexión con su propio GET, y esta
    // respuesta puede ser más vieja que la suya: no se pinta ni se aplican sus cambios. Abierto hay uno solo.
    if (socket.readyState !== WebSocket.OPEN) return;
    document.getElementById("filas-catalogo").replaceChildren(...modelos.map(filaCatalogo));
    estadoCatalogo("Actualizado en vivo.");
    pendientes.forEach(aplicarCambio);
    pendientes = null;
  });
  socket.addEventListener("message", (evento) => {
    const cambio = JSON.parse(evento.data);
    if (pendientes) pendientes.push(cambio);
    else aplicarCambio(cambio);
  });
  // Se cayó la web o la red, la web se apagó o no se pudo cargar el catálogo: se reintenta, y al volver se pide
  // el catálogo entero.
  socket.addEventListener("close", () => {
    estadoCatalogo(aviso);
    setTimeout(conectarCatalogo, ESPERA_RECONEXION_MS);
  });
}

// Un cambio es { tipo, id, nombre, precio, disponibles } (ContratosWeb.cs). modelo.eliminado saca la fila;
// modelo.modificado la reemplaza o, si es un alta, la agrega en orden por nombre, como la devuelve el servidor.
// El nombre es la PK y no distingue mayúsculas (decisiones §6.1).
function aplicarCambio(cambio) {
  const filas = document.getElementById("filas-catalogo");
  const clave = cambio.id.toLowerCase();
  const actual = [...filas.rows].find((fila) => fila.dataset.id.toLowerCase() === clave);
  if (cambio.tipo === "modelo.eliminado") {
    actual?.remove();
    return;
  }
  const nueva = filaCatalogo(cambio);
  if (actual) {
    actual.replaceWith(nueva);
    return;
  }
  const siguiente = [...filas.rows].find((fila) => fila.dataset.modelo.localeCompare(cambio.nombre) > 0);
  filas.insertBefore(nueva, siguiente ?? null);
}

function estadoCatalogo(texto) {
  document.getElementById("estado-catalogo").textContent = texto;
}

conectarCatalogo();

// CWP1 (OPRED-129): login contra /api/login. El token y el nombre quedan en sessionStorage, así que se van al
// cerrar la pestaña; "Salir" los borra. Es todo el logout: el servidor no guarda sesión (decisiones §7.5).
document.getElementById("form-login").addEventListener("submit", async (evento) => {
  evento.preventDefault();
  const form = evento.target;
  // Un login a la vez: con dos en camino (doble click, Enter), el segundo podía volver a abrir la sesión después
  // de "Salir". El botón deshabilitado es la marca de que hay uno en curso.
  const boton = form.querySelector('button[type="submit"]');
  if (boton.disabled) return;
  boton.disabled = true;
  const usuario = form.usuario.value.trim();
  try {
    const { token } = await api("/api/login", {
      method: "POST", body: { usuario, password: form.password.value },
    });
    sessionStorage.setItem(CLAVE_TOKEN, token);
    sessionStorage.setItem(CLAVE_USUARIO, usuario);
    form.reset();
    mostrarMensaje("");
    mostrarSesion();
  } catch (error) {
    mostrarMensaje(`No se pudo iniciar sesión: ${error.message}`);
  } finally {
    boton.disabled = false;
  }
});

document.getElementById("salir").addEventListener("click", () => {
  cerrarSesion();
  mostrarMensaje("Sesión cerrada.");
});

function cerrarSesion() {
  sessionStorage.removeItem(CLAVE_TOKEN);
  sessionStorage.removeItem(CLAVE_USUARIO);
  mostrarSesion();
}

// Con token: el nombre, "Salir" y lo del usuario (CWP4); sin token: el formulario.
function mostrarSesion() {
  const conSesion = sessionStorage.getItem(CLAVE_TOKEN) !== null;
  document.getElementById("form-login").hidden = conSesion;
  document.getElementById("sesion-activa").hidden = !conSesion;
  document.getElementById("usuario-activo").textContent = sessionStorage.getItem(CLAVE_USUARIO) ?? "";
  document.getElementById("reservas").hidden = !conSesion;
  document.getElementById("pagos").hidden = !conSesion;
  if (conSesion) {
    cargarCuenta();
  } else {
    document.getElementById("filas-reservas").replaceChildren();
    document.getElementById("filas-pagos").replaceChildren();
  }
}

// CWP4 (OPRED-135): las reservas confirmadas del usuario y el estado de sus pagos. Quién es lo dice el token:
// la página no manda el usuario.
// Si mientras un pedido estaba en camino salió y entró otro usuario, su respuesta es de la sesión anterior: no se
// muestra en la nueva. Sin sesión (logout, o el 401 de ese mismo pedido) sí, porque no es de nadie más.
function deOtraSesion(token) {
  return ![token, null].includes(sessionStorage.getItem(CLAVE_TOKEN));
}

async function cargarCuenta() {
  const token = sessionStorage.getItem(CLAVE_TOKEN);
  try {
    const [reservas, pagos] = await Promise.all([api("/api/reservas"), api("/api/pagos")]);
    if (sessionStorage.getItem(CLAVE_TOKEN) !== token) return;
    document.getElementById("filas-reservas").replaceChildren(...reservas.map(filaReserva));
    document.getElementById("filas-pagos").replaceChildren(...pagos.map(filaPago));
  } catch (error) {
    if (!deOtraSesion(token)) mostrarMensaje(`No se pudieron cargar tus reservas y pagos: ${error.message}`);
  }
}

// Una reserva sin pago se puede pagar; con pago (pendiente o acreditado) ya no (decisiones §7.2).
function filaReserva(reserva) {
  const fila = document.createElement("tr");
  for (const valor of [reserva.reservaId, reserva.modelo, formatoPrecio.format(reserva.precio / 100)])
    fila.append(celda(valor));
  const accion = document.createElement("td");
  if (reserva.tienePago) {
    accion.textContent = "Con pago";
  } else {
    const boton = document.createElement("button");
    boton.type = "button";
    boton.textContent = "Pagar";
    boton.addEventListener("click", () => pagar(reserva.reservaId, boton));
    accion.append(boton);
  }
  fila.append(accion);
  return fila;
}

// Registra y procesa en un solo pedido, con resultado al azar (§7.2): tarda lo que SEGUNDOS_PROCESAMIENTO_PAGO.
async function pagar(reservaId, boton) {
  const token = sessionStorage.getItem(CLAVE_TOKEN);
  boton.disabled = true;
  mostrarMensaje(`Procesando el pago de la reserva ${reservaId}…`);
  // Vacío no viaja: JSON.stringify saca los undefined.
  const webhookUrl = document.getElementById("webhook").value.trim() || undefined;
  try {
    const pago = await api("/api/pagos", { method: "POST", body: { reservaId, webhookUrl } });
    if (deOtraSesion(token)) return;
    mostrarMensaje(`Pago ${pago.id} de la reserva ${reservaId}: ${pago.estado.toLowerCase()}.`);
  } catch (error) {
    if (deOtraSesion(token)) return;
    mostrarMensaje(`No se pudo pagar la reserva ${reservaId}: ${error.message}`);
  }
  // Solo si sigue la misma sesión: sin sesión (salió, o un 401) no hay nada que recargar.
  if (sessionStorage.getItem(CLAVE_TOKEN) === token) await cargarCuenta();
  // Deshabilitado solo mientras el pago estaba en camino (un pago por click). Si la recarga rehízo la tabla, este
  // botón ya no está; si falló (pagos caído), vuelve a servir para reintentar sin recargar la página.
  boton.disabled = false;
}

function filaPago(pago) {
  const fila = document.createElement("tr");
  // Sin monto mientras el servidor no terminó de asociarlo (SGP1).
  const monto = pago.monto === null ? "—" : formatoPrecio.format(pago.monto / 100);
  for (const valor of [pago.id, pago.reservaId, monto, pago.estado]) fila.append(celda(valor));
  return fila;
}

mostrarSesion();
