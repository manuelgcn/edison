# Una sola etapa, como en el teórico (decisiones §7.7; solo el servidor principal es multi-stage). Se
# construye desde la raíz:
#   docker build -f src/Edison.Pagos/Dockerfile -t edison-pagos .
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj Edison.Protocol/
COPY src/Edison.Domain/Edison.Domain.csproj Edison.Domain/
COPY src/Edison.Contratos/Edison.Contratos.csproj Edison.Contratos/
COPY src/Edison.Pagos/Edison.Pagos.csproj Edison.Pagos/
RUN dotnet restore Edison.Pagos/Edison.Pagos.csproj

COPY src/Edison.Protocol/ Edison.Protocol/
COPY src/Edison.Domain/ Edison.Domain/
COPY src/Edison.Contratos/ Edison.Contratos/
COPY src/Edison.Pagos/ Edison.Pagos/
RUN dotnet publish Edison.Pagos/Edison.Pagos.csproj -c Release --no-restore -o /app -p:UseAppHost=false

WORKDIR /app
# Defaults de §6.2; compose o docker run -e los pisan. DB_CONEXION, SERVIDOR_GRPC_URL, RABBITMQ_* y
# NOTIFICAR_PAGOS_ACREDITADOS no van acá porque llevan contraseña o dependen de dónde corre el resto.
ENV ASPNETCORE_HTTP_PORTS=5001 \
    SEGUNDOS_PROCESAMIENTO_PAGO=3 \
    TZ=America/Montevideo

EXPOSE 5001

ENTRYPOINT ["dotnet", "Edison.Pagos.dll"]
