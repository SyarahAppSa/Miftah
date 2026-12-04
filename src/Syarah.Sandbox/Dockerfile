# syntax=docker/dockerfile:1
# السياق: جذر المستودع — docker build -f src/Syarah.Sandbox/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/Syarah.Sandbox/Syarah.Sandbox.csproj src/Syarah.Sandbox/
# شهادة وسيط شبكة اختيارية للبناء خلف وكيل فحص TLS: docker build --secret id=ca,src=ca.crt
RUN --mount=type=secret,id=ca,required=false if [ -s /run/secrets/ca ]; then cp /run/secrets/ca /usr/local/share/ca-certificates/build-ca.crt && update-ca-certificates; fi; dotnet restore src/Syarah.Sandbox/Syarah.Sandbox.csproj
COPY src/Syarah.Sandbox/ src/Syarah.Sandbox/
RUN dotnet publish src/Syarah.Sandbox/Syarah.Sandbox.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_URLS=http://+:8080 DOTNET_gcServer=0
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s CMD curl -fs http://localhost:8080/health || exit 1
ENTRYPOINT ["dotnet", "Syarah.Sandbox.dll"]
