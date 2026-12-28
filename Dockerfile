FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project file first for better layer caching
COPY TestProject/TestProject.csproj ./TestProject/
RUN dotnet restore ./TestProject/TestProject.csproj

# Copy remaining source and publish the app
COPY TestProject/ ./TestProject/
WORKDIR /src/TestProject
RUN dotnet publish TestProject.csproj -c Release -o /app/publish --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime

RUN groupadd --gid 1000 appuser && \
    useradd --uid 1000 --gid appuser --shell /bin/bash --create-home appuser

WORKDIR /app
COPY --from=build /app/publish .

# Create and own the file root directory
RUN mkdir -p /app/FileRoot && chown -R appuser:appuser /app

USER appuser:appuser

ENV ASPNETCORE_URLS=http://0.0.0.0:5001

# App configuration (FileBrowser__*) is loaded from appsettings.json by default.
# Override via docker-compose.yml environment variables if needed.

EXPOSE 5001

ENTRYPOINT ["dotnet", "TestProject.dll"]
