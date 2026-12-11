# Contexto de compilación: la carpeta api/.
FROM mcr.microsoft.com/dotnet/sdk:10.0.405@sha256:aff8e56307cc2389d1b07d60a2d9512402361d445be6e24630e1edf89ae50bcd AS build
WORKDIR /src
COPY src/Nexora.Api/Nexora.Api.csproj src/Nexora.Api/
RUN dotnet restore src/Nexora.Api/Nexora.Api.csproj
COPY src/Nexora.Api/ src/Nexora.Api/
RUN dotnet publish src/Nexora.Api/Nexora.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.16@sha256:e4f02c02f087efd118ac2d279306df7ef2c686945dd9e42e53a5666564830cd7 AS runtime
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Nexora.Api.dll"]
