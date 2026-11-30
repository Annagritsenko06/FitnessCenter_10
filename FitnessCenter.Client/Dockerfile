FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["FitnessCenter.Client/FitnessCenter.Client.csproj", "FitnessCenter.Client/"]
COPY ["FitnessCenter.Shared/FitnessCenter.Shared.csproj", "FitnessCenter.Shared/"]
RUN dotnet restore "FitnessCenter.Client/FitnessCenter.Client.csproj"

COPY . .
WORKDIR /src/FitnessCenter.Client
RUN dotnet publish "FitnessCenter.Client.csproj" --configuration Release --output /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "FitnessCenter.Client.dll"]
