FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY ["src/VoicePasswordReset.Api/VoicePasswordReset.Api.csproj", "src/VoicePasswordReset.Api/"]
COPY ["src/VoicePasswordReset.Application/VoicePasswordReset.Application.csproj", "src/VoicePasswordReset.Application/"]
COPY ["src/VoicePasswordReset.Infrastructure/VoicePasswordReset.Infrastructure.csproj", "src/VoicePasswordReset.Infrastructure/"]
RUN dotnet restore "src/VoicePasswordReset.Api/VoicePasswordReset.Api.csproj"

COPY . .
WORKDIR /src/src/VoicePasswordReset.Api
RUN dotnet publish "VoicePasswordReset.Api.csproj" -c Release -o /app/publish /p:UseAppHost=false --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "VoicePasswordReset.Api.dll"]
