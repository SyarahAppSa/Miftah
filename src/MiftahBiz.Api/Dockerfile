# syntax=docker/dockerfile:1
# السياق: جذر المستودع — docker build -f src/MiftahBiz.Api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/MiftahBiz.Api/MiftahBiz.Api.csproj src/MiftahBiz.Api/
# شهادة وسيط شبكة اختيارية للبناء خلف وكيل فحص TLS: docker build --secret id=ca,src=ca.crt
RUN --mount=type=secret,id=ca,required=false if [ -s /run/secrets/ca ]; then cp /run/secrets/ca /usr/local/share/ca-certificates/build-ca.crt && update-ca-certificates; fi; dotnet restore src/MiftahBiz.Api/MiftahBiz.Api.csproj
COPY src/MiftahBiz.Api/ src/MiftahBiz.Api/
RUN dotnet publish src/MiftahBiz.Api/MiftahBiz.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
RUN apt-get update && apt-get install -y --no-install-recommends curl && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_URLS=http://+:8080 DOTNET_gcServer=0
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s CMD curl -fs http://localhost:8080/health || exit 1
ENTRYPOINT ["dotnet", "MiftahBiz.Api.dll"]
