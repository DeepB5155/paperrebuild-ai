FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY PaperRebuild.slnx ./
COPY PaperRebuild.Api/PaperRebuild.Api.csproj PaperRebuild.Api/
COPY PaperRebuild.Application/PaperRebuild.Application.csproj PaperRebuild.Application/
COPY PaperRebuild.Domain/PaperRebuild.Domain.csproj PaperRebuild.Domain/
COPY PaperRebuild.Infrastructure/PaperRebuild.Infrastructure.csproj PaperRebuild.Infrastructure/
COPY PaperRebuild.Tests/PaperRebuild.Tests.csproj PaperRebuild.Tests/

RUN dotnet restore PaperRebuild.Api/PaperRebuild.Api.csproj

COPY . .
RUN dotnet publish PaperRebuild.Api/PaperRebuild.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "PaperRebuild.Api.dll"]
