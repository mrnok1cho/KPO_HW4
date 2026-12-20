FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Orders/Orders.csproj src/Orders/
RUN dotnet restore src/Orders/Orders.csproj
COPY src/Orders/ src/Orders/
RUN dotnet publish src/Orders/Orders.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Orders.dll"]
