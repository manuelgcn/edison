# EDISON

EDISON is a distributed booking and sales system for electric vehicles. A user books a model, the
server confirms the booking if there is stock, and it becomes a sale when its payment is credited.
Seven .NET 10 applications cooperate over a custom TCP protocol, gRPC, RabbitMQ, REST, WebSocket
and a webhook, with MySQL and Docker Compose.

University team project for *Programación de Redes* (Network Programming), Universidad ORT Uruguay
(2026), built in three deliveries: the TCP server and client, the move to `async`/`await` with MySQL
and Docker, and the payment, web, statistics and receipt services. The code, the UI and the design
documents are in Spanish.

![UML component diagram: the seven applications, RabbitMQ and MySQL](docs/diagramas/componentes-ob3.svg)

## Applications

| Project | What it does | How it communicates |
|---|---|---|
| `Edison.Server` | Main server: users, catalog, bookings and sales | Custom TCP protocol, gRPC, RabbitMQ |
| `Edison.Client` | Console client: catalog, images, bookings and history | TCP with the server |
| `Edison.Pagos` | Payments API: registers, processes and queries payments | REST, gRPC with the server, RabbitMQ |
| `Edison.Web` | Web client: login, live catalog and payment of bookings | REST and WebSocket with the browser, gRPC, RabbitMQ |
| `Edison.Estadisticas` | Bookings, sales and revenue, per model and overall | RabbitMQ, REST, WebSocket |
| `Edison.Comprobantes` | Worker that writes the receipt of each sale; scales to several instances | RabbitMQ, webhook |
| `Edison.Admin` | Admin console with live statistics | WebSocket and REST |

Shared libraries: `Edison.Protocol` (TCP framing and serialization), `Edison.Domain` (entities and
MySQL repositories) and `Edison.Contratos` (the `.proto`, the events and the shared DTOs).

## Highlights

- **A TCP protocol written by hand.** Fixed-size ASCII header, length-prefixed UTF-8 fields measured
  in bytes, multi-frame listings and images sent in 8 KB chunks, all over raw sockets.
- **Asynchronous end to end.** One `Task` per client and per pending booking, with
  `CancellationToken` for cancelling a booking and for an orderly shutdown on `docker stop`.
- **The database settles the races.** Confirming the last unit locks the model's row; cancelling
  against confirming, or paying twice, is decided by conditional `UPDATE`s.
- **Sale events that survive a crash.** Topic exchange, durable queues, persistent messages,
  publisher confirms and manual acks. Consumers are idempotent, so a repeated payment never
  registers a second sale.
- **Each service owns its data.** Three databases, and no service reads another one's: they ask over
  gRPC or learn about changes from events.
- **Multi-stage server image**, [measured against the single-stage one](docs/imagen-servidor.md):
  368 MB instead of 1,572 MB.

![UML sequence diagram of a sale, from the payment to the receipt](docs/diagramas/secuencia-venta.svg)

## Getting started

Requires Docker with Docker Compose. From the repository root:

```bash
cp .env.example .env      # then change the passwords and JWT_CLAVE (32 characters or more)
docker compose up -d --build
```

Open <http://localhost:5002> and sign in with a test user: `bruno` / `contraseña` or `ana` / `1234`.
The console clients run one per terminal:

```bash
docker compose run --rm cliente
docker compose run --rm admin
```

`docker compose down -v` stops everything and resets the test data. To build without Docker, use the
.NET 10 SDK: `dotnet build Edison.slnx`. The full guide, with every variable, the webhook and the
parallel receipts, is in [`docs/ejecucion.md`](docs/ejecucion.md).

## Documentation (Spanish)

- [`docs/arquitectura-ob3.md`](docs/arquitectura-ob3.md): architecture, design of each component and known limitations.
- [`docs/decisiones.md`](docs/decisiones.md): design decisions with their reasons, and the gRPC, RabbitMQ and REST contracts.
- [`docs/protocolo.md`](docs/protocolo.md): the TCP protocol, command by command.
- [`docs/migracion-async.md`](docs/migracion-async.md): the move from threads to `async`/`await`.
- [`docs/base-de-datos.md`](docs/base-de-datos.md): MySQL schema and stock rules.
- [`docs/plan-pruebas.md`](docs/plan-pruebas.md): the manual test plan, run against Docker.
- [`docs/postman/`](docs/postman/): Postman collection for the REST APIs.

## Known limitations

- There is no automated test suite: it was tested with the manual plan and the Postman collection.
- User passwords are stored in plain text, and the TCP protocol is not encrypted.
- The payments and statistics APIs have no authentication: they are meant as internal services.
- Events wait in memory while the broker is down (no transactional outbox), and the webhook is not
  signed.

## AI assistance

The team used Claude Code as a coding assistant and Codex for automated reviews. Every change went
through a pull request.

## About this repository

This is a portfolio copy of the final delivery (v3.0.0, November 2026). The original repository,
with the full history, is private and belongs to the course.

## Authors

- Manuel García Conde Neira ([@manuelgcn](https://github.com/manuelgcn), [LinkedIn](https://www.linkedin.com/in/manuelgcn)):
  most of the TCP protocol, the bookings, the `async`/`await` migration, the gRPC service, the sale
  events and the web client's login, live catalog and payments.
- Juan Manuel Rodríguez ([@JRodriguez035](https://github.com/JRodriguez035))
- Juan Martín Tomasetti ([@juantomasetti1](https://github.com/juantomasetti1))

## License

[MIT](LICENSE).
