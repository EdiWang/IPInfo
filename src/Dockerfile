FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
RUN mkdir /data && chown "$APP_UID:$APP_UID" /data
USER $APP_UID
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY IPInfo.csproj ./
RUN dotnet restore IPInfo.csproj
COPY . .
RUN dotnet publish IPInfo.csproj --no-restore -c "$BUILD_CONFIGURATION" -o /app/publish /p:UseAppHost=false

FROM base AS final
COPY --from=build /app/publish .
HEALTHCHECK --interval=30s --timeout=5s --start-period=5m --start-interval=5s --retries=3 \
    CMD ["dotnet", "IPInfo.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "IPInfo.dll"]
