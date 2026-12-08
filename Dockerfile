FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY global.json Directory.Build.props NuGet.Config ./
COPY src/RadioDotNet.Search/RadioDotNet.Search.csproj src/RadioDotNet.Search/packages.lock.json ./src/RadioDotNet.Search/
RUN dotnet restore src/RadioDotNet.Search/RadioDotNet.Search.csproj --locked-mode --configfile NuGet.Config
COPY src/RadioDotNet.Search/ ./src/RadioDotNet.Search/
ARG GIT_COMMIT=unknown
RUN dotnet publish src/RadioDotNet.Search/RadioDotNet.Search.csproj --no-restore -c Release -o /app/publish /p:UseAppHost=false /p:SourceRevisionId="$GIT_COMMIT"

FROM mcr.microsoft.com/dotnet/runtime:10.0
ENV DATA_DIR=/data \
    DOTNET_EnableDiagnostics=0
WORKDIR /app
RUN mkdir /data && chown app:app /data
COPY --from=build /app/publish ./
USER app
VOLUME ["/data"]
HEALTHCHECK --interval=60s --timeout=10s --start-period=5m --retries=3 \
    CMD ["dotnet", "RadioDotNet.Search.dll", "health"]
ENTRYPOINT ["dotnet", "RadioDotNet.Search.dll"]
CMD ["bot"]
