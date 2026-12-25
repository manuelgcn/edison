# Una sola etapa, como en el teórico (decisiones §7.7; solo el servidor principal es multi-stage). Se
# construye desde la raíz:
#   docker build -f src/Edison.Web/Dockerfile -t edison-web .
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src

# Primero los .csproj y el restore, para que la capa quede en caché mientras no cambien las dependencias.
COPY src/Edison.Protocol/Edison.Protocol.csproj Edison.Protocol/
COPY src/Edison.Contratos/Edison.Contratos.csproj Edison.Contratos/
COPY src/Edison.Web/Edison.Web.csproj Edison.Web/
RUN dotnet restore Edison.Web/Edison.Web.csproj

COPY src/Edison.Protocol/ Edison.Protocol/
COPY src/Edison.Contratos/ Edison.Contratos/
COPY src/Edison.Web/ Edison.Web/
# Sdk.Web publica wwwroot junto a la dll: la página sale del mismo proceso que /api/* y /ws/catalogo.
RUN dotnet publish Edison.Web/Edison.Web.csproj -c Release --no-restore -o /app -p:UseAppHost=false

WORKDIR /app
# Defaults de §6.2; compose o docker run -e los pisan. SERVIDOR_GRPC_URL, PAGOS_URL, RABBITMQ_* y JWT_CLAVE no
# van acá porque llevan contraseña o dependen de dónde corre el resto.
ENV ASPNETCORE_HTTP_PORTS=5002 \
    JWT_MINUTOS=30 \
    TZ=America/Montevideo

EXPOSE 5002

ENTRYPOINT ["dotnet", "Edison.Web.dll"]
