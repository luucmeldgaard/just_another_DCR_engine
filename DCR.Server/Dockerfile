# Build context must be the repository root (the folder with DCR.slnx),
# because the API needs the DCR.Core project next to it:
#
#   docker build -f DCR.Server/Dockerfile -t dcr-engine .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, so the packages are cached until a .csproj changes.
COPY DCR.Core/DCR.Core.csproj DCR.Core/
COPY DCR.Server/DCR.Server.csproj DCR.Server/
RUN dotnet restore DCR.Server/DCR.Server.csproj

COPY DCR.Core/ DCR.Core/
COPY DCR.Server/ DCR.Server/
RUN dotnet publish DCR.Server/DCR.Server.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .

# The aspnet image listens on 8080 by default.
EXPOSE 8080
ENTRYPOINT ["dotnet", "DCR.Server.dll"]
