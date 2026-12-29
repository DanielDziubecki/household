FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /work
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Household.Web/Household.Web.csproj src/Household.Web/packages.lock.json src/Household.Web/
RUN dotnet restore src/Household.Web/Household.Web.csproj --locked-mode
COPY src/Household.Web/ src/Household.Web/
RUN dotnet publish src/Household.Web/Household.Web.csproj --no-restore -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS app
WORKDIR /app
COPY --from=build /out/ ./
USER $APP_UID
# Railway replaces the default command for the migration-only pre-deploy step.
CMD ["dotnet", "Household.Web.dll"]
