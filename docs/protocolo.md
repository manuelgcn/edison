# Protocolo EDISON

**Estado:** vigente desde el Ob1. El Ob3 sumó el estado `VENDIDA` y el error `43`, sin cambiar
tramas ni comandos · **Jira:** OPRED-13
(épica `OPRED-2 · Protocolo`)

Especificación del protocolo propietario de EDISON: formato de trama, formato de campos y el
contrato de cada comando. El *porqué* de las decisiones de fondo está en
[`decisiones.md`](decisiones.md); acá está el *qué*, con el detalle necesario para implementar.

Las constantes de este documento están volcadas a código en `Edison.Protocol`:
`Comandos.cs` (§5) y `CodigosError.cs` (§8) en OPRED-14, `Constantes.cs` (§1 y §2) en OPRED-15.
El mecanismo que las usa —`Protocolo` sobre `NetworkDataHelper`, `EscritorDatos`/`LectorDatos`,
`Respuestas`— también es de OPRED-15. El campo crudo y `TransferenciaArchivos` (§4.3) son de
OPRED-18, y `Listados` (§4.2) de OPRED-19.

---

## 1. Formato de trama

Protocolo **orientado a caracteres** sobre TCP. Toda la trama es texto; no hay representación
binaria de enteros.

```
CMD(2)       LARGO(4)         DATOS(variable, ≤ 9999 bytes)
"00".."99"   "0000".."9999"   bytes UTF-8
```

- Cabecera de **6 bytes ASCII**, de largo fijo.
- `CMD` y `LARGO` van **alineados a la derecha con relleno `'0'`**: el comando 2 viaja como `"02"`,
  un cuerpo de 15 bytes como `"0015"`.
