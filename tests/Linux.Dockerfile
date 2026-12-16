# syntax=docker/dockerfile:1

ARG SDK_VERSION=11.0.100

FROM mcr.microsoft.com/dotnet/sdk:${SDK_VERSION}
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    NUGET_HTTP_CACHE_PATH=/home/app/.nuget/http-cache

USER app
RUN mkdir -p /home/app/.nuget/http-cache
WORKDIR /home/app/overture
COPY --chown=app:app . .

# Only downloads are cached between builds. The packages themselves stay in the image: development builds of the
# proxy load some of their assemblies from the package folder when the tests start it.
RUN --mount=type=cache,target=/home/app/.nuget/http-cache,uid=1654,gid=1654 \
    dotnet restore Overture.slnx --locked-mode && \
    dotnet build Overture.slnx --configuration Release --no-restore

ENTRYPOINT ["dotnet", "tests/Overture.Tests/bin/Release/net11.0/Overture.Tests.dll"]
