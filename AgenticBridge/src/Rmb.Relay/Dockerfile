FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json ./
COPY src/Rmb.Relay/Rmb.Relay.csproj src/Rmb.Relay/
RUN dotnet restore src/Rmb.Relay/Rmb.Relay.csproj
COPY src/Rmb.Relay/*.cs src/Rmb.Relay/
RUN dotnet publish src/Rmb.Relay/Rmb.Relay.csproj -c Release --no-restore -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN mkdir -p /data && chown "$APP_UID" /data
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    RELAY_DATA_PATH=/data
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Rmb.Relay.dll"]
