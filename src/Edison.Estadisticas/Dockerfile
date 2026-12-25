# Una sola etapa, como en el teórico (decisiones §7.7; solo el servidor principal es multi-stage). Se
# construye desde la raíz:
#   docker build -f src/Edison.Estadisticas/Dockerfile -t edison-estadisticas .
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj Edison.Protocol/
COPY src/Edison.Domain/Edison.Domain.csproj Edison.Domain/
COPY src/Edison.Contratos/Edison.Contratos.csproj Edison.Contratos/
COPY src/Edison.Estadisticas/Edison.Estadisticas.csproj Edison.Estadisticas/
RUN dotnet restore Edison.Estadisticas/Edison.Estadisticas.csproj

COPY src/Edison.Protocol/ Edison.Protocol/
COPY src/Edison.Domain/ Edison.Domain/
COPY src/Edison.Contratos/ Edison.Contratos/
COPY src/Edison.Estadisticas/ Edison.Estadisticas/
RUN dotnet publish Edison.Estadisticas/Edison.Estadisticas.csproj -c Release --no-restore -o /app -p:UseAppHost=false

WORKDIR /app
# Defaults de §6.2; compose o docker run -e los pisan. DB_CONEXION y RABBITMQ_* no van acá porque llevan
# contraseña o dependen de dónde corre el broker.
ENV ASPNETCORE_HTTP_PORTS=5003 \
    TZ=America/Montevideo

EXPOSE 5003

ENTRYPOINT ["dotnet", "Edison.Estadisticas.dll"]
