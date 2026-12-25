# Una sola etapa, como en el teórico (decisiones §7.7). Se construye desde la raíz:
#   docker build -f src/Edison.Admin/Dockerfile -t edison-admin .
# Es de consola, como el cliente del Ob2: sin -it, ReadLine devuelve null y termina apenas arranca.
#   docker compose run --rm admin
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj Edison.Protocol/
COPY src/Edison.Contratos/Edison.Contratos.csproj Edison.Contratos/
COPY src/Edison.Admin/Edison.Admin.csproj Edison.Admin/
RUN dotnet restore Edison.Admin/Edison.Admin.csproj

COPY src/Edison.Protocol/ Edison.Protocol/
COPY src/Edison.Contratos/ Edison.Contratos/
COPY src/Edison.Admin/ Edison.Admin/
RUN dotnet publish Edison.Admin/Edison.Admin.csproj -c Release --no-restore -o /app -p:UseAppHost=false

WORKDIR /app
# "estadisticas" es el nombre del servicio en el compose.
ENV ESTADISTICAS_URL=http://estadisticas:5003 \
    TZ=America/Montevideo

ENTRYPOINT ["dotnet", "Edison.Admin.dll"]
