FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Payments/Payments.csproj src/Payments/
RUN dotnet restore src/Payments/Payments.csproj
COPY src/Payments/ src/Payments/
RUN dotnet publish src/Payments/Payments.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "Payments.dll"]
