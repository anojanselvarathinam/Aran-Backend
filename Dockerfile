FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

COPY src/Aran.Api/Aran.Api.csproj src/Aran.Api/

RUN dotnet restore src/Aran.Api/Aran.Api.csproj

COPY . .

RUN dotnet publish src/Aran.Api/Aran.Api.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime

WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://0.0.0.0:10000
ENV ASPNETCORE_ENVIRONMENT=Production

EXPOSE 10000

USER $APP_UID

ENTRYPOINT ["dotnet", "Aran.Api.dll"]