# Contexto de compilación: la carpeta api/.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404@sha256:cf3f65c82e25016f002204a1940137934f5a368b4fa7084b6b744b08a4832eff AS build
WORKDIR /src
COPY src/Nexora.Api/Nexora.Api.csproj src/Nexora.Api/
RUN dotnet restore src/Nexora.Api/Nexora.Api.csproj
COPY src/Nexora.Api/ src/Nexora.Api/
RUN dotnet publish src/Nexora.Api/Nexora.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15@sha256:446dbac5f41166b69462c29c109999b5bfc893993c4fe112cfe4a25e953272c5 AS runtime
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Nexora.Api.dll"]
