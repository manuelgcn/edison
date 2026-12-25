# Una sola etapa, como en el teórico (decisiones §7.7). Se construye desde la raíz:
#   docker build -f src/Edison.Comprobantes/Dockerfile -t edison-comprobantes .
# Sin puerto: solo consume de RabbitMQ. Se escala con docker compose up -d --scale comprobantes=3 (SC2).
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj Edison.Protocol/
COPY src/Edison.Contratos/Edison.Contratos.csproj Edison.Contratos/
COPY src/Edison.Comprobantes/Edison.Comprobantes.csproj Edison.Comprobantes/
RUN dotnet restore Edison.Comprobantes/Edison.Comprobantes.csproj

COPY src/Edison.Protocol/ Edison.Protocol/
COPY src/Edison.Contratos/ Edison.Contratos/
COPY src/Edison.Comprobantes/ Edison.Comprobantes/
RUN dotnet publish Edison.Comprobantes/Edison.Comprobantes.csproj -c Release --no-restore -o /app -p:UseAppHost=false

WORKDIR /app
# Defaults de §6.2; compose o docker run -e los pisan. RABBITMQ_* van en el compose.
ENV CARPETA_COMPROBANTES_VENTA=/app/comprobantes-venta \
    SEGUNDOS_GENERACION_COMPROBANTE=8 \
    TZ=America/Montevideo

ENTRYPOINT ["dotnet", "Edison.Comprobantes.dll"]
