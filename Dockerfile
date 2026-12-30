FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY Directory.Build.props Directory.Packages.props BUILD_NUMBER ./
COPY src/TradingAgent.Domain/*.csproj src/TradingAgent.Domain/
COPY src/TradingAgent.DhanClient/*.csproj src/TradingAgent.DhanClient/
COPY src/TradingAgent.MarketData/*.csproj src/TradingAgent.MarketData/
COPY src/TradingAgent.Strategies/*.csproj src/TradingAgent.Strategies/
COPY src/TradingAgent.Agent/*.csproj src/TradingAgent.Agent/
COPY src/TradingAgent.Execution/*.csproj src/TradingAgent.Execution/
COPY src/TradingAgent.Infrastructure/*.csproj src/TradingAgent.Infrastructure/
COPY src/TradingAgent.Analytics/*.csproj src/TradingAgent.Analytics/
COPY src/TradingAgent.Intelligence/*.csproj src/TradingAgent.Intelligence/
COPY src/TradingAgent.Scanners/*.csproj src/TradingAgent.Scanners/
COPY src/TradingAgent.Host/*.csproj src/TradingAgent.Host/

RUN dotnet restore src/TradingAgent.Host/TradingAgent.Host.csproj

ARG BUILD_NUMBER=""
COPY src/ src/
RUN if [ -n "$BUILD_NUMBER" ]; then dotnet publish src/TradingAgent.Host/TradingAgent.Host.csproj -c Release -o /app/publish --no-restore -p:BuildNumber="$BUILD_NUMBER"; else dotnet publish src/TradingAgent.Host/TradingAgent.Host.csproj -c Release -o /app/publish --no-restore; fi

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
ENV TZ=Asia/Kolkata
ENV ASPNETCORE_URLS=http://+:8080
ENV EXECUTION_MODE=PAPER

COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "TradingAgent.Host.dll"]
