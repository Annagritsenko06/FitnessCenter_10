FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["FitnessCenter.Server2/FitnessCenter.Server2.csproj", "FitnessCenter.Server2/"]
COPY ["FitnessCenter.Shared/FitnessCenter.Shared.csproj", "FitnessCenter.Shared/"]
RUN dotnet restore "FitnessCenter.Server2/FitnessCenter.Server2.csproj"

COPY . .
WORKDIR /src/FitnessCenter.Server2
RUN dotnet publish "FitnessCenter.Server2.csproj" --configuration Release --output /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish . 
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "FitnessCenter.Server2.dll"]
