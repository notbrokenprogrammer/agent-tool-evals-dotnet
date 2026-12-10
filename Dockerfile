FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /work
COPY src/Metagraph/Metagraph.csproj src/Metagraph/packages.lock.json src/Metagraph/
COPY src/Metagraph.Contracts/Metagraph.Contracts.csproj src/Metagraph.Contracts/packages.lock.json src/Metagraph.Contracts/
RUN dotnet restore src/Metagraph/Metagraph.csproj --locked-mode
COPY src/ src/
RUN dotnet publish src/Metagraph/Metagraph.csproj -c Release --no-restore -o /out
FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out/ ./
RUN mkdir /data && chown app:app /data
USER app
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet","Metagraph.dll"]
