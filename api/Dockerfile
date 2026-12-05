# Contexto de compilación: la carpeta api/.
FROM mcr.microsoft.com/dotnet/sdk:10.0.404 AS build
WORKDIR /src
COPY src/Nexora.Api/Nexora.Api.csproj src/Nexora.Api/
RUN dotnet restore src/Nexora.Api/Nexora.Api.csproj
COPY src/Nexora.Api/ src/Nexora.Api/
RUN dotnet publish src/Nexora.Api/Nexora.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0.15 AS runtime
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Nexora.Api.dll"]
