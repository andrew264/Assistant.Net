FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src
RUN dotnet nuget add source https://baget.discordnet.dev/v3/index.json -n Discord.Net-Baget
COPY src/Assistant.Net/Assistant.Net.csproj ./
RUN dotnet restore -p:SelfContained=false -p:PublishSingleFile=false
COPY src/Assistant.Net/ ./
RUN dotnet publish -c Release --no-restore --self-contained false -p:PublishSingleFile=false -o /publish

FROM mcr.microsoft.com/dotnet/runtime:11.0
WORKDIR /app
COPY --from=build --chown=app:app /publish/ ./
RUN mkdir /app/logs && chown app:app /app/logs
USER app
ENTRYPOINT ["dotnet", "Assistant.Net.dll"]
