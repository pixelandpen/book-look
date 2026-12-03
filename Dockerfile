# Multi-stage build for Book Look (.NET 11 / C# 15)
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Copy Central Package Management & build props first for clean Docker layer caching
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/BookLook.Domain/BookLook.Domain.csproj src/BookLook.Domain/
COPY src/BookLook.Application/BookLook.Application.csproj src/BookLook.Application/
COPY src/BookLook.Infrastructure/BookLook.Infrastructure.csproj src/BookLook.Infrastructure/
COPY src/BookLook.Web/BookLook.Web.csproj src/BookLook.Web/

RUN dotnet restore src/BookLook.Web/BookLook.Web.csproj

COPY src/ src/
RUN dotnet publish src/BookLook.Web/BookLook.Web.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

# Pre-create DataProtection key ring directory owned by the built-in non-root app user
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R $APP_UID:$APP_UID /home/app/.aspnet

USER $APP_UID

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080

# Built-in bash TCP health check against /health/live (no curl package required in runtime image)
HEALTHCHECK --interval=30s --timeout=5s --start-period=15s --retries=3 \
    CMD bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080 && printf "GET /health/live HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n" >&3 && grep -q "200 OK" <&3' || exit 1

ENTRYPOINT ["dotnet", "BookLook.Web.dll"]
