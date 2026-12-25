# Una sola etapa, como en el teórico (decisiones §7.7; el servidor es multi-stage). Se construye desde la raíz:
#   docker build -f src/Edison.Client/Dockerfile -t edison-cliente .
# Es de consola: sin -it, ReadLine devuelve null y el cliente termina apenas arranca.
#   docker run -it --rm edison-cliente
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /app

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj src/Edison.Protocol/
COPY src/Edison.Client/Edison.Client.csproj src/Edison.Client/
RUN dotnet restore src/Edison.Client/Edison.Client.csproj

COPY src/Edison.Protocol/ src/Edison.Protocol/
COPY src/Edison.Client/ src/Edison.Client/
RUN dotnet build src/Edison.Client/Edison.Client.csproj -c Release --no-restore

# Defaults de §6.2; compose o docker run -e los pisan. "servidor" es el nombre del servicio en el compose.
# LANG: sin locale el contenedor muestra los precios como 47,500.50, al revés del "45000,50" que se
# le pide al usuario y de lo que se ve en Windows.
ENV SERVIDOR_HOST=servidor \
    SERVIDOR_PUERTO=6000 \
    CARPETA_DESCARGAS=/app/descargas \
    LANG=es_UY.UTF-8

# --no-launch-profile: si no, dotnet run aplica launchSettings.json y pisa SERVIDOR_HOST con localhost.
ENTRYPOINT ["dotnet", "run", "--no-build", "--no-launch-profile", "-c", "Release", "--project", "src/Edison.Client/Edison.Client.csproj"]
