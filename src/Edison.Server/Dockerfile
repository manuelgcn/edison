# Multi-stage, como pide la letra del Ob3 (decisiones §7.7). La medición contra el single-stage del
# Ob2 está en docs/imagen-servidor.md. Se construye desde la raíz:
#   docker build -f src/Edison.Server/Dockerfile -t edison-servidor .

# Etapa 1: compila con el SDK. No llega a la imagen final.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj Edison.Protocol/
COPY src/Edison.Domain/Edison.Domain.csproj Edison.Domain/
COPY src/Edison.Contratos/Edison.Contratos.csproj Edison.Contratos/
COPY src/Edison.Server/Edison.Server.csproj Edison.Server/
RUN dotnet restore Edison.Server/Edison.Server.csproj

COPY src/Edison.Protocol/ Edison.Protocol/
COPY src/Edison.Domain/ Edison.Domain/
COPY src/Edison.Contratos/ Edison.Contratos/
COPY src/Edison.Server/ Edison.Server/
# UseAppHost=false: se arranca con "dotnet Edison.Server.dll", así que el ejecutable nativo sobra.
RUN dotnet publish Edison.Server/Edison.Server.csproj -c Release --no-restore -o /publicado -p:UseAppHost=false

# Etapa 2: solo el runtime y lo publicado. aspnet y no runtime porque el servidor hospeda Kestrel para gRPC.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /publicado .

# Defaults de §6.2; compose o docker run -e los pisan. DB_CONEXION no va acá porque lleva contraseña.
ENV SERVIDOR_IP=0.0.0.0 \
    SERVIDOR_PUERTO=6000 \
    GRPC_PUERTO=5000 \
    CARPETA_IMAGENES=/app/imagenes \
    CARPETA_COMPROBANTES=/app/comprobantes \
    SEGUNDOS_PROCESAMIENTO_RESERVAS=10 \
    TAMANIO_MAXIMO_IMAGEN_MB=5 \
    TZ=America/Montevideo \
    LANG=es_UY.UTF-8

EXPOSE 6000 5000

ENTRYPOINT ["dotnet", "Edison.Server.dll"]