- `LARGO` es el tamaño de `DATOS` en **bytes**, no en campos ni en caracteres.
- No hay campo `HEADER`. La letra lo sugiere como `RES`/`REQ`, pero es prescindible en un protocolo
  estrictamente síncrono (1 petición → 1 o más respuestas, nunca al revés): cada lado ya sabe, por
  su rol en la conexión, si lo próximo que lee es una petición o una respuesta. El porqué completo
  de esta decisión está en [`decisiones.md`](decisiones.md#1-formato-de-trama).

Los anchos viven en `Constantes.cs`, y `LargoCabecera` sale de la suma de los dos y no de un `6`
literal, para que cambiar un ancho no deje al lector leyendo un largo distinto del que se escribe.

## 2. Formato de campos

`DATOS` es una secuencia de campos. Cada campo es **largo en 4 dígitos ASCII + contenido UTF-8**.
No hay separadores ni escapes: un campo puede contener cualquier carácter, incluidos dígitos y
saltos de línea, sin ambigüedad.

> **El largo cuenta bytes UTF-8, no caracteres.** `"contraseña"` son 10 caracteres y **11 bytes**.
> Medir siempre sobre `Encoding.UTF8.GetBytes(...)`, nunca sobre `string.Length`. Si el largo
> declarado no coincide con los bytes escritos, el lector queda desfasado y corrompe todas las
> tramas siguientes de esa conexión.

Un campo de largo `"0000"` es **vacío**. En los filtros de búsqueda, vacío significa *filtro no
aplicado*.

### Tipos

Todos los tipos viajan como texto y se codifican como campos normales.

| Tipo | Representación | Ejemplo | Nota |
|---|---|---|---|
| `texto` | UTF-8 tal cual | `0003ana` | |
| `entero` | dígitos decimales, sin signo ni separadores | `000242` (el número 42) | |
| `precio` | **centavos**, entero | `4500000` = USD 45.000,00 | ver abajo |
| `fecha` | `AAAAMMDD` (8 caracteres) | `20261225` | |
| `marca` | `AAAAMMDDHHMMSS` (14 caracteres) | `20260916143005` | fecha y hora |
| `bool` | `"1"` o `"0"` (1 carácter) | `00011` | |
| `estado` | palabra en mayúsculas | `PENDIENTE` | ver §7 |
| `bytes` | bytes crudos, sin codificar | — | solo el chunk; ver §4.3 |

**Por qué precios en centavos:** un decimal como texto obliga a acordar separador (`,` vs `.`) y
arrastra los errores de redondeo de `double`. Un entero de centavos no tiene ninguno de los dos
problemas y se formatea para mostrar solo en la capa de presentación del cliente.

**Por qué fechas en `AAAAMMDD`:** es independiente del locale de la máquina, tiene largo fijo y
ordena lexicográficamente igual que cronológicamente, lo que simplifica el filtro *entrega hasta*.

> Las representaciones de `precio`, `fecha`, `marca` y `estado` **se definen en este documento**
> (no venían del kickoff, que las dejó pendientes).

## 3. Respuestas

Toda respuesta empieza con un campo de **estado**: `"OK"` o `"ERR"`.

```
OK    →  0002OK   [ …campos propios del comando… ]
ERR   →  0003ERR  <codigo:entero>  <mensaje:texto>
```

El `CMD` de la respuesta **repite** el de la petición, también en los errores. Así el cliente
puede verificar que está leyendo la respuesta que corresponde — es el único chequeo de sincronización
que queda una vez sacado `HEADER` (ver [`decisiones.md`](decisiones.md#1-formato-de-trama)).

Un error no cierra la conexión: el servidor responde `ERR` y sigue atendiendo (requerimiento de
*Manejo de errores* de la letra). Las excepciones son el cierre pedido con `99` y la cabecera
ilegible.

**Cabecera ilegible** (`CMD` o `LARGO` no numéricos): el servidor no sabe qué comando era ni dónde
termina la trama, y el stream ya no se puede resincronizar. Intenta responder `ERR`
`TRAMA_MAL_FORMADA` con `CMD` `00` —el único caso en que el `CMD` no repite el de la petición— y
cierra esa conexión (`ManejadorCliente.AtenderAsync`); los demás clientes siguen atendidos. Un campo
ilegible dentro de una trama con cabecera válida (un `entero` con signo o con letras) también da
`TRAMA_MAL_FORMADA`, pero con el `CMD` de la petición y sin cerrar.

**La regla vale para la primera respuesta de cada intercambio, no para las tramas de ítem** de un
listado multi-trama (§4.2): ésas empiezan directamente con los campos del ítem. Un lector escrito
contra esta sección que intente leer `OK`/`ERR` en cada trama de un listado se desfasa en la
segunda. Consecuencia conocida: una vez mandada la trama de cantidad, el servidor no tiene forma de
avisar un error a mitad de listado. Por eso arma todas las tramas de ítem **antes** de mandar la
cantidad (§4.2): lo único que puede fallar después es la conexión.

### Ejemplos completos

**Login** de `ana` con contraseña `1234` (petición):

```
02 0015 0003ana00041234
        └─ DATOS: "0003"+"ana" (7) + "0004"+"1234" (8) = 15 bytes
```

**Respuesta de error** a ese login:

```
02 0050 0003ERR 000210 0033Usuario o contraseña incorrectos
        └ código 10    └ el mensaje son 32 caracteres pero 33 bytes (la ñ)
```

## 4. Patrones de intercambio

Tres formas, según quién manda el volumen de datos.

### 4.1 Simple — 1 petición / 1 respuesta

El caso normal. El cliente manda una petición, el servidor responde una vez.

### 4.2 Multi-trama — 1 petición / N+1 respuestas

> **Implementado en OPRED-19:** `Listados.EnviarAsync` del lado del servidor y `Listados.RecibirAsync` del
> lado del cliente, genéricos para `20`, `31` y `40`. Cada comando arma y lee sus propios campos.

Para listados y descargas, donde el volumen lo manda el **servidor**. Existe porque un listado
completo no entra en los 9999 bytes de una trama.

```
cliente  →  20  <filtros>
servidor →  20  0002OK  <cantidad:entero>      ← cuántas tramas vienen
servidor →  20  <campos del item 1>
servidor →  20  <campos del item 2>
             …                                  ← exactamente <cantidad> tramas
```

El cliente lee la primera respuesta, obtiene `cantidad` y lee exactamente esa cantidad de tramas
más. Si `cantidad` es `0`, no viene ninguna. Si la primera respuesta es `ERR`, no viene ninguna.

**El servidor arma todas las tramas antes de mandar la cantidad.** Un ítem que no entra en los 9999
bytes (un nombre enorme) salta ahí, cuando todavía se puede responder `ERR`; si saltara a mitad de
listado, el cliente se quedaría esperando tramas que no llegan.

**El cliente lee todas las tramas antes de parsear los ítems.** Si un ítem viene mal formado, las
tramas del listado ya se consumieron y la conexión sigue sincronizada para la próxima petición.

> **`22` DescargarImagen no usa el lector genérico.** Su primera trama es de metadatos
> (`archivo`, `tamaño`, `cantidad_chunks`), así que la cantidad **no** es el primer campo: pasarla
> por un lector que asume el orden de arriba hace que lea el nombre del archivo como cantidad de
> tramas. La descarga la maneja el helper de transferencia, que conoce ese encabezado.

### 4.3 Por chunks — N peticiones / N respuestas

> **Implementado en OPRED-18:** `EscribirBytes`/`LeerBytes` para el campo crudo y
> `TransferenciaArchivos` para los dos sentidos (subida `13` y descarga `22`). La representación
> —binario crudo, no Base64— está en [`decisiones.md`](decisiones.md#cómo-viaja-el-campo-bytes-del-chunk-1709).

Para subir archivos, donde el volumen lo manda el **cliente**. Cada trama de chunk es una petición
independiente que el servidor responde.

```
cliente  →  13  <modelo> <archivo> <tamaño> <cantidad_chunks>     ← metadatos
servidor →  13  0002OK
cliente  →  13  <chunk 1>            ← solo el chunk, nada más
servidor →  13  0002OK
             …
```

> **La trama de chunk transporta solo el chunk.** Un chunk de 8192 bytes consume 8196 de los 9999
> disponibles; agregarle el nombre del archivo u otro campo puede desbordar el límite. Los metadatos
> van en la trama previa.
>
> **Y sus bytes van crudos.** El campo del chunk es la única excepción a "todo campo es UTF-8":
> se copia del `FileStream` al socket y del socket al `FileStream`, sin pasar por `string`. Un
> `0xFF` de un JPEG no es UTF-8 válido, así que codificarlo y decodificarlo lo reemplaza por
> `U+FFFD`: la imagen llega corrupta y, como el reemplazo ocupa 3 bytes, 8192 bytes arbitrarios
> pueden inflarse a ~24 KB y ni siquiera entrar en `LARGO`.

**Por qué el servidor responde cada chunk** en vez de solo al final: el bucle del servidor es
`leer trama → procesar → responder`, uno a uno. Si el cliente mandara N chunks seguidos sin leer las
respuestas, éstas se acumularían en el socket y la próxima lectura del cliente devolvería una
respuesta vieja, desincronizando la conexión. Responder cada chunk cuesta una trama de 15 bytes y
además permite abortar la transferencia ante un error.

El tamaño de chunk es **8192 bytes**. El último chunk puede ser menor.

**Cuándo sale cada OK:** cuando el chunk ya está escrito en disco, y el del último recién con el
archivo guardado en su lugar y, en la subida, también en la base. Si la base falla, ese último chunk
recibe un `ERR` en lugar de un éxito falso. Si algo falla, el chunk en curso queda sin contestar y el servidor le
responde `ERR`, así que el cliente nunca queda esperando una respuesta que no llega ni lee una de
más.

**Archivo parcial:** el receptor escribe en `<archivo>.parcial` y lo mueve al nombre final solo al
terminar. Si la conexión se corta o llega un chunk inválido, se borra el parcial y el archivo que ya
existiera con ese nombre queda intacto.

**Nombre recibido:** tiene que ser un nombre suelto, sin ruta (`..\x.exe` se rechaza con
`DATOS_INVALIDOS`), porque se combina con la carpeta de destino configurada.

---

## 5. Tabla de comandos

| CMD | Nombre | Sesión | Patrón | CR |
|---|---|:---:|---|---|
| `01` | Registro | — | simple | CR1 |
| `02` | Login | — | simple | CR1 |
| `03` | Logout | sí | simple | CR1 |
| `10` | AltaModelo | sí | simple | CR2 |
| `11` | ModificarModelo | sí | simple | CR3 |
| `12` | BajaModelo | sí | simple | CR4 |
| `13` | SubirImagen | sí | chunks | CR2, CR3 |
| `20` | ListarModelos | sí | multi-trama | CR7 |
| `21` | DetalleModelo | sí | simple | CR8 |
| `22` | DescargarImagen | sí | multi-trama | CR8 |
| `30` | CrearReserva | sí | simple | CR5 |
| `31` | ListarReservas | sí | multi-trama | CR9 |
| `32` | CancelarReserva | sí | simple | CR6 |
| `40` | Historial | sí | multi-trama | CR10 |
| `99` | Cerrar | — | simple | — |

**Sesión = sí** significa que el servidor responde `NO_AUTENTICADO` si esa conexión no hizo login.
La columna está en código como `Comandos.RequiereSesion`, para que el dispatcher no repita la lista.
La sesión pertenece a la conexión, no al usuario: si el mismo usuario abre dos clientes, son dos
sesiones independientes.

---

## 6. Detalle de cada comando

### `01` Registro — CR1

| | Campos en orden |
|---|---|
| **Petición** | `usuario:texto` · `password:texto` |
| **Respuesta OK** | — |

Errores: `USUARIO_YA_EXISTE`, `DATOS_INVALIDOS` (usuario o password vacíos, o de más de 255
caracteres).

El nombre de usuario **no distingue mayúsculas**: con `Ana` registrada, registrar `ana` da
`USUARIO_YA_EXISTE` y entrar como `ana` inicia la sesión de `Ana`. Se le quitan los espacios de los
extremos; a la contraseña no.

### `02` Login — CR1

| | Campos en orden |
|---|---|
| **Petición** | `usuario:texto` · `password:texto` |
| **Respuesta OK** | `usuario:texto` (como quedó registrado) · `mensaje:texto` (bienvenida) |

Errores: `CREDENCIALES_INVALIDAS`, `SESION_YA_INICIADA`.
`usuario` puede diferir en mayúsculas del que se mandó; el cliente se queda con ese, que es el que
el servidor usa como creador de modelos y dueño de reservas.
Registra un evento `LOGIN` en el historial (CR10).

### `03` Logout — CR1

| | Campos en orden |
|---|---|
| **Petición** | — |
| **Respuesta OK** | — |

Errores: `NO_AUTENTICADO`. No cierra la conexión: la deja disponible para otro login.

### `10` AltaModelo — CR2

| | Campos en orden |
|---|---|
| **Petición** | `nombre:texto` · `descripcion:texto` · `precio:precio` · `entrega:fecha` · `stock:entero` |
| **Respuesta OK** | — |

Errores: `NO_AUTENTICADO`, `MODELO_YA_EXISTE`, `DATOS_INVALIDOS` (nombre
vacío o de más de 255 caracteres, descripción de más de 8378 bytes UTF-8, fecha de entrega anterior
a hoy). Un precio o un stock negativos no llegan a esa validación: el tipo `entero` no lleva signo
(§2), el campo no se puede leer y la respuesta es `TRAMA_MAL_FORMADA`.
El tope de la descripción es lo que deja libre la respuesta de `21` en los 9999 bytes de una
trama, con nombre y creador en su peor caso: más larga, el detalle del modelo no se podría mandar. La imagen es **opcional** y se sube aparte con `13`. El creador queda registrado como dueño.

### `11` ModificarModelo — CR3

| | Campos en orden |
|---|---|
| **Petición** | `nombre:texto` · `descripcion:texto` · `precio:precio` · `entrega:fecha` · `stock:entero` |
| **Respuesta OK** | — |

`nombre` identifica el modelo y **no se modifica** (es la clave del catálogo). Los demás campos
reemplazan a los actuales; un campo vacío deja el valor sin cambiar.

Errores: `NO_AUTENTICADO`, `MODELO_NO_EXISTE`, `NO_ES_DUEÑO`, `SIN_UNIDADES_DISPONIBLES`
(CR3 solo permite modificar mientras haya disponibles), `STOCK_MENOR_A_RESERVAS` (el nuevo stock
debe ser **estrictamente mayor** a las reservas activas: con stock 5 y 5 reservas activas, volver a
mandar 5 se rechaza), `DATOS_INVALIDOS` (fecha de entrega anterior a hoy o descripción de más de 8378 bytes, como en `10`).
Las reservas **activas** son las pendientes, las confirmadas y, desde el Ob3, las vendidas.

> **Ojo con la combinación de las dos reglas:** si `disponibles = stock − (confirmadas + vendidas)`
> llega a 0, exigir disponibles > 0 para modificar deja al dueño sin poder subir el stock, que es
> justo lo que destrabaría el modelo. Ver §9.

> **Implementado en OPRED-29**, hoy `ManejadorCliente.ModificarModeloAsync` y
> `RepositorioModelos.ModificarAsync`. Las dos reglas se chequean en la misma transacción que el
> cambio, con la fila del modelo bloqueada (`SELECT … FOR UPDATE`).
> En el Ob1 se chequeaban dentro del mismo `lock` que el cambio.
> Aplica la regla de la letra tal cual (sin disponibles no se modifica nada, tampoco el stock): es
> la limitación de §9. La regla del stock solo se mira si el campo `stock` viene con valor. La
> imagen se cambia con `13`.

### `12` BajaModelo — CR4

| | Campos en orden |
|---|---|
| **Petición** | `nombre:texto` |
| **Respuesta OK** | — |

Errores: `NO_AUTENTICADO`, `MODELO_NO_EXISTE`, `NO_ES_DUEÑO`, `TIENE_RESERVAS_ACTIVAS` (el modelo
tiene reservas pendientes, confirmadas o vendidas).

Desde el Ob3 **una venta impide la baja**: una reserva `VENDIDA` no se cancela (`32`) y sigue
contando como activa, así que un modelo con ventas ya no se puede dar de baja.

Al eliminar, el servidor **borra también la imagen asociada del disco** (SR3), con
`ManejadorCliente.BorrarImagen`. Si otro cliente la está descargando, se borra igual: la descarga
abre el archivo con `FileShare.Delete` (OPRED-39), así que termina de leerlo y no queda huérfano.

> **Implementado en OPRED-28**, hoy `ManejadorCliente.BajaModeloAsync` y
> `RepositorioModelos.QuitarAsync`. `TIENE_RESERVAS_ACTIVAS` entró con OPRED-32: se chequea en la
> transacción de `QuitarAsync`, con la fila del modelo bloqueada (`FOR UPDATE`).
> En el Ob1 se chequeaba dentro del `lock` de `Quitar`.

### `13` SubirImagen — CR2, CR3 · patrón chunks

| | Campos en orden |
|---|---|
| **Petición** (metadatos) | `modelo:texto` · `archivo:texto` · `tamaño:entero` · `cantidad_chunks:entero` |
| **Respuesta OK** | — |
| **Petición** (cada chunk) | `chunk:bytes` |
| **Respuesta OK** | — |

Errores: `NO_AUTENTICADO`, `MODELO_NO_EXISTE`, `NO_ES_DUEÑO`, `SIN_UNIDADES_DISPONIBLES` (solo
fuera del alta, ver abajo), `ARCHIVO_DEMASIADO_GRANDE` (más de
`TAMANIO_MAXIMO_IMAGEN_MB`), `TRANSFERENCIA_INCOMPLETA`, `DATOS_INVALIDOS` (nombre de archivo con ruta, cantidad
de chunks que no da con el tamaño, archivo vacío).

> **Implementado en OPRED-38:** `ManejadorCliente.SubirImagenAsync` en el servidor y
> `MenuModelos.SubirImagenAsync` en el cliente, que también la ofrece al terminar el alta.

**Alta o modificación.** Si el comando anterior de la conexión fue el `10` que dio de alta ese mismo
modelo, la imagen es parte del alta (CR2). Si no, es una modificación (CR3): se rechaza con
`SIN_UNIDADES_DISPONIBLES` cuando no quedan disponibles, igual que el `11`, y queda en el historial
como `MODELO_MODIFICACION`. Lo decide el servidor con el estado de la sesión, sin un campo que el
cliente pueda falsear. La regla de disponibles se mira al recibir los metadatos, antes del `OK`.

Cómo lo sostiene el servidor, porque el protocolo no lo distingue solo:

- **Metadatos y chunk comparten el `CMD 13`.** El manejador de `13` valida los metadatos, responde
  `OK` y lee él mismo los chunks con `RecibirArchivoAsync` antes de volver al bucle de atención. Así un
  chunk nunca llega al dispatcher, y una trama de metadatos siempre abre una subida nueva.
- **`TRANSFERENCIA_INCOMPLETA` no se puede entregar si la conexión ya murió** — ahí solo queda
  borrar el archivo parcial (OPRED-18). El código se usa cuando la conexión sigue viva y lo
  recibido no cierra: un chunk de otro tamaño que el esperado.

El servidor guarda en la carpeta indicada por la variable `CARPETA_IMAGENES`, con un **nombre
único** (no el que mandó el cliente) para que dos modelos puedan subir `foto.jpg`. Subir una imagen
a un modelo que ya tiene la reemplaza (CR3): la anterior se borra del disco recién cuando la nueva
llegó entera, así que si la subida se corta el modelo queda como estaba —sin imagen si no tenía,
con la anterior si tenía— y no queda ningún archivo a medias.

### `20` ListarModelos — CR7 · patrón multi-trama

| | Campos en orden |
|---|---|
| **Petición** | `nombre:texto` · `precio_min:precio` · `precio_max:precio` · `min_disponibles:entero` · `entrega_hasta:fecha` |
| **Respuesta OK** #1 | `cantidad:entero` |
| **Respuesta** #2..N+1 | `nombre:texto` · `precio:precio` · `entrega:fecha` · `disponibles:entero` · `tiene_imagen:bool` |

Los cinco filtros son **opcionales**: un campo vacío (`"0000"`) no filtra. `nombre` filtra por
coincidencia parcial, sin distinguir mayúsculas.

Errores: `NO_AUTENTICADO`, `FILTRO_INVALIDO` (por ejemplo `precio_min` > `precio_max`).

> **Implementado en OPRED-30**, hoy `ManejadorCliente.ListarModelosAsync` y
> `RepositorioModelos.ListarAsync`, que trae el catálogo con sus disponibles en una sola consulta;
> el filtrado se hace afuera, sobre ese resultado.
> En el Ob1 era una copia del catálogo tomada en un solo `lock`.
> Los modelos agotados **se listan** con `disponibles = 0`; quien no los quiera pone
> `min_disponibles = 1`. El listado sale ordenado por nombre.

### `21` DetalleModelo — CR8

| | Campos en orden |
|---|---|
| **Petición** | `nombre:texto` |
| **Respuesta OK** | `nombre:texto` · `descripcion:texto` · `precio:precio` · `entrega:fecha` · `stock:entero` · `disponibles:entero` · `reservadas:entero` · `dueño:texto` · `tiene_imagen:bool` |

`disponibles = stock − (confirmadas + vendidas)`; `reservadas` es la cantidad de reservas
**activas** (pendientes + confirmadas + vendidas). Las vendidas cuentan desde el Ob3: la unidad
pagada sigue ocupada.

Errores: `NO_AUTENTICADO`, `MODELO_NO_EXISTE`.

### `22` DescargarImagen — CR8 · patrón multi-trama

| | Campos en orden |
|---|---|
| **Petición** | `nombre:texto` (modelo) |
| **Respuesta OK** #1 | `archivo:texto` · `tamaño:entero` · `cantidad_chunks:entero` |
| **Respuesta** #2..N+1 | `chunk:bytes` |

El cliente guarda en la carpeta indicada por la variable `CARPETA_DESCARGAS`.

Errores: `NO_AUTENTICADO`, `MODELO_NO_EXISTE`, `MODELO_SIN_IMAGEN`.

### `30` CrearReserva — CR5

| | Campos en orden |
|---|---|
| **Petición** | `modelo:texto` |
| **Respuesta OK** | `id_reserva:entero` · `estado:estado` (siempre `PENDIENTE`) |

La reserva nace `PENDIENTE` y **no descuenta stock**. Una tarea del servidor (una `Task` por
reserva) la procesa `SEGUNDOS_PROCESAMIENTO_RESERVAS` segundos después de creada y la pasa a
`CONFIRMADA` o, si no hay unidades disponibles en ese momento, a `RECHAZADA`.

Errores: `NO_AUTENTICADO`, `MODELO_NO_EXISTE`, `SIN_UNIDADES_DISPONIBLES` (`disponibles = 0`).
Registra un evento `RESERVA_CREADA` en el historial (CR10).

> **Implementado en OPRED-32**, hoy `ManejadorCliente.CrearReservaAsync` y
> `RepositorioModelos.ReservarAsync`. Las reglas cruzan modelos y reservas (reservar mira el stock
> y la baja mira las reservas), así que cada una va en una transacción que empieza bloqueando la
> fila del modelo con `SELECT … FOR UPDATE`. La actividad se registra después del `COMMIT`.
> En el Ob1 las dos colecciones estaban en memoria y compartían un solo `lock`.

> **Ob1 (OPRED-33), ya no está en el código:** un hilo propio (`Servidor.ProcesarReservas`)
> revisaba las pendientes cada 1 s y `RepositorioModelos.ProcesarPendientes` las confirmaba en
> memoria. Lo reemplazó el Ob2 (nota siguiente). Se mantiene que cada confirmación registra un
> evento `COMPRA` en el historial, después de la transacción.

> **Ob2, OPRED-86:** el hilo se reemplaza por una `Task` por reserva (`Servidor.ProgramarReserva`):
> `Task.Delay` de `SEGUNDOS_PROCESAMIENTO_RESERVAS` con su `CancellationTokenSource` (atado al token
> general del cierre) y después `RepositorioModelos.ProcesarAsync`. Ver §6.4 de `decisiones.md`.
> **OPRED-87:** cancelar una pendiente (`32`) llama a `Servidor.CancelarTareaReservaAsync`, que hace
> `Cancel()` y `Dispose()` de su token y lo saca del diccionario, así su tarea nunca la procesa.
> **OPRED-89:** al arrancar, `Servidor.RetomarPendientesAsync` procesa las vencidas una por una en
> orden de id antes de aceptar clientes y le da su tarea al resto con lo que le falta.

### `31` ListarReservas — CR9 · patrón multi-trama

| | Campos en orden |
|---|---|
| **Petición** | — |
| **Respuesta OK** #1 | `cantidad:entero` |
| **Respuesta** #2..N+1 | `id_reserva:entero` · `modelo:texto` · `estado:estado` · `creada:marca` · `actualizada:marca` |

Devuelve solo las reservas del usuario de la sesión.

Errores: `NO_AUTENTICADO`.

### `32` CancelarReserva — CR6

| | Campos en orden |
|---|---|
| **Petición** | `id_reserva:entero` |
| **Respuesta OK** | — |

Se puede cancelar una reserva `PENDIENTE` o `CONFIRMADA`; nunca una `RECHAZADA`, una ya
`CANCELADA` ni una `VENDIDA` (Ob3: pagada, la unidad es del comprador). Al cancelar una `CONFIRMADA`, la unidad vuelve a quedar disponible.

Ob3 (SP1): tampoco se cancela una `CONFIRMADA` con pago asociado, es decir con un pago registrado
que no fue rechazado (§7.2 de `decisiones.md`). Da `RESERVA_CON_PAGO`.

Errores: `NO_AUTENTICADO`, `RESERVA_NO_EXISTE`, `NO_ES_DUEÑO_RESERVA`, `RESERVA_NO_CANCELABLE`,
`RESERVA_CON_PAGO`.

### `40` Historial — CR10 · patrón multi-trama

| | Campos en orden |
|---|---|
| **Petición** | — |
| **Respuesta OK** #1 | `cantidad:entero` |
| **Respuesta** #2..N+1 | `momento:marca` · `tipo:estado` · `detalle:texto` |

Valores de `tipo`: `LOGIN`, `MODELO_ALTA`, `MODELO_MODIFICACION`, `MODELO_BAJA`, `RESERVA_CREADA`,
`RESERVA_CANCELADA`, `COMPRA`. Se registra `COMPRA` cuando una reserva del usuario pasa a
`CONFIRMADA` (supuesto del Ob1: las compras son las reservas confirmadas). En el Ob3 la venta —el
pago acreditado— no agrega otra entrada al historial: se ve como estado `VENDIDA` en `31`.

Errores: `NO_AUTENTICADO`.

> **Implementado en OPRED-41:** `ManejadorCliente.HistorialAsync` en el servidor y `MenuHistorial` en
> el cliente. Las actividades salen en orden cronológico. Cada handler registra la suya con
> `RepositorioActividades.RegistrarAsync` justo después de que la operación tuvo éxito.

### `99` Cerrar

| | Campos en orden |
|---|---|
| **Petición** | — |
| **Respuesta OK** | — |

El servidor responde `OK` y **después** cierra la conexión; el cliente cierra al recibirla. Es el
único comando que termina el bucle de atención.

---

## 7. Valores de `estado`

| Campo | Valores |
|---|---|
| Reserva | `PENDIENTE` · `CONFIRMADA` · `RECHAZADA` · `CANCELADA` · `VENDIDA` |
| Evento de historial | `LOGIN` · `MODELO_ALTA` · `MODELO_MODIFICACION` · `MODELO_BAJA` · `RESERVA_CREADA` · `RESERVA_CANCELADA` · `COMPRA` |

Van como texto y no como número para que una trama capturada se pueda leer sin tabla de traducción
al lado.

## 8. Códigos de error

Numeración **confirmada** en OPRED-14 y congelada en `CodigosError.cs`. Cada rango tiene un dueño:
el que necesite un código nuevo lo agrega dentro de su rango y no pisa a nadie.

| Rango | Familia | Dueño |
|---|---|---|
| `10–19` | autenticación | Juan Martín |
| `20–39` | modelos | Juan Manuel |
| `40–59` | reservas | Juan Martín |
| `60–69` | imágenes | Manuel |
| `70–79` | historial | Manuel — reservado, hoy vacío |
| `90–99` | protocolo | Manuel |

En C# los nombres van en PascalCase (`CodigosError.NoEsDuenio`); acá se listan en mayúsculas para
que se lean igual que en el detalle de cada comando.

| Código | Nombre | Se usa en |
|---|---|---|
| `10` | `CREDENCIALES_INVALIDAS` | 02 |
| `11` | `USUARIO_YA_EXISTE` | 01 |
| `12` | `NO_AUTENTICADO` | todos los de sesión |
| `13` | `SESION_YA_INICIADA` | 02 |
| `20` | `MODELO_NO_EXISTE` | 11, 12, 13, 21, 22, 30 |
| `21` | `MODELO_YA_EXISTE` | 10 |
| `22` | `NO_ES_DUEÑO` | 11, 12, 13 |
| `23` | `SIN_UNIDADES_DISPONIBLES` | 11, 13, 30 |
| `24` | `STOCK_MENOR_A_RESERVAS` | 11 |
| `25` | `TIENE_RESERVAS_ACTIVAS` | 12 |
| `26` | `FILTRO_INVALIDO` | 20 |
| `40` | `RESERVA_NO_EXISTE` | 32 |
| `41` | `RESERVA_NO_CANCELABLE` | 32 |
| `42` | `NO_ES_DUEÑO_RESERVA` | 32 |
| `43` | `RESERVA_CON_PAGO` | 32 |
| `60` | `MODELO_SIN_IMAGEN` | 22 |
| `61` | `ARCHIVO_DEMASIADO_GRANDE` | 13 |
| `62` | `TRANSFERENCIA_INCOMPLETA` | 13 |
| `90` | `COMANDO_DESCONOCIDO` | — |
| `91` | `TRAMA_MAL_FORMADA` | — cabecera o campo que no se puede leer (§3) |
| `92` | `DATOS_INVALIDOS` | 01, 10, 11, 13 — un campo que se lee bien pero trae un valor que no se acepta |
| `99` | `ERROR_INTERNO` | — |

Tres asignaciones que no se leen solas:

- **`NO_AUTENTICADO` (12)** está en el rango de auth pero lo devuelve todo comando de sesión, de los
  tres dueños. Es el único código compartido a propósito.
- **`DATOS_INVALIDOS` (92)** queda en protocolo y no en modelos: es validación de los valores de la
  petición (un nombre vacío, una fecha de entrega pasada), no una regla del catálogo. Un campo que
  no se puede leer con su tipo (un `entero` con signo) es `TRAMA_MAL_FORMADA` (91).
- **`NO_ES_DUEÑO` (22) y `NO_ES_DUEÑO_RESERVA` (42) son códigos distintos**, uno de modelos y otro
  de reservas.

## 9. Limitaciones conocidas

- **CR3 con `disponibles = 0`** (§6, comando `11`): se aplica la regla de la letra tal cual, así que
  el dueño no puede modificar un modelo agotado, tampoco para subirle el stock ni para cambiarle la
  imagen (`SIN_UNIDADES_DISPONIBLES`). Se destraba cuando se cancela una de sus reservas
  confirmadas. Desde el Ob3, si todas sus unidades están vendidas queda así: una `VENDIDA` no se
  cancela.
