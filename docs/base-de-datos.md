# Base de datos y requerimiento 5 (OPRED-101)

Sección del PDF sobre la persistencia del Ob2 y la cancelación de reservas con comprobante. Las
decisiones de partida están en [`decisiones.md` §6.1 y §6.4](decisiones.md#61-motor-y-acceso-a-datos);
donde el código terminó distinto, manda lo que se describe acá.

El documento nació en el Ob2. El esquema, las fórmulas y las reglas de abajo están al día con el Ob3
([`db/init.sql`](../db/init.sql)); lo nuevo se explica en [Lo que agregó el Ob3](#lo-que-agregó-el-ob3).

## Motor y acceso a datos

- **MySQL 8.4** en su propio contenedor (`mysql:8.4`), con los datos en el volumen con nombre
  `edison-db-ob3`. El esquema y los datos de prueba los carga [`db/init.sql`](../db/init.sql) la primera
  vez, con el volumen vacío; `docker compose down -v` vuelve a ellos. Si ya corriste una versión
  anterior del Ob3 en esta máquina, `docker compose down -v` antes: con el volumen ya creado,
  `init.sql` no vuelve a correr.
- **`MySqlConnector`** con SQL escrito a mano y siempre con parámetros (`@nombre`), sin ORM.
  - Es ADO.NET **async de verdad** (`OpenAsync`, `ExecuteReaderAsync`, `ExecuteNonQueryAsync`,
    `BeginTransactionAsync`): ninguna consulta bloquea un hilo, que es lo que pide el Ob2.
  - Los parámetros evitan la inyección SQL: nombres como `Ñandú Pick-up` o descripciones con `'`
    llegan tal cual.
  - Sin ORM: para las cinco tablas de la base del servidor no hace falta, y las consultas con
    `FOR UPDATE` quedan a la vista.
- **Una conexión por operación** (`BaseDatos.AbrirAsync` + `await using`). Una `MySqlConnection` no
  admite dos comandos a la vez, así que no se comparte entre clientes; el pool de `MySqlConnector` hace
  que abrir una sea barato.
- **Las imágenes siguen en disco** (la letra lo excluye de la base): `modelos.imagen` guarda solo el
  nombre del archivo.
- Al arrancar, el servidor **espera a la base** (`BaseDatos.EsperarAsync`): 30 intentos cada 3 s,
  solo si no llega al host. Una contraseña mal puesta falla enseguida.

## Esquema

Todo en `utf8mb4`. Los nombres de usuario y de modelo comparan **sin mayúsculas pero con tildes**
(`utf8mb4_0900_as_ci`: `Ana` = `ana`, `Nandu` ≠ `Ñandú`), como el `OrdinalIgnoreCase` del Ob1. Las
contraseñas comparan exactas (`utf8mb4_0900_bin`).

```mermaid
erDiagram
    usuarios ||--o{ modelos : crea
    usuarios ||--o{ reservas : hace
    usuarios ||--o{ actividades : registra
    modelos ||..o{ reservas : "por nombre, sin FK"
    reservas ||--o| ventas : "al acreditarse su pago"
    usuarios {
        varchar nombre PK
        varchar password
    }
    modelos {
        varchar nombre PK
        varchar creador FK
        text descripcion
        int precio "centavos"
        date fecha_entrega
        int stock
        varchar imagen "nombre del archivo o NULL"
    }
    reservas {
        int id PK "AUTO_INCREMENT"
        varchar usuario FK
        varchar modelo "INDEX (modelo, estado)"
        int precio "centavos, congelado al reservar"
        varchar estado "Pendiente, Confirmada, Rechazada, Cancelada, Vendida"
        int pago_id "NULL sin pago, sin FK"
        datetime fecha_creacion
        datetime ultima_actualizacion
    }
    ventas {
        int id PK "AUTO_INCREMENT"
        int reserva_id FK
        int pago_id "UNIQUE, una venta por pago"
        bigint monto "centavos, el precio de la reserva"
        datetime fecha
    }
    actividades {
        int id PK "orden del historial (CR10)"
        varchar usuario FK
        varchar tipo
        text detalle
        datetime momento
    }
```

- `reservas.modelo` **no tiene FK** a propósito: la baja de un modelo (CR4) solo exige que no tenga
  reservas activas, y las rechazadas o canceladas siguen apareciendo en "mis reservas" con el nombre
  del modelo borrado.
- El stock **no se descuenta** en la tabla: se calcula.
  - Disponibles = `stock` − (confirmadas + vendidas).
  - Activas = pendientes + confirmadas + vendidas.
  - Las vendidas cuentan desde el Ob3: una reserva `Vendida` ocupa su unidad para siempre y, como
    activa, impide la baja del modelo.
  - `CHECK`s en `precio`, `stock`, `monto`, `estado` y `tipo` dejan afuera valores imposibles aunque
    el código fallara.

### Lo que agregó el Ob3

En la base `edison`, la del servidor:

| Qué | Para qué |
|---|---|
| `reservas.precio` | El precio del modelo al reservar, en centavos. `ReservarAsync` lo copia en el mismo `INSERT`, con la fila del modelo bloqueada; modificar el modelo después no lo cambia (SP1). |
| `reservas.pago_id` | El pago asociado, o `NULL`. Lo pone `AsociarPagoAsync` cuando el servidor de pagos registra un pago (gRPC `AsociarPago`), y `LiberarPagoAsync` lo vuelve a `NULL` si el pago se rechaza. Sin FK: los pagos viven en otra base. |
| estado `Vendida` | Una confirmada con el pago acreditado. No se cancela y sigue ocupando su unidad. |
| tabla `ventas` | Una fila por pago acreditado: `reserva_id`, `pago_id` (`UNIQUE`), `monto` (el precio congelado de la reserva) y `fecha`. `RegistrarVentaAsync` pasa la reserva a `Vendida` e inserta la venta en la misma transacción, así que una reserva tiene a lo sumo una venta. |

El mismo contenedor de MySQL tiene **dos bases más**. `init.sql` las crea y le da al usuario `edison`
un `GRANT` explícito sobre ellas, porque la imagen solo le da permisos sobre `MYSQL_DATABASE`. Cada
servicio se conecta solo a la suya (su `DB_CONEXION` en `docker-compose.yml`), y por eso no hay FK
entre bases ([`decisiones.md` §7.6](decisiones.md#76-datos)).

| Base | Tabla | Columnas |
|---|---|---|
| `edison_pagos` (servidor de pagos) | `pagos` | `id` PK, `reserva_id`, `usuario`, `monto` (centavos; `NULL` hasta que el servidor asocia el pago y devuelve el precio congelado), `estado` (`Pendiente`, `Acreditado`, `Rechazado`), `webhook_url` (opcional), `fecha_creacion`, `fecha_procesado` |
| `edison_estadisticas` (servidor de estadísticas) | `reservas` | `reserva_id` PK, `modelo`, `cancelada`. Son las reservas confirmadas que contaron; una cancelada se marca, no se borra. |
| `edison_estadisticas` | `ventas` | `venta_id` PK, `reserva_id`, `modelo`, `monto` (centavos), `fecha` |

En `edison_estadisticas` las PK son los ids que manda el servidor en cada evento: uno repetido de
RabbitMQ no cuenta dos veces.

## Reglas de stock sin `lock`

En el Ob1 cada método del repositorio tomaba un `lock`. En el Ob2 no sirve: no se puede hacer `await`
dentro de un `lock`, y con varias conexiones el que tiene que serializar es la base.

Toda operación que **lee una cuenta y después escribe** según esa cuenta va en una transacción que
**empieza bloqueando la fila del modelo**:

```sql
SELECT nombre FROM modelos WHERE nombre = @nombre FOR UPDATE;
-- recién ahora se cuentan los disponibles / las activas
-- y se hace el INSERT, UPDATE o DELETE
COMMIT;
```

| Operación | Regla que protege |
|---|---|
| `ReservarAsync` (CR5) | se crea la reserva solo si quedan disponibles; una baja no puede colarse en el medio |
| `ProcesarAsync` (CR5) | se confirma solo si quedan disponibles; dos confirmaciones del mismo modelo no ven la misma última unidad |
| `ModificarAsync` (CR3) | el stock nuevo tiene que ser mayor que las reservas activas |
| `QuitarAsync` (CR4) | la baja exige que no haya reservas activas |
| `CambiarImagenAsync` | la imagen se cambia solo si el modelo sigue siendo de quien la sube |

- El `FOR UPDATE` serializa todo lo que toca **el mismo modelo**, como el `lock` del Ob1, pero modelos
  distintos ya no se esperan entre sí.
- Las transacciones usan **`READ COMMITTED`**. En `REPEATABLE READ` (el default de InnoDB) la cuenta
  que sigue al `FOR UPDATE` podría leer una foto anterior a lo que commiteó quien tenía la fila
  bloqueada.
- Las transiciones de estado de una reserva **llevan la condición en el `WHERE`**:
  - procesar exige `estado = 'Pendiente'`;
  - cancelar exige `estado IN ('Pendiente', 'Confirmada') AND pago_id IS NULL` (Ob3: una reserva con
    pago asociado no se cancela);
  - asociar un pago (Ob3) exige `estado = 'Confirmada' AND pago_id IS NULL`;
  - registrar la venta (Ob3) exige `estado = 'Confirmada'` y que `pago_id` sea el del pago acreditado.

  Si dos llegan a la vez, la que afecta 0 filas perdió. Esto resuelve la carrera **cancelar contra
  confirmar** sin ningún lock en memoria y, en el Ob3, la de **cancelar contra asociar un pago**.

## Requerimiento 5: cancelación de tareas

En el Ob1 un hilo revisaba todas las reservas cada segundo. En el Ob2 **cada reserva pendiente tiene
su propia `Task`** y su propio `CancellationTokenSource`.

`Servidor` mantiene dos diccionarios por id de reserva:

- `_reservasPendientes`: `ConcurrentDictionary<int, CancellationTokenSource>`, para poder cancelarla.
- `_tareasReservas`: `ConcurrentDictionary<int, Task>`, para esperarla en el cierre.

La fuente de cada reserva está **enlazada al token general de cierre**
(`CreateLinkedTokenSource`): cerrar el servidor también corta todas las esperas.

### Crear y cancelar una pendiente

```mermaid
sequenceDiagram
    actor C as Cliente
    participant M as ManejadorCliente
    participant S as Servidor
    participant T as Task de la reserva
    participant DB as MySQL

    C->>M: CrearReserva(modelo)
    M->>DB: ReservarAsync: FOR UPDATE, disponibles > 0, INSERT 'Pendiente'
    DB-->>M: reserva id = 7
    M->>S: ProgramarReserva(7)
    S->>T: cts = CreateLinkedTokenSource(cierre)<br/>ProcesarReservaAsync(7, espera, cts.Token)
    T->>T: await Task.Delay(SEGUNDOS_PROCESAMIENTO_RESERVAS, token)
    M-->>C: OK 7 PENDIENTE

    C->>M: CancelarReserva(7)
    M->>DB: UPDATE … SET 'Cancelada' WHERE id = 7 AND estado IN ('Pendiente','Confirmada') AND pago_id IS NULL
    DB-->>M: 1 fila
    M->>S: CancelarTareaReservaAsync(7)
    S->>T: cts.Cancel()
    T--xT: Task.Delay lanza OperationCanceledException<br/>la reserva nunca se procesa
    M-->>C: OK
```

- **El orden importa.** Primero se cancela en la base y después se corta la tarea. Si la espera vence
  justo en el medio, `ProcesarAsync` encuentra la reserva ya cancelada: su `UPDATE … WHERE estado =
  'Pendiente'` afecta 0 filas y no la toca.
- **Si no se cancela**, al vencer el `Task.Delay` la tarea confirma o rechaza según los disponibles.
  Si MySQL falla, reintenta al segundo en lugar de dejarla pendiente hasta el próximo reinicio.
- **Al arrancar**, como las reservas sobreviven al reinicio:
  - las pendientes que ya vencieron se procesan **una por una en orden de id**, antes de aceptar
    clientes, para que una posterior no le gane la última unidad a una anterior;
  - las que no vencieron reciben su tarea con el tiempo que les falta.
- **Al cerrar**, el token general cancela todas las esperas; las reservas quedan pendientes en la base
  y el arranque siguiente las retoma.

## Comprobantes

Se genera uno **cuando una reserva pasa a confirmada**: después del `COMMIT`, fuera de la transacción.
Es el comprobante de **reserva**, del Ob2. El de venta del Ob3 es otro: lo genera el servicio de
comprobantes en `data/comprobantes-venta` ([`decisiones.md` §7.2](decisiones.md#72-supuestos-sobre-la-letra)).

- **Ubicación:** `CARPETA_COMPROBANTES` del servidor. En Docker es `/app/comprobantes`, montada en el
  host como `data/comprobantes` (ver la [guía de Docker](ejecucion.md#ejecutar-con-docker)).
- **Nombre:** `comprobante-<idReserva>.txt`. El id es único, así que no se repite.
- **Formato:** texto plano UTF-8, una línea `Campo: valor` por dato, escrito a mano (la letra prohíbe
  parsers). El precio es el de la reserva, congelado al reservar (`reservas.precio`, SP1 del Ob3):
  cambiar el precio del modelo después no lo altera. La fecha de entrega es la que tiene el modelo
  cuando la reserva se confirma, leída con su fila todavía bloqueada. Ejemplo real, de una de las
  reservas precargadas:

```text
Reserva: 1
Usuario: bruno
Modelo: Aurora GT
Precio: USD 65.000,00
Entrega: 15/12/2026
Solicitada: 28/10/2026 14:28:29
Confirmada: 28/10/2026 14:28:39
```

- Se escribe con `File.WriteAllTextAsync`, **sin token de cierre**: es chico, y cortarlo en el cierre
  dejaría un archivo a medias.
- Si la escritura falla, **la reserva sigue confirmada** y el error sale en la consola del servidor:
  el comprobante es una consecuencia de confirmar, no una condición.
- Si después se cancela una reserva confirmada, **el comprobante se conserva**: registra que la
  confirmación existió. La cancelación queda en el historial (CR10).
- El cliente no tiene un comando para descargarlo; la letra solo pide verlo desde el host.
