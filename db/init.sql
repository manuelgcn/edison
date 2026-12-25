-- Esquema y datos de prueba de EDISON (OPRED-81, decisiones.md §6.1 y §5).
-- Lo corre la imagen de MySQL desde /docker-entrypoint-initdb.d/ sobre la base de MYSQL_DATABASE,
-- solo con el volumen vacío. Para volver a estos datos: docker compose down -v.

-- Sin esto el cliente mysql lee el archivo en otro charset y la ñ de bruno se guarda mal.
SET NAMES utf8mb4;

-- Collation utf8mb4_0900_as_ci en los nombres: sin distinguir mayúsculas pero sí tildes, como el
-- StringComparer.OrdinalIgnoreCase del Ob1 ("Ana" = "ana", "Nandu" ≠ "Ñandú").
-- Las contraseñas en utf8mb4_0900_bin: exactas y NO PAD (utf8mb4_bin ignora los espacios finales).

CREATE TABLE usuarios (
    nombre   VARCHAR(255) COLLATE utf8mb4_0900_as_ci NOT NULL,
    password VARCHAR(255) COLLATE utf8mb4_0900_bin   NOT NULL,
    PRIMARY KEY (nombre)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

CREATE TABLE modelos (
    nombre        VARCHAR(255) NOT NULL,
    creador       VARCHAR(255) NOT NULL,
    descripcion   TEXT         NOT NULL,
    precio        INT          NOT NULL,  -- en centavos, como Modelo.Precio
    fecha_entrega DATE         NOT NULL,
    stock         INT          NOT NULL,
    imagen        VARCHAR(255) NULL,      -- solo el nombre del archivo: la imagen sigue en disco
    PRIMARY KEY (nombre),
    FOREIGN KEY (creador) REFERENCES usuarios (nombre),
    CHECK (precio >= 0),
    CHECK (stock >= 0)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

-- modelo sin FK a propósito: la baja (CR4) solo exige que no haya reservas activas, y las
-- rechazadas o canceladas siguen saliendo en "mis reservas" con el nombre del modelo borrado.
CREATE TABLE reservas (
    id                   INT          NOT NULL AUTO_INCREMENT,
    usuario              VARCHAR(255) NOT NULL,
    modelo               VARCHAR(255) NOT NULL,
    precio               INT          NOT NULL,  -- el del modelo al reservar: modificarlo después no lo cambia (SP1)
    estado               VARCHAR(10)  NOT NULL,  -- el nombre de EstadoReserva, para Enum.Parse
    pago_id              INT          NULL,      -- el pago asociado; sin FK porque pagos vive en edison_pagos
    fecha_creacion       DATETIME     NOT NULL,
    ultima_actualizacion DATETIME     NOT NULL,
    PRIMARY KEY (id),
    FOREIGN KEY (usuario) REFERENCES usuarios (nombre),
    INDEX (modelo, estado),
    CHECK (precio >= 0),
    CHECK (estado IN ('Pendiente', 'Confirmada', 'Rechazada', 'Cancelada', 'Vendida'))
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

-- SP3. Una venta por pago acreditado: el UNIQUE de pago_id hace que una notificación repetida de
-- RabbitMQ (entrega at-least-once) no registre dos ventas.
CREATE TABLE ventas (
    id         INT      NOT NULL AUTO_INCREMENT,
    reserva_id INT      NOT NULL,
    pago_id    INT      NOT NULL,
    monto      BIGINT   NOT NULL,  -- en centavos: el precio congelado de la reserva
    fecha      DATETIME NOT NULL,
    PRIMARY KEY (id),
    UNIQUE (pago_id),
    FOREIGN KEY (reserva_id) REFERENCES reservas (id),
    CHECK (monto >= 0)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

-- Historial de CR10. id da el orden en que se registraron.
CREATE TABLE actividades (
    id      INT          NOT NULL AUTO_INCREMENT,
    usuario VARCHAR(255) NOT NULL,
    tipo    VARCHAR(20)  NOT NULL,  -- el nombre de TipoActividad
    detalle TEXT         NOT NULL,
    momento DATETIME     NOT NULL,
    PRIMARY KEY (id),
    FOREIGN KEY (usuario) REFERENCES usuarios (nombre),
    CHECK (tipo IN ('Login', 'ModeloAlta', 'ModeloModificacion', 'ModeloBaja',
                    'ReservaCreada', 'ReservaCancelada', 'Compra'))
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

-- Datos de prueba (§5), con las mismas actividades que registraba DatosPrueba.cs.

INSERT INTO usuarios (nombre, password) VALUES
    ('ana', '1234'),
    ('bruno', 'contraseña'),  -- la ñ: 10 caracteres, 11 bytes
    ('carla', '1234');

INSERT INTO modelos (nombre, creador, descripcion, precio, fecha_entrega, stock) VALUES
    ('Aurora GT', 'ana', 'Sedán deportivo, 520 km de autonomía', 6500000, '2026-12-15', 5),
    ('Brisa City', 'ana', 'Compacto urbano', 2890000, '2027-02-26', 3),
    -- Stock 1 y sin reservas: para probar dos clientes peleando por la última unidad.
    ('Última Unidad', 'bruno', 'Edición limitada, queda una sola', 9999900, '2027-03-01', 1),
    -- Separadores de otros formatos, tildes y saltos de línea: tienen que llegar intactos.
    ('Ñandú Pick-up', 'carla',
     'Autonomía: 400 km | Carga rápida: 30''\nTracción: 4×4 eléctrica\n¡Caja de 1,5 m³!',
     4750050, '2027-01-20', 4);

-- Quedan pendientes y el worker las confirma a los SEGUNDOS_PROCESAMIENTO_RESERVAS.
INSERT INTO reservas (id, usuario, modelo, precio, estado, fecha_creacion, ultima_actualizacion) VALUES
    (1, 'bruno', 'Aurora GT', 6500000, 'Pendiente', NOW(), NOW()),
    (2, 'carla', 'Brisa City', 2890000, 'Pendiente', NOW(), NOW());

INSERT INTO actividades (usuario, tipo, detalle, momento) VALUES
    ('ana', 'ModeloAlta', 'Aurora GT', NOW()),
    ('ana', 'ModeloAlta', 'Brisa City', NOW()),
    ('bruno', 'ModeloAlta', 'Última Unidad', NOW()),
    ('carla', 'ModeloAlta', 'Ñandú Pick-up', NOW()),
    ('bruno', 'ReservaCreada', 'Aurora GT (reserva 1)', NOW()),
    ('carla', 'ReservaCreada', 'Brisa City (reserva 2)', NOW());

-- Servidor de pagos (OPRED-119, decisiones §7.6): su propia base en este mismo contenedor. La imagen
-- de MySQL solo le da permisos al usuario sobre MYSQL_DATABASE, así que el GRANT va explícito.
CREATE DATABASE edison_pagos CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci;
GRANT ALL PRIVILEGES ON edison_pagos.* TO 'edison'@'%';

-- reserva_id sin FK: la reserva vive en la base edison y la valida el servidor por gRPC (AsociarPago).
CREATE TABLE edison_pagos.pagos (
    id               INT           NOT NULL AUTO_INCREMENT,
    reserva_id       INT           NOT NULL,
    usuario          VARCHAR(255)  NOT NULL,
    -- En centavos. NULL hasta que el servidor asocia el pago a la reserva: AsociarPago necesita el id
    -- del pago y recién ahí devuelve el precio congelado (SGP1).
    monto            BIGINT        NULL,
    estado           VARCHAR(10)   NOT NULL,  -- el nombre de EstadoPago, para Enum.Parse
    webhook_url      VARCHAR(2048) NULL,      -- SC3: opcional, viaja hasta comprobantes
    fecha_creacion   DATETIME      NOT NULL,
    fecha_procesado  DATETIME      NULL,
    PRIMARY KEY (id),
    INDEX (reserva_id),
    INDEX (usuario),
    CHECK (monto >= 0),
    CHECK (estado IN ('Pendiente', 'Acreditado', 'Rechazado'))
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

-- Servidor de estadísticas (OPRED-132, decisiones §7.6): su propia base en este mismo contenedor, con el
-- GRANT explícito por lo mismo que edison_pagos. No guarda contadores sino cada reserva y cada venta que
-- contó: las PK hacen que un evento repetido de RabbitMQ (entrega at-least-once) no sume dos veces.
CREATE DATABASE edison_estadisticas CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_as_ci;
GRANT ALL PRIVILEGES ON edison_estadisticas.* TO 'edison'@'%';

-- Las reservas confirmadas que contaron (SEC1). Una cancelada queda marcada en vez de borrarse: así un
-- reserva.confirmada repetido que llegue después no la vuelve a contar. Sin FK: la reserva vive en edison.
CREATE TABLE edison_estadisticas.reservas (
    reserva_id INT          NOT NULL,
    modelo     VARCHAR(255) NOT NULL,
    cancelada  BOOLEAN      NOT NULL,
    PRIMARY KEY (reserva_id),
    INDEX (modelo, cancelada)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;

-- Las ventas acreditadas (SEC1 y SEC2). La fecha es la de la venta: de acá salen el filtro desde/hasta de
-- CA2 y el ranking.
CREATE TABLE edison_estadisticas.ventas (
    venta_id   INT          NOT NULL,
    reserva_id INT          NOT NULL,
    modelo     VARCHAR(255) NOT NULL,
    monto      BIGINT       NOT NULL,  -- en centavos: el precio congelado de la reserva
    fecha      DATETIME     NOT NULL,
    PRIMARY KEY (venta_id),
    INDEX (modelo),
    INDEX (fecha),
    CHECK (monto >= 0)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_as_ci;
