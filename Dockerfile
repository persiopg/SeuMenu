FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
COPY src/ ./src/
RUN dotnet publish src/SeuMenu.Web/SeuMenu.Web.csproj -c Release -o /app/publish -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0
WORKDIR /app
COPY --from=build /app/publish ./
ENV ASPNETCORE_HTTP_PORTS=80
# O HTTPS termina no Caddy (ver compose.yaml): usa X-Forwarded-Proto para o app saber que o endereço público é https
# (necessário para o redirecionamento do login com Google).
ENV ASPNETCORE_FORWARDEDHEADERS_ENABLED=true
ENTRYPOINT ["dotnet", "SeuMenu.Web.dll"]
