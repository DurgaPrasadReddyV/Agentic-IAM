# Build context is the repo root:
#   docker build -f src/AgenticIam.PlatformCore.Host/Dockerfile -t agentic-iam/platform-core .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/AgenticIam.PlatformCore/AgenticIam.PlatformCore.csproj src/AgenticIam.PlatformCore/
COPY src/AgenticIam.PlatformCore.Host/AgenticIam.PlatformCore.Host.csproj src/AgenticIam.PlatformCore.Host/
RUN dotnet restore src/AgenticIam.PlatformCore.Host/AgenticIam.PlatformCore.Host.csproj
COPY src/ src/
RUN dotnet publish src/AgenticIam.PlatformCore.Host/AgenticIam.PlatformCore.Host.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "AgenticIam.PlatformCore.Host.dll"]
